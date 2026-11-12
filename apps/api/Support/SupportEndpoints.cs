using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Support;

public sealed record SendSupportMessageRequest(string? Text);
public sealed record EscalateChatRequest(string? Reason);
public sealed record ReplyToCaseRequest(string? Text, bool Internal = false);
public sealed record UpdateCaseStatusRequest(SupportCaseStatus Status);
public sealed record EscalateCaseRequest(SupportLevel Level, string? Note);

public sealed record SupportMessageDto(Guid Id, SupportMessageRole Role, string Body, string? AuthorName, bool IsInternal, DateTimeOffset CreatedAt);

/// <summary>What the customer sees of their case in the chat.</summary>
public sealed record SupportCaseSummaryDto(Guid Id, string Number, string Subject, SupportCaseStatus Status, SupportLevel Level);

/// <summary>The customer's current chat. <c>ConversationId</c> is null until the first message.</summary>
public sealed record SupportChatDto(
    Guid? ConversationId, SupportConversationStatus? Status, bool AssistantAvailable, SupportCaseSummaryDto? Case, List<SupportMessageDto> Messages);

public sealed record SupportCaseDto(
    Guid Id, string Number, Guid OrganizationId, string OrganizationName, Guid ConversationId, string Subject, string? Summary, string? Product,
    SupportSeverity Severity, SupportCaseStatus Status, SupportLevel Level, string? RequestedByName, string? RequestedByEmail,
    Guid? AssignedTo, string? AssignedToName, string? ExternalSystem, string? ExternalTicketId, string? ExternalTicketUrl,
    DateTimeOffset? EscalatedAt, DateTimeOffset? ResolvedAt, DateTimeOffset CreatedAt, DateTimeOffset LastMessageAt);

public sealed record SupportCaseDetailDto(SupportCaseDto Case, List<SupportMessageDto> Messages);

/// <summary>What the console needs to know about the integrations, without any secret.</summary>
public sealed record SupportSettingsDto(bool AssistantEnabled, string? AssistantModel, bool ItsmEnabled, string? ItsmName);

/// <summary>
/// Support (SUPPORT-01). Customers chat with the assistant from the self-service portal; what it cannot solve becomes a
/// case for the partner's first line, answered from the console in the same thread and sent to the ITSM tool for L2/L3.
/// </summary>
public static class SupportEndpoints
{
    public const int MessageMaxLength = 4000;

    public const string HandOffNotice = "Un agente de soporte humano de TIGO continúa la conversación aquí; te responderemos en este mismo chat.";

    public const string IdleNotice = "Cerramos la conversación anterior por inactividad. Empezamos una nueva.";

    public const string DailyQuotaNotice =
        "Alcanzaste el límite diario de consultas al asistente. Puedes volver a consultarlo mañana o usar «Hablar con un agente» para que nuestro equipo de soporte te atienda.";

    public const string MonthlyQuotaNotice =
        "Alcanzaste el límite mensual de consultas al asistente. Usa «Hablar con un agente» para que nuestro equipo de soporte te atienda.";

    public static IServiceCollection AddSupport(this IServiceCollection services)
    {
        services.AddOptions<SupportOptions>().BindConfiguration(SupportOptions.Section)
            .Validate(o => !o.Itsm.Enabled || o.Itsm.IsConfigured, "Support:Itsm:Url must be an https URL when the ITSM connector is enabled.")
            .Validate(o => !o.Itsm.Enabled || o.Itsm.Provider != ItsmProvider.ServiceNow || !string.IsNullOrWhiteSpace(o.Itsm.Username),
                "Support:Itsm:Username is required for ServiceNow.")
            .Validate(o => o.Assistant.MaxTokens >= 1024 && o.Assistant.HistoryLimit >= 2, "Support:Assistant needs MaxTokens of at least 1024 and HistoryLimit of at least 2.")
            .Validate(o => o.Assistant.IdleTimeout >= TimeSpan.FromMinutes(1) && o.Assistant.DailyAnswersPerUser >= 0 && o.Assistant.MonthlyAnswersPerUser >= 0,
                "Support:Assistant needs an IdleTimeout of at least one minute and quotas of 0 (no limit) or more.")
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
        var conversation = await CurrentConversationAsync(db, organizationId, user, ct);
        if (conversation is not null && CloseIfIdle(conversation, options.Value.Assistant, clock))
        {
            await db.SaveChangesAsync(ct);
            conversation = null;
        }
        return Results.Ok(await ChatAsync(db, conversation, assistant, ct));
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

        var conversation = await CurrentConversationAsync(db, organizationId, user, ct);
        var expired = conversation is not null && CloseIfIdle(conversation, options.Value.Assistant, clock);
        if (conversation is null || expired)
        {
            conversation = new SupportConversation
            {
                OrganizationId = organizationId,
                UserObjectId = userId,
                UserName = Clip(http.User.Identity?.Name ?? http.User.FindFirst("name")?.Value, 200),
                UserEmail = Clip(http.User.FindFirst("email")?.Value ?? http.User.FindFirst(MeEndpoints.UserPrincipalNameClaim)?.Value, 256),
            };
            db.SupportConversations.Add(conversation);
            if (expired)
            {
                // The customer wrote in a chat that had gone quiet: they see why the earlier messages are gone.
                Append(db, conversation, SupportMessageRole.System, IdleNotice, null, clock);
            }
        }
        Append(db, conversation, SupportMessageRole.Customer, text, conversation.UserName, clock);

        if (conversation.Status == SupportConversationStatus.Escalated)
        {
            // An agent has the conversation: the message goes to the case, and a case waiting on the customer moves again.
            var supportCase = await db.SupportCases.FirstOrDefaultAsync(c => c.ConversationId == conversation.Id, ct);
            if (supportCase is { Status: SupportCaseStatus.WaitingCustomer or SupportCaseStatus.Resolved })
            {
                supportCase.Status = SupportCaseStatus.InProgress;
                supportCase.ResolvedAt = null;
            }
            await db.SaveChangesAsync(ct);
            return Results.Ok(await ChatAsync(db, conversation, assistant, ct));
        }

        // Saved before calling the model, so the question is kept even if the answer fails.
        await db.SaveChangesAsync(ct);
        if (!assistant.IsAvailable)
        {
            // Without a model the chat is a guided way to open a case.
            OpenCase(db, conversation, new("Solicitud de soporte: " + Clip(text, 150), text, null, SupportSeverity.Medium), clock);
            await db.SaveChangesAsync(ct);
            return Results.Ok(await ChatAsync(db, conversation, assistant, ct));
        }

        if (await QuotaNoticeAsync(db, userId, options.Value.Assistant, clock, ct) is { } quotaNotice)
        {
            // Out of quota the model is not called; the conversation stays open so the customer can ask for an agent.
            Append(db, conversation, SupportMessageRole.System, quotaNotice, null, clock);
            await db.SaveChangesAsync(ct);
            return Results.Ok(await ChatAsync(db, conversation, assistant, ct));
        }

        var history = await db.SupportMessages.AsNoTracking().Where(m => m.ConversationId == conversation.Id && !m.IsInternal)
            .OrderBy(m => m.Sequence).Select(m => new AssistantTurn(m.Role, m.Body)).ToListAsync(ct);
        var subscriptions = options.Value.Assistant.IncludeSubscriptions ? await SubscriptionsAsync(db, organizationId, ct) : [];
        var reply = await assistant.ReplyAsync(new AssistantContext(subscriptions), history, ct);

        if (reply.Text.Length > 0)
        {
            Append(db, conversation, SupportMessageRole.Assistant, Clip(reply.Text, SupportMessage.BodyMaxLength)!, "Asistente", clock);
        }
        if (reply.Escalation is { } escalation)
        {
            OpenCase(db, conversation, escalation, clock);
        }
        await db.SaveChangesAsync(ct);
        return Results.Ok(await ChatAsync(db, conversation, assistant, ct));
    }

    private static async Task<IResult> EscalateChatAsync(
        Guid organizationId, EscalateChatRequest request, AppDbContext db, ICurrentUser user, ISupportAssistant assistant, TimeProvider clock, CancellationToken ct)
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
        var conversation = await CurrentConversationAsync(db, organizationId, user, ct);
        if (conversation is null)
        {
            return Invalid("conversation", "Describe what you need before asking for an agent.");
        }
        if (conversation.Status == SupportConversationStatus.Open)
        {
            var first = await db.SupportMessages.AsNoTracking().Where(m => m.ConversationId == conversation.Id && m.Role == SupportMessageRole.Customer)
                .OrderBy(m => m.Sequence).Select(m => m.Body).FirstAsync(ct);
            var summary = string.IsNullOrEmpty(reason) ? "El cliente pidió hablar con un agente." : reason;
            OpenCase(db, conversation, new(Clip(first, 150)!, summary, null, SupportSeverity.Medium), clock);
            await db.SaveChangesAsync(ct);
        }
        return Results.Ok(await ChatAsync(db, conversation, assistant, ct));
    }

    private static async Task<IResult> CloseChatAsync(Guid organizationId, AppDbContext db, ICurrentUser user, ISupportAssistant assistant, TimeProvider clock, CancellationToken ct)
    {
        if (!await db.Organizations.AnyAsync(o => o.Id == organizationId, ct))
        {
            return Results.NotFound();
        }
        var conversation = await CurrentConversationAsync(db, organizationId, user, ct);
        if (conversation is not null)
        {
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
        }
        return Results.Ok(await ChatAsync(db, null, assistant, ct));
    }

    /// <summary>The caller's own conversation that is still going on. Partner staff see every row, hence the explicit user.</summary>
    private static async Task<SupportConversation?> CurrentConversationAsync(AppDbContext db, Guid organizationId, ICurrentUser user, CancellationToken ct)
    {
        var open = await db.SupportConversations
            .Where(c => c.OrganizationId == organizationId && c.UserObjectId == user.ObjectId && c.Status != SupportConversationStatus.Closed)
            .ToListAsync(ct);
        return open.OrderByDescending(c => c.CreatedAt).FirstOrDefault();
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
        // Dates are compared in memory: SQLite (tests, local) cannot compare DateTimeOffset columns.
        var answered = await db.SupportMessages.AsNoTracking()
            .Where(m => m.Role == SupportMessageRole.Assistant && db.SupportConversations.Any(c => c.Id == m.ConversationId && c.UserObjectId == userId))
            .Select(m => m.CreatedAt).ToListAsync(ct);
        var now = clock.GetUtcNow();
        if (options.MonthlyAnswersPerUser > 0 && answered.Count(at => at > now.AddDays(-30)) >= options.MonthlyAnswersPerUser)
        {
            return MonthlyQuotaNotice;
        }
        return options.DailyAnswersPerUser > 0 && answered.Count(at => at > now.AddDays(-1)) >= options.DailyAnswersPerUser ? DailyQuotaNotice : null;
    }

    private static async Task<SupportChatDto> ChatAsync(AppDbContext db, SupportConversation? conversation, ISupportAssistant assistant, CancellationToken ct)
    {
        if (conversation is null)
        {
            return new(null, null, assistant.IsAvailable, null, []);
        }
        var messages = await MessagesAsync(db, conversation.Id, includeInternal: false, ct);
        var supportCase = await db.SupportCases.AsNoTracking().Where(c => c.ConversationId == conversation.Id)
            .Select(c => new SupportCaseSummaryDto(c.Id, c.Number, c.Subject, c.Status, c.Level)).FirstOrDefaultAsync(ct);
        return new(conversation.Id, conversation.Status, assistant.IsAvailable, supportCase, messages);
    }

    private static async Task<List<string>> SubscriptionsAsync(AppDbContext db, Guid organizationId, CancellationToken ct)
    {
        var rows = await db.CustomerSubscriptions.AsNoTracking()
            .Where(s => s.OrganizationId == organizationId && s.Status == "active")
            .Select(s => new { s.OfferName, s.FriendlyName, s.Quantity, s.TermDuration, s.BillingCycle }).Take(100).ToListAsync(ct);
        return rows.Select(s => $"{s.OfferName ?? s.FriendlyName} × {s.Quantity} ({s.TermDuration}, {s.BillingCycle})").Order().ToList();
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

    private static async Task<IResult> ReplyAsync(Guid id, ReplyToCaseRequest request, AppDbContext db, ICurrentUser user, HttpContext http, TimeProvider clock, CancellationToken ct)
    {
        var text = request.Text?.Trim() ?? "";
        if (text.Length is < 1 or > MessageMaxLength)
        {
            return Invalid("text", $"Write a reply of up to {MessageMaxLength} characters.");
        }
        if (await LoadAsync(db, id, ct) is not var (supportCase, conversation))
        {
            return Results.NotFound();
        }
        if (supportCase.Status == SupportCaseStatus.Closed)
        {
            return Results.Conflict(new { title = "The case is closed." });
        }
        var agent = AgentName(http);
        Append(db, conversation, SupportMessageRole.Agent, text, agent, clock, request.Internal);
        supportCase.AssignedTo ??= user.ObjectId;
        supportCase.AssignedToName ??= agent;
        if (!request.Internal && supportCase.Status is SupportCaseStatus.New or SupportCaseStatus.InProgress)
        {
            supportCase.Status = SupportCaseStatus.WaitingCustomer;
        }
        await db.SaveChangesAsync(ct);
        return Results.Ok(await DetailAsync(db, id, ct));
    }

    private static async Task<IResult> AssignAsync(Guid id, AppDbContext db, ICurrentUser user, HttpContext http, CancellationToken ct)
    {
        var supportCase = await db.SupportCases.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (supportCase is null)
        {
            return Results.NotFound();
        }
        supportCase.AssignedTo = user.ObjectId;
        supportCase.AssignedToName = AgentName(http);
        if (supportCase.Status == SupportCaseStatus.New)
        {
            supportCase.Status = SupportCaseStatus.InProgress;
        }
        await db.SaveChangesAsync(ct);
        return Results.Ok(await DetailAsync(db, id, ct));
    }

    private static async Task<IResult> UpdateStatusAsync(Guid id, UpdateCaseStatusRequest request, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (!Enum.IsDefined(request.Status))
        {
            return Invalid("status", "Unknown status.");
        }
        if (await LoadAsync(db, id, ct) is not var (supportCase, conversation))
        {
            return Results.NotFound();
        }
        if (supportCase.Status != request.Status)
        {
            supportCase.Status = request.Status;
            var finished = request.Status is SupportCaseStatus.Resolved or SupportCaseStatus.Closed;
            supportCase.ResolvedAt = finished ? supportCase.ResolvedAt ?? clock.GetUtcNow() : null;
            switch (request.Status)
            {
                case SupportCaseStatus.Resolved:
                    Append(db, conversation, SupportMessageRole.System, $"Marcamos el caso {supportCase.Number} como resuelto. Si el problema sigue, escribe aquí y lo retomamos.", null, clock);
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
        }
        return Results.Ok(await DetailAsync(db, id, ct));
    }

    private static async Task<IResult> EscalateCaseAsync(
        Guid id, EscalateCaseRequest request, AppDbContext db, HttpContext http, IItsmConnector itsm, TimeProvider clock, CancellationToken ct)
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
        if (itsm.IsConfigured)
        {
            var organization = await db.Organizations.AsNoTracking().Where(o => o.Id == supportCase.OrganizationId)
                .Select(o => new { o.Name, o.PartnerCenterTenantId }).SingleAsync(ct);
            var transcript = (await MessagesAsync(db, conversation.Id, includeInternal: true, ct))
                .Select(m => new ItsmTranscriptEntry(m.IsInternal ? "InternalNote" : m.Role.ToString(), m.AuthorName, m.Body, m.CreatedAt)).ToList();
            ItsmTicket ticket;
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
            supportCase.ExternalSystem = itsm.DisplayName;
            supportCase.ExternalTicketId = Clip(ticket.Id, 128);
            supportCase.ExternalTicketUrl = Clip(ticket.Url, 500);
            detail = ticket.Id is null ? $"Enviado a {itsm.DisplayName}." : $"Ticket {ticket.Id} en {itsm.DisplayName}.";
        }
        else
        {
            detail = "Sin conector ITSM configurado: el seguimiento del nivel es manual.";
        }

        supportCase.Level = request.Level;
        supportCase.EscalatedAt = clock.GetUtcNow();
        if (supportCase.Status == SupportCaseStatus.New)
        {
            supportCase.Status = SupportCaseStatus.InProgress;
        }
        Append(db, conversation, SupportMessageRole.System, $"Escalado a {request.Level} por {agent}. {detail} Motivo: {note}", null, clock, isInternal: true);
        Append(db, conversation, SupportMessageRole.System, $"Pasamos tu caso {supportCase.Number} a nuestro equipo especializado (nivel {(int)request.Level}). Te seguimos informando por este chat.", null, clock);
        await db.SaveChangesAsync(ct);
        return Results.Ok(await DetailAsync(db, id, ct));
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
