using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Notifications;

public sealed record OutboxRunResult(int Sent, int Retried, int Failed);

/// <summary>
/// Delivers due outbox messages (Diagnóstico BE-10). Each message is claimed with a conditional update, so replicas never
/// deliver the same message at once; failures are retried with exponential backoff and parked as Failed after
/// <see cref="OutboxWorkerOptions.MaxAttempts"/>. A channel that already delivered a message is skipped on retries.
/// </summary>
public sealed class NotificationDispatcher(
    IServiceScopeFactory scopes, NotificationChannels channels, IOptions<NotificationOptions> options, TimeProvider clock,
    ILogger<NotificationDispatcher> logger)
{
    private readonly IReadOnlyList<INotificationSender> _senders = channels.Senders;

    public async Task<OutboxRunResult> ProcessDueAsync(CancellationToken ct)
    {
        var o = options.Value;
        using var scope = scopes.CreateScope();
        var dbOptions = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
        // Background work: explicitly exempt from Row-Level Security (SystemActor), like the other workers.
        await using var db = new AppDbContext(dbOptions, new SystemActor("notifications"), clock);

        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var due = await db.OutboxMessages.AsNoTracking()
            .Where(m => m.Status == OutboxStatus.Pending && m.NextAttemptAtMs <= now && (m.LockedUntilMs == null || m.LockedUntilMs < now))
            .OrderBy(m => m.OccurredAtMs).Select(m => m.Id).Take(Math.Max(1, o.Worker.BatchSize)).ToListAsync(ct);

        int sent = 0, retried = 0, failed = 0;
        foreach (var id in due)
        {
            var lockUntil = clock.GetUtcNow().Add(o.Worker.LockDuration).ToUnixTimeMilliseconds();
            var claimed = await db.OutboxMessages
                .Where(m => m.Id == id && m.Status == OutboxStatus.Pending && (m.LockedUntilMs == null || m.LockedUntilMs < now))
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.LockedUntilMs, lockUntil), ct);
            if (claimed == 0)
            {
                continue;
            }
            var message = await db.OutboxMessages.SingleAsync(m => m.Id == id, ct);
            switch (await DeliverAsync(db, message, o, ct))
            {
                case OutboxStatus.Sent: sent++; break;
                case OutboxStatus.Failed: failed++; break;
                default: retried++; break;
            }
            message.LockedUntilMs = null;
            await db.SaveChangesAsync(ct);
        }
        return new OutboxRunResult(sent, retried, failed);
    }

    private async Task<OutboxStatus> DeliverAsync(AppDbContext db, OutboxMessage message, NotificationOptions o, CancellationToken ct)
    {
        var evt = NotificationEventTypes.Deserialize(message);
        if (evt is null)
        {
            return Park(message, $"Unknown notification type '{message.Type}'.");
        }

        var errors = new List<string>();
        try
        {
            var orgName = evt.OrganizationId is null
                ? NotificationTemplates.NoOrganization
                : await db.Organizations.AsNoTracking().Where(x => x.Id == evt.OrganizationId).Select(x => x.Name).FirstOrDefaultAsync(ct)
                    ?? "Organización eliminada";
            var content = NotificationTemplates.Render(evt, orgName, o);
            var recipients = await RecipientsAsync(db, evt, content.Audience, o, ct);
            var done = (message.CompletedChannels ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
            foreach (var sender in _senders.Where(s => s.Handles(content.Audience) && !done.Contains(s.Channel)))
            {
                try
                {
                    await sender.SendAsync(content, recipients, ct);
                    done.Add(sender.Channel);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    errors.Add($"{sender.Channel}: {ex.Message}");
                }
            }
            message.CompletedChannels = done.Count == 0 ? null : string.Join(',', done.Order(StringComparer.Ordinal));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            errors.Add(ex.Message);
        }

        message.Attempts++;
        if (errors.Count == 0)
        {
            message.Status = OutboxStatus.Sent;
            message.ProcessedAt = clock.GetUtcNow();
            message.LastError = null;
            return OutboxStatus.Sent;
        }

        var error = GraphMailSender.Clip(string.Join(" | ", errors), OutboxMessage.MaxErrorLength);
        if (message.Attempts >= o.Worker.MaxAttempts)
        {
            logger.LogError("Notification {MessageId} ({Type}) failed after {Attempts} attempts: {Error}", message.Id, message.Type, message.Attempts, error);
            return Park(message, error);
        }
        message.LastError = error;
        message.NextAttemptAtMs = clock.GetUtcNow().Add(RetryDelay(message.Attempts, o.Worker)).ToUnixTimeMilliseconds();
        logger.LogWarning("Notification {MessageId} ({Type}) attempt {Attempts} failed; retrying: {Error}", message.Id, message.Type, message.Attempts, error);
        return OutboxStatus.Pending;
    }

    private OutboxStatus Park(OutboxMessage message, string error)
    {
        message.Status = OutboxStatus.Failed;
        message.ProcessedAt = clock.GetUtcNow();
        message.LastError = GraphMailSender.Clip(error, OutboxMessage.MaxErrorLength);
        return OutboxStatus.Failed;
    }

    /// <summary>Exponential backoff: base, 2×base, 4×base… capped at the maximum.</summary>
    public static TimeSpan RetryDelay(int attempts, OutboxWorkerOptions o)
    {
        var factor = Math.Pow(2, Math.Clamp(attempts - 1, 0, 30));
        var delay = TimeSpan.FromTicks((long)Math.Min(o.BaseRetryDelay.Ticks * factor, o.MaxRetryDelay.Ticks));
        return delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
    }

    /// <summary>
    /// Partner events go to the configured partner mailboxes. Customer events go to the organization's administrators
    /// (and the order's submitter), using the email each member last signed in with; support case updates go only to the
    /// customer who opened the case.
    /// </summary>
    private static async Task<IReadOnlyList<string>> RecipientsAsync(
        AppDbContext db, INotificationEvent evt, NotificationAudience audience, NotificationOptions o, CancellationToken ct)
    {
        if (audience == NotificationAudience.Partner)
        {
            return o.PartnerRecipients.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        if (evt is SupportCaseUpdated support)
        {
            // A support case is personal: only the customer who opened it, with the email they last signed in with
            // (or, without membership email, the one the case recorded). Never the organization's administrators.
            var email = await db.OrganizationMemberships.AsNoTracking()
                .Where(m => m.OrganizationId == support.OrganizationId && m.UserObjectId == support.RequestedBy && m.Email != null)
                .Select(m => m.Email).FirstOrDefaultAsync(ct) ?? support.RequestedByEmail;
            return string.IsNullOrWhiteSpace(email) || !email.Contains('@') ? [] : [email.Trim()];
        }
        var (submitter, includeSubmitter) = evt switch
        {
            OrderNeedsCustomerApproval e => (e.SubmittedBy, false),
            OrderApproved e => (e.SubmittedBy, true),
            OrderRejected e => (e.SubmittedBy, true),
            OrderProvisioningFinished e => (e.SubmittedBy, true),
            _ => ((Guid?)null, false),
        };
        var members = await db.OrganizationMemberships.AsNoTracking()
            .Where(m => m.OrganizationId == evt.OrganizationId && m.Email != null &&
                        (m.Role == OrganizationRole.CustomerAdmin || (includeSubmitter && m.UserObjectId == submitter)))
            .Select(m => new { m.UserObjectId, m.Email }).ToListAsync(ct);
        return members
            // Segregation of duties: whoever submitted an order is not asked to approve it.
            .Where(m => includeSubmitter || m.UserObjectId != submitter)
            .Select(m => m.Email!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}

/// <summary>The delivery channels enabled by configuration (log, email, Teams).</summary>
public sealed class NotificationChannels(IReadOnlyList<INotificationSender> senders)
{
    public IReadOnlyList<INotificationSender> Senders { get; } = senders;
}

/// <summary>Polls the outbox and delivers due notifications.</summary>
public sealed class NotificationOutboxWorker(NotificationDispatcher dispatcher, IOptions<NotificationOptions> options, ILogger<NotificationOutboxWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var o = options.Value.Worker;
        if (!o.Enabled)
        {
            return;
        }
        var interval = o.PollInterval < TimeSpan.FromMilliseconds(200) ? TimeSpan.FromMilliseconds(200) : o.PollInterval;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await dispatcher.ProcessDueAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Database not ready yet or transient failure: the next tick retries; messages stay in the outbox.
                logger.LogError(ex, "Processing the notification outbox failed");
            }
            await Task.Delay(interval, stoppingToken);
        }
    }
}

public static class NotificationServiceCollectionExtensions
{
    public static IServiceCollection AddNotifications(this IServiceCollection services)
    {
        services.AddOptions<NotificationOptions>().BindConfiguration(NotificationOptions.Section)
            .Validate(o => !o.Email.Enabled || o.Email.Provider != EmailProvider.Graph || !string.IsNullOrWhiteSpace(o.Email.SenderUserId),
                "Notifications:Email:SenderUserId is required when email notifications are enabled with the Graph provider.")
            // NOTIFY-EMAIL-01: ACS needs the sender of its linked domain and the resource endpoint (no key: managed identity).
            .Validate(o => !o.Email.Enabled || o.Email.Provider != EmailProvider.Acs || (!string.IsNullOrWhiteSpace(o.Email.Sender) && o.Email.Sender.Contains('@')
                    && Uri.TryCreate(o.Email.AcsEndpoint, UriKind.Absolute, out var acs) && acs.Scheme == Uri.UriSchemeHttps),
                "Notifications:Email:Sender and an https Notifications:Email:AcsEndpoint are required when email notifications are enabled with the Acs provider.")
            .Validate(o => !o.Teams.Enabled || Uri.TryCreate(o.Teams.WebhookUrl, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps,
                "Notifications:Teams:WebhookUrl must be an https URL when Teams notifications are enabled.")
            .Validate(o => o.Worker.MaxAttempts >= 1 && o.Worker.BatchSize >= 1, "Notifications:Worker needs MaxAttempts and BatchSize of at least 1.")
            .ValidateOnStart();

        // Same secretless app credential as billing (federated managed identity); Graph needs Mail.Send for email.
        services.TryAddSingleton<IGraphTokenProvider, AzureIdentityGraphTokenProvider>();
        services.TryAddTransient<GraphAuthHandler>();
        services.AddHttpClient(GraphMailSender.HttpClientName, (sp, http) =>
            {
                var url = sp.GetRequiredService<IOptions<NotificationOptions>>().Value.Email.GraphBaseUrl;
                http.BaseAddress = new Uri(url.EndsWith('/') ? url : url + "/");
            })
            .AddHttpMessageHandler<GraphAuthHandler>();
        // The webhook URL is a credential: no request logging for this client.
        services.AddHttpClient(TeamsWebhookSender.HttpClientName).RemoveAllLoggers();

        services.AddSingleton(sp =>
        {
            var o = sp.GetRequiredService<IOptions<NotificationOptions>>().Value;
            var list = new List<INotificationSender>();
            if (o.Log.Enabled)
            {
                list.Add(ActivatorUtilities.CreateInstance<LogNotificationSender>(sp));
            }
            // BE-10 events are mailed through Graph only; with ACS (NOTIFY-EMAIL-01) email carries the license action notices.
            if (o.Email.Enabled && o.Email.Provider == EmailProvider.Graph)
            {
                list.Add(ActivatorUtilities.CreateInstance<GraphMailSender>(sp));
            }
            if (o.Teams.Enabled)
            {
                list.Add(ActivatorUtilities.CreateInstance<TeamsWebhookSender>(sp));
            }
            return new NotificationChannels(list);
        });
        services.AddSingleton<NotificationDispatcher>();
        services.AddHostedService<NotificationOutboxWorker>();

        // NOTIFY-EMAIL-01: license action emails to the customer's Global Administrators. The transport creates its client
        // lazily and the dispatcher only calls it while email is on: with the switch off nothing reaches ACS or Graph (the
        // rows are settled as skipped). Tests replace it with a fake.
        services.TryAddSingleton<IEmailTransport>(sp =>
        {
            var email = sp.GetRequiredService<IOptions<NotificationOptions>>().Value.Email;
            return email.Provider == EmailProvider.Graph
                ? ActivatorUtilities.CreateInstance<GraphEmailTransport>(sp)
                : new AcsEmailTransport(sp.GetRequiredService<IOptions<NotificationOptions>>());
        });
        services.AddSingleton<LicenseActionNotificationDispatcher>();
        services.AddHostedService<LicenseActionNotificationWorker>();
        return services;
    }
}
