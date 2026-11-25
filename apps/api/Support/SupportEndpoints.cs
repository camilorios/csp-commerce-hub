using System.Security.Cryptography;
using System.Text;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Notifications;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Support;

/// <summary>A chat message. <c>Technology</c> is what the customer chose at the start (SUPPORT-05); it is kept on the conversation.</summary>
public sealed record SendSupportMessageRequest(string? Text, ManagedServiceLine? Technology = null);
public sealed record EscalateChatRequest(string? Reason);
public sealed record ReplyToCaseRequest(string? Text, bool Internal = false);
public sealed record UpdateCaseStatusRequest(SupportCaseStatus Status);
public sealed record EscalateCaseRequest(SupportLevel Level, string? Note);

public sealed record SupportMessageDto(Guid Id, SupportMessageRole Role, string Body, string? AuthorName, bool IsInternal, DateTimeOffset CreatedAt);

/// <summary>What the customer sees of their case in the chat.</summary>
public sealed record SupportCaseSummaryDto(Guid Id, string Number, string Subject, SupportCaseStatus Status, SupportLevel Level);

/// <summary>Which limit stopped the assistant (SUPPORT-05).</summary>
public enum AssistantLimit
{
    Session,
    Daily,
    Monthly,
}

/// <summary>
/// How many answers of the assistant the customer has left (SUPPORT-05): the session limit of their plan on the
/// conversation's technology, and the daily and monthly quotas. <c>Remaining</c> is the smallest of them; null = no limit.
/// </summary>
public sealed record SupportAssistantUsageDto(
    ManagedServiceLine? Technology, ManagedPlanTier? Plan, int? SessionLimit, int SessionUsed, int? Remaining, AssistantLimit? LimitReached);

/// <summary>The customer's current chat. <c>ConversationId</c> is null until the first message.</summary>
public sealed record SupportChatDto(
    Guid? ConversationId, SupportConversationStatus? Status, bool AssistantAvailable, SupportCaseSummaryDto? Case, List<SupportMessageDto> Messages,
    ManagedServiceLine? Technology = null, SupportAssistantUsageDto? Usage = null);

public sealed record SupportCaseDto(
    Guid Id, string Number, Guid OrganizationId, string OrganizationName, Guid ConversationId, string Subject, string? Summary, string? Product,
    SupportSeverity Severity, SupportCaseStatus Status, SupportLevel Level, string? RequestedByName, string? RequestedByEmail,
    Guid? AssignedTo, string? AssignedToName, string? ExternalSystem, string? ExternalTicketId, string? ExternalTicketUrl,
    DateTimeOffset? EscalatedAt, DateTimeOffset? ResolvedAt, DateTimeOffset CreatedAt, DateTimeOffset LastMessageAt);

public sealed record SupportCaseDetailDto(SupportCaseDto Case, List<SupportMessageDto> Messages);

/// <summary>
/// A case as the customer sees it in «Mis casos» (SUPPORT-04): no internal notes, no ITSM references, no agent IDs.
/// <c>IsMine</c> tells the caller's own cases from those of colleagues (customer admins see the whole organization).
/// </summary>
public sealed record CustomerSupportCaseDto(
    Guid Id, string Number, string Subject, string? Product, SupportSeverity Severity, SupportCaseStatus Status, SupportLevel Level,
    string? RequestedByName, bool IsMine, DateTimeOffset CreatedAt, DateTimeOffset LastMessageAt, DateTimeOffset? ResolvedAt);

/// <summary>
/// One case with its history for the customer. <c>CanContinueInChat</c> is true when the case is the caller's own and its
/// conversation is still going on: they keep writing in the chat, which is the only way to add to a case.
/// </summary>
public sealed record CustomerSupportCaseDetailDto(CustomerSupportCaseDto Case, bool CanContinueInChat, List<SupportMessageDto> Messages);

/// <summary>What the console needs to know about the integrations, without any secret.</summary>
public sealed record SupportSettingsDto(bool AssistantEnabled, string? AssistantModel, bool ItsmEnabled, string? ItsmName);

/// <summary>
/// Support (SUPPORT-01). Customers chat with the assistant from the self-service portal; what it cannot solve becomes a
/// case for the partner's first line, answered from the console in the same thread and sent to the ITSM tool for L2/L3.
/// </summary>
public static class SupportEndpoints
{
    public const int MessageMaxLength = 4000;

    /// <summary>Attempts of one chat or console write that collides with concurrent writes before it gives up.</summary>
    public const int MaxWriteAttempts = 8;

    public const string HandOffNotice = "Un agente de soporte humano de TIGO continúa la conversación aquí; te responderemos en este mismo chat.";

    public const string IdleNotice = "Cerramos la conversación anterior por inactividad. Empezamos una nueva.";

    public const string DailyQuotaNotice =
        "Alcanzaste el límite diario de consultas al asistente. Puedes volver a consultarlo mañana o usar «Hablar con un agente» para que nuestro equipo de soporte te atienda.";

    /// <summary>Notice when the session limit of the customer's plan is reached (SUPPORT-05).</summary>
    public static string SessionQuotaNotice(int limit, ManagedPlanTier? plan) =>
        $"Llegaste al límite de {limit} respuestas del asistente en esta conversación {(plan is { } p ? $"con tu plan {p}" : "sin plan de servicios administrados")}. " +
        "Pulsa «Hablar con un agente» y nuestro equipo de soporte de primera línea (L1) te atiende en este mismo chat.";

    public const string MonthlyQuotaNotice =
        "Alcanzaste el límite mensual de consultas al asistente. Usa «Hablar con un agente» para que nuestro equipo de soporte te atienda.";

    public static IServiceCollection AddSupport(this IServiceCollection services)
    {
        // ADMIN-SUP-01: GDAP column of the follow-up board; GDAP-01 replaces this source when it is deployed.
        services.TryAddSingleton<ISupportDashboardGdapSource, NoGdapSource>();
        services.AddOptions<SupportOptions>().BindConfiguration(SupportOptions.Section)
            .Validate(o => !o.Itsm.Enabled || o.Itsm.IsConfigured, "Support:Itsm:Url must be an https URL when the ITSM connector is enabled.")
            .Validate(o => !o.Itsm.Enabled || o.Itsm.Provider != ItsmProvider.ServiceNow || !string.IsNullOrWhiteSpace(o.Itsm.Username),
                "Support:Itsm:Username is required for ServiceNow.")
            .Validate(o => o.Assistant.MaxTokens >= 1024 && o.Assistant.HistoryLimit >= 2, "Support:Assistant needs MaxTokens of at least 1024 and HistoryLimit of at least 2.")
            .Validate(o => o.Assistant.IdleTimeout >= TimeSpan.FromMinutes(1) && o.Assistant.DailyAnswersPerUser >= 0 && o.Assistant.MonthlyAnswersPerUser >= 0,
                "Support:Assistant needs an IdleTimeout of at least one minute and quotas of 0 (no limit) or more.")
            .Validate(o => o.Assistant.SessionAnswers.IsValid, "Support:Assistant:SessionAnswers needs limits of 0 (no limit) or more.")
            .Validate(o => o.CustomerNotices.MinInterval >= TimeSpan.Zero, "Support:CustomerNotices:MinInterval cannot be negative.")
            .ValidateOnStart();
        services.AddSingleton<ISupportAssistant, ClaudeSupportAssistant>();
        services.AddSingleton<IItsmConnector, ItsmConnector>();
        // The URL and headers carry credentials: no request logging for this client.
        services.AddHttpClient(ItsmConnector.HttpClientName).RemoveAllLoggers();
        return services;
    }

    public static IEndpointRouteBuilder MapSupportEndpoints(this IEndpointRouteBuilder app)
    {
        var chat = app.MapGroup("/api/v1/organizations/{organizationId:guid}/support").WithTags("Support");
        chat.MapGet("/conversation", GetChatAsync).Produces<SupportChatDto>();
        chat.MapPost("/messages", SendMessageAsync).Produces<SupportChatDto>().RequireRateLimiting(RateLimitPolicies.SupportChat);
        chat.MapPost("/escalate", EscalateChatAsync).Produces<SupportChatDto>().RequireRateLimiting(RateLimitPolicies.SupportChat);
        chat.MapPost("/close", CloseChatAsync).Produces<SupportChatDto>();
        // SUPPORT-04: «Mis casos», read only. New messages go through the chat.
        chat.MapGet("/cases", ListCustomerCasesAsync).Produces<List<CustomerSupportCaseDto>>();
        chat.MapGet("/cases/{caseId:guid}", GetCustomerCaseAsync).Produces<CustomerSupportCaseDetailDto>();

        var desk = app.MapGroup("/api/v1/support").WithTags("Support").RequireAuthorization(Policies.PartnerStaff);
        desk.MapGet("/settings", Settings).Produces<SupportSettingsDto>();
        desk.MapGet("/cases", ListCasesAsync).Produces<List<SupportCaseDto>>();
        desk.MapGet("/cases/{id:guid}", GetCaseAsync).Produces<SupportCaseDetailDto>();
        desk.MapPost("/cases/{id:guid}/reply", ReplyAsync).Produces<SupportCaseDetailDto>().RequireAuthorization(Policies.ManageOrganizations);
        desk.MapPost("/cases/{id:guid}/assign", AssignAsync).Produces<SupportCaseDetailDto>().RequireAuthorization(Policies.ManageOrganizations);
        desk.MapPost("/cases/{id:guid}/status", UpdateStatusAsync).Produces<SupportCaseDetailDto>().RequireAuthorization(Policies.ManageOrganizations);
        desk.MapPost("/cases/{id:guid}/escalate", EscalateCaseAsync).Produces<SupportCaseDetailDto>().RequireAuthorization(Policies.ManageOrganizations);
        return app;
    }

    // ----- Customer chat -----

    private static async Task<IResult> GetChatAsync(
        Guid organizationId, AppDbContext db, ICurrentUser user, ISupportAssistant assistant, IOptions<SupportOptions> options, TimeProvider clock, CancellationToken ct)
    {
        // The organization filter turns organizations the caller does not belong to into 404.
        if (!await db.Organizations.AnyAsync(o => o.Id == organizationId, ct))
        {
            return Results.NotFound();
        }
        var conversation = await WriteAsync(db, UserLock(organizationId, user), async () =>
        {
            var current = await CurrentConversationAsync(db, organizationId, user, ct);
            if (current is not null && CloseIfIdle(current, options.Value.Assistant, clock))
            {
                await db.SaveChangesAsync(ct);
                return null;
            }
            return current;
        }, ct);
        return Results.Ok(await ChatAsync(db, organizationId, conversation, assistant, options.Value.Assistant, user, clock, ct));
    }

    private static async Task<IResult> SendMessageAsync(
        Guid organizationId, SendSupportMessageRequest request, AppDbContext db, ICurrentUser user, HttpContext http,
        ISupportAssistant assistant, IOptions<SupportOptions> options, TimeProvider clock, CancellationToken ct)
    {
        if (user.ObjectId is not { } userId || !await db.Organizations.AnyAsync(o => o.Id == organizationId, ct))
        {
            return Results.NotFound();
        }
        var text = request.Text?.Trim() ?? "";
        if (text.Length is < 1 or > MessageMaxLength)
        {
            return Invalid("text", $"Write a message of up to {MessageMaxLength} characters.");
        }
        var userName = Clip(http.User.Identity?.Name ?? http.User.FindFirst("name")?.Value, 200);
        var userEmail = Clip(http.User.FindFirst("email")?.Value ?? http.User.FindFirst(MeEndpoints.UserPrincipalNameClaim)?.Value, 256);
        if (request.Technology is { } chosen && !Enum.IsDefined(chosen))
        {
            return Invalid("technology", "Choose Microsoft365 or Azure.");
        }
        // SUPPORT-05: the plan sets the session limit and what the model is told the plan includes.
        var plan = assistant.IsAvailable ? await PlanActivities.CustomerPlanAsync(db, organizationId, clock.GetUtcNow(), ct) : null;

        // The question is saved before calling the model, so it is kept even if the answer fails.
        var (conversation, askModel) = await WriteAsync(db, ConversationLock(organizationId, userId), async () =>
        {
            var (current, started) = await ConversationsOfUserAsync(db, organizationId, userId, ct);
            var expired = current is not null && CloseIfIdle(current, options.Value.Assistant, clock);
            if (current is null || expired)
            {
                current = new SupportConversation
                {
                    Id = ConversationId(organizationId, userId, started),
                    OrganizationId = organizationId,
                    UserObjectId = userId,
                    UserName = userName,
                    UserEmail = userEmail,
                    Technology = request.Technology,
                };
                db.SupportConversations.Add(current);
                if (expired)
                {
                    // The customer wrote in a chat that had gone quiet: they see why the earlier messages are gone.
                    Append(db, current, SupportMessageRole.System, IdleNotice, null, clock);
                }
            }
            if (request.Technology is { } technology && current.Technology != technology)
            {
                // The customer switched technology in the chat: the plan of that line applies from now on.
                current.Technology = technology;
            }
            Append(db, current, SupportMessageRole.Customer, text, current.UserName, clock);

            if (current.Status == SupportConversationStatus.Escalated)
            {
                // An agent has the conversation: the message goes to the case, and a case waiting on the customer moves again.
                var supportCase = await db.SupportCases.FirstOrDefaultAsync(c => c.ConversationId == current.Id, ct);
                if (supportCase is { Status: SupportCaseStatus.WaitingCustomer or SupportCaseStatus.Resolved })
                {
                    supportCase.Status = SupportCaseStatus.InProgress;
                    supportCase.ResolvedAt = null;
                }
                await db.SaveChangesAsync(ct);
                return (current, false);
            }
            if (!assistant.IsAvailable)
            {
                // Without a model the chat is a guided way to open a case.
                OpenCase(db, current, new("Solicitud de soporte: " + Clip(text, 150), text, null, SupportSeverity.Medium), clock);
                await db.SaveChangesAsync(ct);
                return (current, false);
            }
            if (await QuotaNoticeAsync(db, userId, options.Value.Assistant, clock, ct) is { } quotaNotice)
            {
                // Out of quota the model is not called; the conversation stays open so the customer can ask for an agent.
                Append(db, current, SupportMessageRole.System, quotaNotice, null, clock);
                await db.SaveChangesAsync(ct);
                return (current, false);
            }
            var tier = TierFor(plan, current.Technology);
            if (options.Value.Assistant.SessionAnswers.For(tier) is { } sessionLimit &&
                await SessionAnswersAsync(db, current.Id, ct) >= sessionLimit)
            {
                // SUPPORT-05: the plan's answers for this conversation are used up; L1 takes it from here if the customer asks.
                Append(db, current, SupportMessageRole.System, SessionQuotaNotice(sessionLimit, tier), null, clock);
                await db.SaveChangesAsync(ct);
                return (current, false);
            }
            await db.SaveChangesAsync(ct);
            return (current, true);
        }, ct);
        if (!askModel)
        {
            return Results.Ok(await ChatAsync(db, organizationId, conversation, assistant, options.Value.Assistant, user, clock, ct));
        }

        var conversationId = conversation.Id;
        var history = await db.SupportMessages.AsNoTracking().Where(m => m.ConversationId == conversationId && !m.IsInternal)
            .OrderBy(m => m.Sequence).Select(m => new AssistantTurn(m.Role, m.Body)).ToListAsync(ct);
        var subscriptions = options.Value.Assistant.IncludeSubscriptions ? await SubscriptionsAsync(db, organizationId, ct) : [];
        var reply = await assistant.ReplyAsync(new AssistantContext(subscriptions, PlanContext(plan, conversation.Technology)), history, ct);

        // The answer is already paid for: it is saved on the conversation as it is now, whatever happened to it while the
        // model was working (another tab, the customer asking for an agent, an agent answering from the console).
        conversation = await WriteAsync(db, ConversationLock(organizationId, userId), async () =>
        {
            var current = await db.SupportConversations.SingleAsync(c => c.Id == conversationId, ct);
            if (reply.Text.Length > 0)
            {
                Append(db, current, SupportMessageRole.Assistant, Clip(reply.Text, SupportMessage.BodyMaxLength)!, "Asistente", clock);
            }
            if (reply.Escalation is { } escalation && current.Status == SupportConversationStatus.Open &&
                !await db.SupportCases.AnyAsync(c => c.ConversationId == conversationId, ct))
            {
                OpenCase(db, current, escalation, clock);
            }
            await db.SaveChangesAsync(ct);
            return current;
        }, ct);
        return Results.Ok(await ChatAsync(db, organizationId, conversation, assistant, options.Value.Assistant, user, clock, ct));
    }

    private static async Task<IResult> EscalateChatAsync(
        Guid organizationId, EscalateChatRequest request, AppDbContext db, ICurrentUser user, ISupportAssistant assistant, IOptions<SupportOptions> options,
        TimeProvider clock, CancellationToken ct)
    {
        if (!await db.Organizations.AnyAsync(o => o.Id == organizationId, ct))
        {
            return Results.NotFound();
        }
        var reason = request.Reason?.Trim();
        if (reason?.Length > MessageMaxLength)
        {
            return Invalid("reason", $"Up to {MessageMaxLength} characters.");
        }
        var conversation = await WriteAsync(db, UserLock(organizationId, user), async () =>
        {
            var current = await CurrentConversationAsync(db, organizationId, user, ct);
            if (current is { Status: SupportConversationStatus.Open })
            {
                var first = await db.SupportMessages.AsNoTracking().Where(m => m.ConversationId == current.Id && m.Role == SupportMessageRole.Customer)
                    .OrderBy(m => m.Sequence).Select(m => m.Body).FirstAsync(ct);
                var summary = string.IsNullOrEmpty(reason) ? "El cliente pidió hablar con un agente." : reason;
                OpenCase(db, current, new(Clip(first, 150)!, summary, null, SupportSeverity.Medium), clock);
                await db.SaveChangesAsync(ct);
            }
            return current;
        }, ct);
        if (conversation is null)
        {
            return Invalid("conversation", "Describe what you need before asking for an agent.");
        }
        return Results.Ok(await ChatAsync(db, organizationId, conversation, assistant, options.Value.Assistant, user, clock, ct));
    }

    private static async Task<IResult> CloseChatAsync(
        Guid organizationId, AppDbContext db, ICurrentUser user, ISupportAssistant assistant, IOptions<SupportOptions> options, TimeProvider clock, CancellationToken ct)
    {
        if (!await db.Organizations.AnyAsync(o => o.Id == organizationId, ct))
        {
            return Results.NotFound();
        }
        await WriteAsync(db, UserLock(organizationId, user), async () =>
        {
            var conversation = await CurrentConversationAsync(db, organizationId, user, ct);
            if (conversation is null)
            {
                return false;
            }
            var supportCase = await db.SupportCases.FirstOrDefaultAsync(c => c.ConversationId == conversation.Id, ct);
            if (supportCase is not null && supportCase.Status is not (SupportCaseStatus.Resolved or SupportCaseStatus.Closed))
            {
                // The customer ends the conversation with the case still open: the agents see why it stopped.
                Append(db, conversation, SupportMessageRole.System, "El cliente indicó que ya no necesita ayuda y cerró la conversación.", null, clock);
                supportCase.Status = SupportCaseStatus.Resolved;
                supportCase.ResolvedAt = clock.GetUtcNow();
            }
            conversation.Status = SupportConversationStatus.Closed;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return Results.Ok(await ChatAsync(db, organizationId, null, assistant, options.Value.Assistant, user, clock, ct));
    }

    /// <summary>The caller's own conversation that is still going on. Partner staff see every row, hence the explicit user.</summary>
    private static async Task<SupportConversation?> CurrentConversationAsync(AppDbContext db, Guid organizationId, ICurrentUser user, CancellationToken ct)
    {
        var open = await db.SupportConversations
            .Where(c => c.OrganizationId == organizationId && c.UserObjectId == user.ObjectId && c.Status != SupportConversationStatus.Closed)
            .ToListAsync(ct);
        return open.OrderByDescending(c => c.CreatedAt).FirstOrDefault();
    }

    /// <summary>
    /// The user's conversation still going on, and how many conversations they have started in the organization, read in
    /// one statement so both describe the same moment. The next conversation's ID derives from that count
    /// (<see cref="ConversationId"/>): two requests that start a conversation at the same time (two tabs, a double click)
    /// compute the same ID, the database keeps one, and the other one retries and writes into it. A user never has two
    /// conversations going at once.
    /// </summary>
    private static async Task<(SupportConversation? Current, int Started)> ConversationsOfUserAsync(
        AppDbContext db, Guid organizationId, Guid userId, CancellationToken ct)
    {
        // Soft-deleted conversations count too, so an ID is never reused.
        var all = await db.SupportConversations.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.OrganizationId == organizationId && c.UserObjectId == userId)
            .Select(c => new { c.Id, c.CreatedAt, Going = !c.IsDeleted && c.Status != SupportConversationStatus.Closed }).ToListAsync(ct);
        if (all.Where(c => c.Going).OrderByDescending(c => c.CreatedAt).FirstOrDefault() is not { } going)
        {
            return (null, all.Count);
        }
        var current = await db.SupportConversations.SingleAsync(c => c.Id == going.Id, ct);
        // Closed in between: a new conversation starts (and collides with any other one started meanwhile).
        return (current.Status == SupportConversationStatus.Closed ? null : current, all.Count);
    }

    internal static Guid ConversationId(Guid organizationId, Guid userId, int ordinal)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"support-conversation:{organizationId:N}:{userId:N}:{ordinal}"));
        var bytes = hash.AsSpan(0, 16).ToArray();
        // RFC 9562 version 8 (custom) with the RFC variant, so the value is a well-formed UUID.
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    /// <summary>
    /// Runs one write of the chat or the console on freshly loaded rows and saves it. Writes that share a
    /// <paramref name="lockKey"/> (every write to one user's conversations, see <see cref="ConversationLock"/>) wait for each
    /// other instead of racing: on PostgreSQL the attempt runs in a transaction that first takes a transaction-scoped
    /// advisory lock on the key, elsewhere (SQLite: tests, local) an in-process lock. Without it every write raced on the
    /// conversation's next message number, and each attempt lost to any write that committed meanwhile: with several tabs
    /// and the assistant's answers at once, a request could lose every one of its <see cref="MaxWriteAttempts"/> and
    /// answer 500. When a write still collides (no key, or a row changed by a path that does not take the lock), the
    /// attempt is discarded and <paramref name="write"/> runs again on the current rows.
    /// </summary>
    internal static async Task<T> WriteAsync<T>(AppDbContext db, long? lockKey, Func<Task<T>> write, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            // Rows tracked by an earlier read or attempt would be returned as they were: every attempt reads them again.
            db.ChangeTracker.Clear();
            try
            {
                return await SerializedAsync(db, lockKey, write, ct);
            }
            catch (DbUpdateException) when (attempt < MaxWriteAttempts)
            {
                // Short random pause so the writers that collided do not collide again.
                await Task.Delay(TimeSpan.FromMilliseconds(RandomNumberGenerator.GetInt32(5, 25) * attempt), ct);
            }
        }
    }

    private static async Task<T> SerializedAsync<T>(AppDbContext db, long? lockKey, Func<Task<T>> write, CancellationToken ct)
    {
        if (lockKey is not { } key)
        {
            return await write();
        }
        if (db.Database.IsNpgsql())
        {
            // The lock is released when the transaction ends (commit, rollback or a dropped connection), and only writers
            // of the same user's conversations wait: the assistant is called outside of any write.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({key})", ct);
            var result = await write();
            await transaction.CommitAsync(ct);
            return result;
        }
        var gate = LocalWriteGates[(int)((ulong)key % (ulong)LocalWriteGates.Length)];
        await gate.WaitAsync(ct);
        try
        {
            return await write();
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>In-process stand-in for the advisory lock where there is no PostgreSQL (one process: tests, local).</summary>
    private static readonly SemaphoreSlim[] LocalWriteGates = [.. Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1))];

    private static long? UserLock(Guid organizationId, ICurrentUser user) =>
        user.ObjectId is { } userId ? ConversationLock(organizationId, userId) : null;

    /// <summary>
    /// Key that serializes the writes to one user's support conversations in one organization: the chat (every tab, the
    /// assistant's answers) and the console (replies, notes, status) of the cases that came out of them.
    /// </summary>
    internal static long ConversationLock(Guid organizationId, Guid userId) =>
        BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes($"support-conversation-lock:{organizationId:N}:{userId:N}")), 0);

    /// <summary>The lock of the conversation a case came from, or null when the case does not exist (the write answers 404).</summary>
    private static async Task<long?> CaseLockAsync(AppDbContext db, Guid caseId, CancellationToken ct)
    {
        var owner = await db.SupportConversations.AsNoTracking()
            .Where(c => db.SupportCases.Any(sc => sc.Id == caseId && sc.ConversationId == c.Id))
            .Select(c => new { c.OrganizationId, c.UserObjectId }).FirstOrDefaultAsync(ct);
        return owner is null ? null : ConversationLock(owner.OrganizationId, owner.UserObjectId);
    }

    /// <summary>Closes a conversation with the assistant that has been quiet for longer than the idle timeout.</summary>
    private static bool CloseIfIdle(SupportConversation conversation, AssistantOptions options, TimeProvider clock)
    {
        if (conversation.Status != SupportConversationStatus.Open || clock.GetUtcNow() - conversation.LastMessageAt <= options.IdleTimeout)
        {
            return false;
        }
        conversation.Status = SupportConversationStatus.Closed;
        return true;
    }

    /// <summary>
    /// The usage quota of the assistant (answers per user in 24 hours and in 30 days), so one account cannot spend the
    /// model without bound. Returns the notice for the customer when a limit is reached.
    /// </summary>
    private static async Task<string?> QuotaNoticeAsync(AppDbContext db, Guid userId, AssistantOptions options, TimeProvider clock, CancellationToken ct)
    {
        if (options.DailyAnswersPerUser <= 0 && options.MonthlyAnswersPerUser <= 0)
        {
            return null;
        }
        var (daily, monthly) = await AnswerCountsAsync(db, userId, clock, ct);
        if (options.MonthlyAnswersPerUser > 0 && monthly >= options.MonthlyAnswersPerUser)
        {
            return MonthlyQuotaNotice;
        }
        return options.DailyAnswersPerUser > 0 && daily >= options.DailyAnswersPerUser ? DailyQuotaNotice : null;
    }

    /// <summary>Answers the user got from the assistant in the last 24 hours and in the last 30 days.</summary>
    private static async Task<(int Daily, int Monthly)> AnswerCountsAsync(AppDbContext db, Guid userId, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var monthAgo = now.AddDays(-30);
        var dayAgo = now.AddDays(-1);
        var answers = db.SupportMessages.AsNoTracking()
            .Where(m => m.Role == SupportMessageRole.Assistant && db.SupportConversations.Any(c => c.Id == m.ConversationId && c.UserObjectId == userId));
        int monthly, daily;
        if (db.Database.IsNpgsql())
        {
            // Only the 30-day window is read, and PostgreSQL counts it.
            monthly = await answers.CountAsync(m => m.CreatedAt > monthAgo, ct);
            daily = await answers.CountAsync(m => m.CreatedAt > dayAgo, ct);
        }
        else
        {
            // SQLite (tests, local) cannot compare DateTimeOffset columns: the conversations the user wrote in during the
            // window narrow the read (LastMessageAt only grows), and the dates are compared in memory.
            var recent = await db.SupportConversations.AsNoTracking().Where(c => c.UserObjectId == userId)
                .Select(c => new { c.Id, c.LastMessageAt }).ToListAsync(ct);
            var ids = recent.Where(c => c.LastMessageAt > monthAgo).Select(c => c.Id).ToList();
            var dates = ids.Count == 0 ? [] : await answers.Where(m => ids.Contains(m.ConversationId)).Select(m => m.CreatedAt).ToListAsync(ct);
            monthly = dates.Count(at => at > monthAgo);
            daily = dates.Count(at => at > dayAgo);
        }
        return (daily, monthly);
    }

    /// <summary>Answers of the assistant in one conversation: the session the plan's limit counts (SUPPORT-05).</summary>
    private static Task<int> SessionAnswersAsync(AppDbContext db, Guid conversationId, CancellationToken ct) =>
        db.SupportMessages.AsNoTracking().CountAsync(m => m.ConversationId == conversationId && m.Role == SupportMessageRole.Assistant, ct);

    /// <summary>
    /// The plan that applies to a conversation: the customer's plan on its technology or, before they choose one, the
    /// higher of their two plans (the customer is not limited below what they pay for).
    /// </summary>
    internal static ManagedPlanTier? TierFor(CustomerPlanDto? plan, ManagedServiceLine? technology)
    {
        if (plan is null)
        {
            return null;
        }
        return technology is { } line
            ? plan.Lines.FirstOrDefault(l => l.ServiceLine == line)?.Tier
            : plan.Lines.Select(l => l.Tier).Max();
    }

    /// <summary>What the model is told about the plan: the matrix of the conversation's technology (Microsoft 365 by default).</summary>
    internal static AssistantPlanContext? PlanContext(CustomerPlanDto? plan, ManagedServiceLine? technology)
    {
        if (plan is null)
        {
            return null;
        }
        var line = technology ?? ManagedServiceLine.Microsoft365;
        var tierOf = (ManagedServiceLine l) => plan.Lines.FirstOrDefault(x => x.ServiceLine == l)?.Tier;
        var tier = tierOf(line);
        var activities = PlanActivities.For(line);
        var listed = tier is { } t
            ? activities.Select(a =>
            {
                var level = a.Levels.GetValueOrDefault(t);
                var kind = a.Type == PlanActivityType.Incident ? "incidente" : "requerimiento";
                return $"{a.Area} · {a.Name} ({kind}): {(level == 0 ? "no incluida" : $"incluida, L{level}")}";
            }).ToList()
            : [];
        return new(technology, line, tier, tierOf(ManagedServiceLine.Microsoft365), tierOf(ManagedServiceLine.Azure),
            PlanActivities.Current.Version, activities.Count > 0, listed);
    }

    private static async Task<SupportChatDto> ChatAsync(
        AppDbContext db, Guid organizationId, SupportConversation? conversation, ISupportAssistant assistant, AssistantOptions options, ICurrentUser user, TimeProvider clock,
        CancellationToken ct)
    {
        var usage = await UsageAsync(db, organizationId, conversation, assistant, options, user, clock, ct);
        if (conversation is null)
        {
            return new(null, null, assistant.IsAvailable, null, [], null, usage);
        }
        var messages = await MessagesAsync(db, conversation.Id, includeInternal: false, ct);
        var supportCase = await db.SupportCases.AsNoTracking().Where(c => c.ConversationId == conversation.Id)
            .Select(c => new SupportCaseSummaryDto(c.Id, c.Number, c.Subject, c.Status, c.Level)).FirstOrDefaultAsync(ct);
        return new(conversation.Id, conversation.Status, assistant.IsAvailable, supportCase, messages, conversation.Technology, usage);
    }

    /// <summary>The answers left for the chat's counter (SUPPORT-05); null without a model or a signed-in user.</summary>
    private static async Task<SupportAssistantUsageDto?> UsageAsync(
        AppDbContext db, Guid organizationId, SupportConversation? conversation, ISupportAssistant assistant, AssistantOptions options, ICurrentUser user,
        TimeProvider clock, CancellationToken ct)
    {
        if (!assistant.IsAvailable || user.ObjectId is not { } userId)
        {
            return null;
        }
        var plan = await PlanActivities.CustomerPlanAsync(db, organizationId, clock.GetUtcNow(), ct);
        var tier = TierFor(plan, conversation?.Technology);
        var sessionLimit = options.SessionAnswers.For(tier);
        var sessionUsed = conversation is null ? 0 : await SessionAnswersAsync(db, conversation.Id, ct);
        var (daily, monthly) = options.DailyAnswersPerUser > 0 || options.MonthlyAnswersPerUser > 0 ? await AnswerCountsAsync(db, userId, clock, ct) : (0, 0);
        var left = new List<(AssistantLimit Limit, int Left)>();
        if (options.MonthlyAnswersPerUser > 0)
        {
            left.Add((AssistantLimit.Monthly, options.MonthlyAnswersPerUser - monthly));
        }
        if (options.DailyAnswersPerUser > 0)
        {
            left.Add((AssistantLimit.Daily, options.DailyAnswersPerUser - daily));
        }
        if (sessionLimit is { } limit)
        {
            left.Add((AssistantLimit.Session, limit - sessionUsed));
        }
        int? remaining = left.Count == 0 ? null : Math.Max(0, left.Min(l => l.Left));
        var reached = left.Where(l => l.Left <= 0).Select(l => (AssistantLimit?)l.Limit).FirstOrDefault();
        return new(conversation?.Technology, tier, sessionLimit, sessionUsed, remaining, reached);
    }

    private static async Task<List<string>> SubscriptionsAsync(AppDbContext db, Guid organizationId, CancellationToken ct)
    {
        var rows = await db.CustomerSubscriptions.AsNoTracking()
            .Where(s => s.OrganizationId == organizationId && s.Status == "active")
            .Select(s => new { s.OfferName, s.FriendlyName, s.Quantity, s.TermDuration, s.BillingCycle }).Take(100).ToListAsync(ct);
        return rows.Select(s => $"{s.OfferName ?? s.FriendlyName} × {s.Quantity} ({s.TermDuration}, {s.BillingCycle})").Order().ToList();
    }

    // ----- Customer cases (SUPPORT-04) -----

    /// <summary>Most cases a customer list returns; the newest activity first.</summary>
    public const int CustomerCaseListLimit = 200;

    private static IQueryable<CustomerSupportCaseDto> ProjectForCustomer(AppDbContext db, IQueryable<SupportCase> query, Guid? userId) =>
        from c in query
        join v in db.SupportConversations on c.ConversationId equals v.Id
        select new CustomerSupportCaseDto(c.Id, c.Number, c.Subject, c.Product, c.Severity, c.Status, c.Level, c.RequestedByName,
            userId != null && c.RequestedBy == userId, c.CreatedAt, v.LastMessageAt, c.ResolvedAt);

    /// <summary>
    /// The cases of the organization the caller can see: their own, or every case of the organization for its customer
    /// admins. The query filters and RLS decide; this endpoint only narrows to the organization in the route.
    /// </summary>
    private static async Task<IResult> ListCustomerCasesAsync(Guid organizationId, AppDbContext db, ICurrentUser user, bool open = false, CancellationToken ct = default)
    {
        if (!await db.Organizations.AnyAsync(o => o.Id == organizationId, ct))
        {
            return Results.NotFound();
        }
        var query = db.SupportCases.AsNoTracking().Where(c => c.OrganizationId == organizationId);
        if (open)
        {
            query = query.Where(c => c.Status != SupportCaseStatus.Resolved && c.Status != SupportCaseStatus.Closed);
        }
        var rows = await ProjectForCustomer(db, query, user.ObjectId).ToListAsync(ct);
        return Results.Ok(rows.OrderByDescending(c => c.LastMessageAt).Take(CustomerCaseListLimit).ToList());
    }

    private static async Task<IResult> GetCustomerCaseAsync(Guid organizationId, Guid caseId, AppDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var dto = await ProjectForCustomer(db, db.SupportCases.AsNoTracking().Where(c => c.Id == caseId && c.OrganizationId == organizationId), user.ObjectId)
            .SingleOrDefaultAsync(ct);
        if (dto is null)
        {
            return Results.NotFound();
        }
        var conversation = await db.SupportCases.AsNoTracking().Where(c => c.Id == caseId)
            .Join(db.SupportConversations, c => c.ConversationId, v => v.Id, (c, v) => new { v.Id, v.Status }).SingleAsync(ct);
        // Never the internal notes, whoever asks (partner staff reading through the customer route included).
        var messages = await MessagesAsync(db, conversation.Id, includeInternal: false, ct);
        return Results.Ok(new CustomerSupportCaseDetailDto(dto, dto.IsMine && conversation.Status != SupportConversationStatus.Closed, messages));
    }

    // ----- Partner console -----

    private static IResult Settings(ISupportAssistant assistant, IItsmConnector itsm, IOptions<SupportOptions> options) =>
        Results.Ok(new SupportSettingsDto(assistant.IsAvailable, assistant.IsAvailable ? options.Value.Assistant.Model : null,
            itsm.IsConfigured, itsm.IsConfigured ? itsm.DisplayName : null));

    private static IQueryable<SupportCaseDto> Project(AppDbContext db, IQueryable<SupportCase> query) =>
        from c in query
        join o in db.Organizations on c.OrganizationId equals o.Id
        join v in db.SupportConversations on c.ConversationId equals v.Id
        select new SupportCaseDto(c.Id, c.Number, c.OrganizationId, o.Name, c.ConversationId, c.Subject, c.Summary, c.Product, c.Severity, c.Status,
            c.Level, c.RequestedByName, c.RequestedByEmail, c.AssignedTo, c.AssignedToName, c.ExternalSystem, c.ExternalTicketId,
            c.ExternalTicketUrl, c.EscalatedAt, c.ResolvedAt, c.CreatedAt, v.LastMessageAt);

    private static async Task<IResult> ListCasesAsync(AppDbContext db, SupportCaseStatus? status = null, SupportLevel? level = null, bool open = false, CancellationToken ct = default)
    {
        var query = db.SupportCases.AsNoTracking();
        if (status is { } s)
        {
            query = query.Where(c => c.Status == s);
        }
        if (level is { } l)
        {
            query = query.Where(c => c.Level == l);
        }
        if (open)
        {
            query = query.Where(c => c.Status != SupportCaseStatus.Resolved && c.Status != SupportCaseStatus.Closed);
        }
        var rows = await Project(db, query).ToListAsync(ct);
        return Results.Ok(rows.OrderByDescending(c => c.LastMessageAt).Take(500));
    }

    private static async Task<IResult> GetCaseAsync(Guid id, AppDbContext db, CancellationToken ct) =>
        await DetailAsync(db, id, ct) is { } detail ? Results.Ok(detail) : Results.NotFound();

    private static async Task<SupportCaseDetailDto?> DetailAsync(AppDbContext db, Guid id, CancellationToken ct)
    {
        var dto = await Project(db, db.SupportCases.AsNoTracking().Where(c => c.Id == id)).SingleOrDefaultAsync(ct);
        return dto is null ? null : new(dto, await MessagesAsync(db, dto.ConversationId, includeInternal: true, ct));
    }

    private static async Task<IResult> ReplyAsync(
        Guid id, ReplyToCaseRequest request, AppDbContext db, ICurrentUser user, HttpContext http, IOptions<SupportOptions> options, TimeProvider clock, CancellationToken ct)
    {
        var text = request.Text?.Trim() ?? "";
        if (text.Length is < 1 or > MessageMaxLength)
        {
            return Invalid("text", $"Write a reply of up to {MessageMaxLength} characters.");
        }
        var agent = AgentName(http);
        var refused = await WriteAsync<IResult?>(db, await CaseLockAsync(db, id, ct), async () =>
        {
            if (await LoadAsync(db, id, ct) is not var (supportCase, conversation))
            {
                return Results.NotFound();
            }
            if (supportCase.Status == SupportCaseStatus.Closed)
            {
                return Results.Conflict(new { title = "The case is closed." });
            }
            Append(db, conversation, SupportMessageRole.Agent, text, agent, clock, request.Internal);
            supportCase.AssignedTo ??= user.ObjectId;
            supportCase.AssignedToName ??= agent;
            if (!request.Internal)
            {
                if (supportCase.Status is SupportCaseStatus.New or SupportCaseStatus.InProgress)
                {
                    supportCase.Status = SupportCaseStatus.WaitingCustomer;
                }
                await NotifyRequesterAsync(db, supportCase, SupportCaseUpdateKind.AgentReplied, options.Value.CustomerNotices, user, clock, ct);
            }
            await db.SaveChangesAsync(ct);
            return (IResult?)null;
        }, ct);
        return refused ?? Results.Ok(await DetailAsync(db, id, ct));
    }

    private static async Task<IResult> AssignAsync(Guid id, AppDbContext db, ICurrentUser user, HttpContext http, CancellationToken ct)
    {
        var agent = AgentName(http);
        var found = await WriteAsync(db, await CaseLockAsync(db, id, ct), async () =>
        {
            var supportCase = await db.SupportCases.FirstOrDefaultAsync(c => c.Id == id, ct);
            if (supportCase is null)
            {
                return false;
            }
            supportCase.AssignedTo = user.ObjectId;
            supportCase.AssignedToName = agent;
            if (supportCase.Status == SupportCaseStatus.New)
            {
                supportCase.Status = SupportCaseStatus.InProgress;
            }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return found ? Results.Ok(await DetailAsync(db, id, ct)) : Results.NotFound();
    }

    private static async Task<IResult> UpdateStatusAsync(
        Guid id, UpdateCaseStatusRequest request, AppDbContext db, ICurrentUser user, IOptions<SupportOptions> options, TimeProvider clock, CancellationToken ct)
    {
        if (!Enum.IsDefined(request.Status))
        {
            return Invalid("status", "Unknown status.");
        }
        var found = await WriteAsync(db, await CaseLockAsync(db, id, ct), async () =>
        {
            if (await LoadAsync(db, id, ct) is not var (supportCase, conversation))
            {
                return false;
            }
            if (supportCase.Status == request.Status)
            {
                return true;
            }
            supportCase.Status = request.Status;
            var finished = request.Status is SupportCaseStatus.Resolved or SupportCaseStatus.Closed;
            supportCase.ResolvedAt = finished ? supportCase.ResolvedAt ?? clock.GetUtcNow() : null;
            switch (request.Status)
            {
                case SupportCaseStatus.Resolved:
                    Append(db, conversation, SupportMessageRole.System, $"Marcamos el caso {supportCase.Number} como resuelto. Si el problema sigue, escribe aquí y lo retomamos.", null, clock);
                    await NotifyRequesterAsync(db, supportCase, SupportCaseUpdateKind.Resolved, options.Value.CustomerNotices, user, clock, ct);
                    break;
                case SupportCaseStatus.Closed:
                    Append(db, conversation, SupportMessageRole.System, $"Cerramos el caso {supportCase.Number}.", null, clock);
                    conversation.Status = SupportConversationStatus.Closed;
                    break;
                default:
                    // Reopened from the console: the customer's chat is attached to the case again.
                    conversation.Status = SupportConversationStatus.Escalated;
                    break;
            }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return found ? Results.Ok(await DetailAsync(db, id, ct)) : Results.NotFound();
    }

    private static async Task<IResult> EscalateCaseAsync(
        Guid id, EscalateCaseRequest request, AppDbContext db, ICurrentUser user, HttpContext http, IItsmConnector itsm, IOptions<SupportOptions> options,
        TimeProvider clock, CancellationToken ct)
    {
        var note = request.Note?.Trim();
        if (request.Level is not (SupportLevel.L2 or SupportLevel.L3) || note is not { Length: >= 10 and <= MessageMaxLength })
        {
            return Invalid("escalation", $"Choose L2 or L3 and explain why in 10 to {MessageMaxLength} characters.");
        }
        if (await LoadAsync(db, id, ct) is not var (supportCase, conversation))
        {
            return Results.NotFound();
        }
        if (supportCase.Status is SupportCaseStatus.Resolved or SupportCaseStatus.Closed)
        {
            return Results.Conflict(new { title = "A finished case cannot be escalated. Reopen it first." });
        }

        var agent = AgentName(http);
        string detail;
        ItsmTicket? ticket = null;
        if (itsm.IsConfigured)
        {
            var organization = await db.Organizations.AsNoTracking().Where(o => o.Id == supportCase.OrganizationId)
                .Select(o => new { o.Name, o.PartnerCenterTenantId }).SingleAsync(ct);
            var transcript = (await MessagesAsync(db, conversation.Id, includeInternal: true, ct))
                .Select(m => new ItsmTranscriptEntry(m.IsInternal ? "InternalNote" : m.Role.ToString(), m.AuthorName, m.Body, m.CreatedAt)).ToList();
            try
            {
                ticket = await itsm.CreateTicketAsync(new ItsmTicketRequest(supportCase.Number, request.Level, supportCase.Subject, supportCase.Summary,
                    supportCase.Product, supportCase.Severity, supportCase.OrganizationId, organization.Name, organization.PartnerCenterTenantId,
                    supportCase.RequestedByName, supportCase.RequestedByEmail, note, agent, transcript), ct);
            }
            catch (ItsmException ex)
            {
                // Nothing changed: the agent can retry, or keep working the case at its current level.
                return Results.Problem(title: "The ITSM tool did not accept the ticket.", detail: ex.Message, statusCode: StatusCodes.Status502BadGateway);
            }
            detail = ticket.Id is null ? $"Enviado a {itsm.DisplayName}." : $"Ticket {ticket.Id} en {itsm.DisplayName}.";
        }
        else
        {
            detail = "Sin conector ITSM configurado: el seguimiento del nivel es manual.";
        }

        // The ticket exists now: its reference is saved even if the case changed meanwhile, without calling the ITSM again.
        await WriteAsync(db, await CaseLockAsync(db, id, ct), async () =>
        {
            var (current, thread) = (await LoadAsync(db, id, ct))!.Value;
            if (ticket is not null)
            {
                current.ExternalSystem = itsm.DisplayName;
                current.ExternalTicketId = Clip(ticket.Id, 128);
                current.ExternalTicketUrl = Clip(ticket.Url, 500);
            }
            current.Level = request.Level;
            current.EscalatedAt = clock.GetUtcNow();
            if (current.Status == SupportCaseStatus.New)
            {
                current.Status = SupportCaseStatus.InProgress;
            }
            Append(db, thread, SupportMessageRole.System, $"Escalado a {request.Level} por {agent}. {detail} Motivo: {note}", null, clock, isInternal: true);
            Append(db, thread, SupportMessageRole.System, $"Pasamos tu caso {current.Number} a nuestro equipo especializado (nivel {(int)request.Level}). Te seguimos informando por este chat.", null, clock);
            await NotifyRequesterAsync(db, current, SupportCaseUpdateKind.Escalated, options.Value.CustomerNotices, user, clock, ct);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return Results.Ok(await DetailAsync(db, id, ct));
    }

    /// <summary>
    /// Tells the customer who opened the case that an agent answered, or that the case was resolved or escalated, so they
    /// do not have to keep the chat open (SUPPORT-02). The notice says what happened and where to read it, never the
    /// message itself, and at most one goes out per case in <see cref="CustomerNoticeOptions.MinInterval"/>.
    /// </summary>
    private static async Task NotifyRequesterAsync(
        AppDbContext db, SupportCase supportCase, SupportCaseUpdateKind kind, CustomerNoticeOptions options, ICurrentUser user, TimeProvider clock, CancellationToken ct)
    {
        if (!options.Enabled || supportCase.RequestedBy is null)
        {
            return;
        }
        var now = clock.GetUtcNow();
        var since = now.Add(-options.MinInterval).ToUnixTimeMilliseconds();
        var caseId = supportCase.Id.ToString();
        var recent = await db.OutboxMessages.AsNoTracking().AnyAsync(m =>
            m.Type == nameof(SupportCaseUpdated) && m.OrganizationId == supportCase.OrganizationId && m.OccurredAtMs >= since && m.Payload.Contains(caseId), ct);
        if (recent)
        {
            return;
        }
        var evt = new SupportCaseUpdated(supportCase.OrganizationId, supportCase.Id, supportCase.Number, supportCase.Subject, kind,
            supportCase.Level.ToString(), supportCase.RequestedBy, supportCase.RequestedByEmail);
        db.OutboxMessages.Add(OutboxMessage.For(evt, now, user.CorrelationId));
    }

    // ----- Shared -----

    private static async Task<(SupportCase Case, SupportConversation Conversation)?> LoadAsync(AppDbContext db, Guid id, CancellationToken ct)
    {
        var supportCase = await db.SupportCases.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (supportCase is null)
        {
            return null;
        }
        return (supportCase, await db.SupportConversations.SingleAsync(c => c.Id == supportCase.ConversationId, ct));
    }

    private static async Task<List<SupportMessageDto>> MessagesAsync(AppDbContext db, Guid conversationId, bool includeInternal, CancellationToken ct) =>
        await db.SupportMessages.AsNoTracking()
            .Where(m => m.ConversationId == conversationId && (includeInternal || !m.IsInternal))
            .OrderBy(m => m.Sequence)
            .Select(m => new SupportMessageDto(m.Id, m.Role, m.Body, m.AuthorName, m.IsInternal, m.CreatedAt)).ToListAsync(ct);

    private static void Append(
        AppDbContext db, SupportConversation conversation, SupportMessageRole role, string body, string? author, TimeProvider clock, bool isInternal = false)
    {
        conversation.MessageCount++;
        conversation.LastMessageAt = clock.GetUtcNow();
        db.SupportMessages.Add(new SupportMessage
        {
            ConversationId = conversation.Id,
            OrganizationId = conversation.OrganizationId,
            Sequence = conversation.MessageCount,
            Role = role,
            Body = body,
            AuthorName = author,
            IsInternal = isInternal,
        });
    }

    /// <summary>Hands the conversation to the partner's first line. The outbox announces the new case to the partner.</summary>
    private static void OpenCase(AppDbContext db, SupportConversation conversation, AssistantEscalation escalation, TimeProvider clock)
    {
        var now = clock.GetUtcNow();
        var supportCase = new SupportCase
        {
            OrganizationId = conversation.OrganizationId,
            ConversationId = conversation.Id,
            Number = $"SUP-{now:yyMMdd}-{Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3))}",
            Subject = escalation.Subject,
            Summary = string.IsNullOrWhiteSpace(escalation.Summary) ? null : escalation.Summary,
            Product = escalation.Product,
            Severity = escalation.Severity,
            RequestedBy = conversation.UserObjectId,
            RequestedByName = conversation.UserName,
            RequestedByEmail = conversation.UserEmail,
        };
        db.SupportCases.Add(supportCase);
        conversation.Status = SupportConversationStatus.Escalated;
        Append(db, conversation, SupportMessageRole.System, $"Abrimos el caso {supportCase.Number}. {HandOffNotice}", null, clock);
    }

    private static string AgentName(HttpContext http) =>
        Clip(http.User.Identity?.Name ?? http.User.FindFirst("name")?.Value, 200) ?? "Soporte";

    private static string? Clip(string? value, int max) => value is { Length: var l } && l > max ? value[..max] : value;

    private static IResult Invalid(string key, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [key] = [message] });
}
