using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Notifications;

/// <summary>
/// NOTIFY-EMAIL-01: delivers the pending license action emails. Same mechanics as the BE-10 outbox: each row is claimed with
/// a conditional update (replicas never send the same one at once), failures are retried with exponential backoff
/// (<see cref="NotificationDispatcher.RetryDelay"/>) and parked as Failed after <see cref="OutboxWorkerOptions.MaxAttempts"/>.
/// It runs apart from provisioning and only ever writes its own rows, so a failed email can neither block nor undo a change
/// in Partner Center.
/// </summary>
public sealed class LicenseActionNotificationDispatcher(
    IServiceScopeFactory scopes, IOptions<NotificationOptions> options, IOptions<BrandingOptions> branding, TimeProvider clock,
    ILogger<LicenseActionNotificationDispatcher> logger, IEmailTransport? transport = null)
{
    public async Task<OutboxRunResult> ProcessDueAsync(CancellationToken ct)
    {
        var o = options.Value;
        using var scope = scopes.CreateScope();
        var dbOptions = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
        // Background work: explicitly exempt from Row-Level Security (SystemActor), like the other workers.
        await using var db = new AppDbContext(dbOptions, new SystemActor("license-notifications"), clock);

        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var due = await db.LicenseActionNotifications.AsNoTracking()
            .Where(n => n.Status == LicenseNotificationStatus.Pending && n.NextAttemptAtMs <= now && (n.LockedUntilMs == null || n.LockedUntilMs < now))
            .OrderBy(n => n.OccurredAtMs).Select(n => n.Id).Take(Math.Max(1, o.Worker.BatchSize)).ToListAsync(ct);

        int sent = 0, retried = 0, failed = 0;
        foreach (var id in due)
        {
            var lockUntil = clock.GetUtcNow().Add(o.Worker.LockDuration).ToUnixTimeMilliseconds();
            var claimed = await db.LicenseActionNotifications
                .Where(n => n.Id == id && n.Status == LicenseNotificationStatus.Pending && (n.LockedUntilMs == null || n.LockedUntilMs < now))
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.LockedUntilMs, lockUntil), ct);
            if (claimed == 0)
            {
                continue;
            }
            var notification = await db.LicenseActionNotifications.SingleAsync(n => n.Id == id, ct);
            switch (await DeliverAsync(db, notification, o, ct))
            {
                case LicenseNotificationStatus.Sent: sent++; break;
                case LicenseNotificationStatus.Failed: failed++; break;
                case LicenseNotificationStatus.Pending: retried++; break;
            }
            notification.LockedUntilMs = null;
            await db.SaveChangesAsync(ct);
        }
        return new OutboxRunResult(sent, retried, failed);
    }

    private async Task<LicenseNotificationStatus> DeliverAsync(AppDbContext db, LicenseActionNotification n, NotificationOptions o, CancellationToken ct)
    {
        if (!o.Email.Enabled || transport is null)
        {
            return Settle(n, LicenseNotificationStatus.Skipped, LicenseNotificationReasons.EmailDisabled, 0);
        }

        string? error;
        try
        {
            var admins = await GlobalAdminEmailsAsync(db, n.OrganizationId, ct);
            if (admins.Count == 0)
            {
                logger.LogWarning("License action notification {NotificationId} of order {OrderNumber} skipped: organization {OrganizationId} has no Global Administrator with a known email",
                    n.Id, n.OrderNumber, n.OrganizationId);
                return Settle(n, LicenseNotificationStatus.Skipped, LicenseNotificationReasons.NoGlobalAdmins, 0);
            }
            var recipients = admins.Where(o.Email.Allows).ToList();
            if (recipients.Count == 0)
            {
                logger.LogInformation("License action notification {NotificationId} skipped: the recipient allowlist leaves out its {Count} Global Administrators", n.Id, admins.Count);
                return Settle(n, LicenseNotificationStatus.Skipped, LicenseNotificationReasons.NotAllowlisted, 0);
            }
            var orgName = await db.Organizations.AsNoTracking().Where(x => x.Id == n.OrganizationId)
                .Select(x => x.Name).FirstOrDefaultAsync(ct) ?? "su organización";
            var email = LicenseActionEmail.Render(n, orgName, o, branding.Value);
            await transport.SendAsync(new OutgoingEmail(recipients, email.Subject, email.Html, email.PlainText), ct);
            logger.LogInformation("License action notification {NotificationId} ({Action}, order {OrderNumber}) sent through {Transport} to {RecipientCount} Global Administrators",
                n.Id, n.Action, n.OrderNumber, transport.Name, recipients.Count);
            return Settle(n, LicenseNotificationStatus.Sent, null, recipients.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            error = ex is NotificationDeliveryException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}";
        }

        n.Attempts++;
        n.LastError = LicenseActionNotification.Clip(error, LicenseActionNotification.ErrorMaxLength);
        if (n.Attempts >= o.Worker.MaxAttempts)
        {
            logger.LogError("License action notification {NotificationId} (order {OrderNumber}) failed after {Attempts} attempts: {Error}", n.Id, n.OrderNumber, n.Attempts, n.LastError);
            n.Status = LicenseNotificationStatus.Failed;
            n.ReasonCode = LicenseNotificationReasons.SendFailed;
            n.ProcessedAt = clock.GetUtcNow();
            return LicenseNotificationStatus.Failed;
        }
        n.NextAttemptAtMs = clock.GetUtcNow().Add(NotificationDispatcher.RetryDelay(n.Attempts, o.Worker)).ToUnixTimeMilliseconds();
        logger.LogWarning("License action notification {NotificationId} attempt {Attempts} failed; retrying: {Error}", n.Id, n.Attempts, n.LastError);
        return LicenseNotificationStatus.Pending;
    }

    private LicenseNotificationStatus Settle(LicenseActionNotification n, LicenseNotificationStatus status, string? reason, int recipients)
    {
        if (status == LicenseNotificationStatus.Sent)
        {
            n.Attempts++;
            n.LastError = null;
        }
        n.Status = status;
        n.ReasonCode = reason;
        n.RecipientCount = recipients;
        n.ProcessedAt = clock.GetUtcNow();
        return status;
    }

    /// <summary>
    /// The organization's Global Administrators, the same source as the portal's access rule (ACCESS-AUTO-01, and the
    /// CustomerGlobalAdmin policy of LICENSE-INSIGHT phase 2): a live membership whose last token carried the Entra role
    /// Global Administrator (<c>wids</c> 62e90394-69f5-4237-9190-012177145e10), with the email it signed in with. A Global
    /// Administrator who has never signed in to the portal is unknown here (no Graph call, no extra permission).
    /// </summary>
    public static async Task<List<string>> GlobalAdminEmailsAsync(AppDbContext db, Guid organizationId, CancellationToken ct)
    {
        var emails = await db.OrganizationMemberships.AsNoTracking()
            .Where(m => m.OrganizationId == organizationId && m.Role == OrganizationRole.CustomerAdmin && m.IsGlobalAdmin == true && m.Email != null)
            .Select(m => m.Email!).ToListAsync(ct);
        return emails.Select(e => e.Trim()).Where(e => e.Contains('@')).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
    }
}

/// <summary>Polls the pending license action emails (same switch and interval as the BE-10 outbox worker).</summary>
public sealed class LicenseActionNotificationWorker(
    LicenseActionNotificationDispatcher dispatcher, IOptions<NotificationOptions> options, ILogger<LicenseActionNotificationWorker> logger) : BackgroundService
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
                // Database not ready yet or transient failure: the next tick retries; rows stay pending.
                logger.LogError(ex, "Processing license action notifications failed");
            }
            await Task.Delay(interval, stoppingToken);
        }
    }
}

/// <summary>What the partner's console shows of an order's license action emails (NOTIFY-EMAIL-01).</summary>
public sealed record LicenseActionNotificationDto(
    Guid Id, ChangeAction Action, string? ProductName, int? QuantityBefore, int? QuantityAfter, LicenseNotificationStatus Status,
    string? ReasonCode, string? LastError, int RecipientCount, int Attempts, DateTimeOffset OccurredAt, DateTimeOffset? ProcessedAt);

public static class LicenseActionNotificationEndpoints
{
    public static IEndpointRouteBuilder MapLicenseActionNotificationEndpoints(this IEndpointRouteBuilder app)
    {
        // Partner staff only: delivery details (counts, errors) are operational data, not the customer's.
        app.MapGet("/api/v1/organizations/{organizationId:guid}/orders/{orderId:guid}/license-notifications", ListAsync)
            .WithTags("Notifications").RequireAuthorization(Policies.PartnerStaff)
            .Produces<List<LicenseActionNotificationDto>>();
        return app;
    }

    private static async Task<IResult> ListAsync(Guid organizationId, Guid orderId, AppDbContext db, CancellationToken ct)
    {
        if (!await db.Orders.AnyAsync(o => o.Id == orderId && o.OrganizationId == organizationId, ct))
        {
            return Results.NotFound();
        }
        var rows = await db.LicenseActionNotifications.AsNoTracking()
            .Where(n => n.OrderId == orderId && n.OrganizationId == organizationId).ToListAsync(ct);
        return Results.Ok(rows.OrderBy(n => n.OccurredAtMs).Select(n => new LicenseActionNotificationDto(
            n.Id, n.Action, n.ProductName, n.QuantityBefore, n.QuantityAfter, n.Status, n.ReasonCode, n.LastError, n.RecipientCount,
            n.Attempts, n.OccurredAt, n.ProcessedAt)).ToList());
    }
}
