using System.Threading.Channels;
using CspCommerce.Api.Domain;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Provisioning;

public sealed record ProvisionRequest(string? ConfirmOrderNumber, bool DryRun = true);

public sealed record ProvisioningOperationDto(
    Guid Id, Guid OrderLineId, OrderLineKind Kind, ProvisioningMode Mode, ProvisioningStatus Status, int Attempts,
    string? PartnerCenterOrderId, string? PartnerCenterSubscriptionId, string? RequestPayload, string? Error,
    DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt,
    // PROV-AVAIL-01: the stable reason of a failure (the portal explains it in Spanish or English) and what Partner Center
    // answered (code, description, request ID and the cart's line errors).
    string? FailureCode = null, PartnerCenterErrorDetail? PartnerCenterError = null);

/// <summary>Answer of a provisioning request that was accepted and queued.</summary>
public sealed record ProvisioningStartedDto(Guid OrderId, ProvisioningMode Mode, OrderStatus OrderStatus, int Added, int Resumed);

public sealed class ProvisioningQueue
{
    private readonly Channel<(Guid OrderId, ProvisioningMode Mode)> _channel =
        Channel.CreateUnbounded<(Guid, ProvisioningMode)>(new UnboundedChannelOptions { SingleReader = true });

    public ValueTask EnqueueAsync(Guid orderId, ProvisioningMode mode, CancellationToken ct) => _channel.Writer.WriteAsync((orderId, mode), ct);

    public IAsyncEnumerable<(Guid OrderId, ProvisioningMode Mode)> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

public sealed class ProvisioningWorker(ProvisioningQueue queue, IServiceScopeFactory scopes, TimeProvider clock, ILogger<ProvisioningWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var (orderId, mode) in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
                await using var db = new AppDbContext(options, new SystemActor(orderId.ToString()), clock);
                await scope.ServiceProvider.GetRequiredService<ProvisioningService>().RunAsync(db, orderId, mode, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Provisioning of order {OrderId} ({Mode}) crashed", orderId, mode);
            }
        }
    }
}

public static class ProvisioningEndpoints
{
    public static IServiceCollection AddProvisioning(this IServiceCollection services)
    {
        services.AddScoped<ProvisioningService>();
        services.AddSingleton<ProvisioningQueue>();
        services.AddHostedService<ProvisioningWorker>();
        // SYNC-ONLINE-01: replaces the SUBS-NEW-01 pending purchase worker (which it still runs, see PendingChangesWorker).
        services.AddSingleton<PendingChangesReconciler>();
        services.AddHostedService<PendingChangesWorker>();
        services.AddHostedService<AutoProvisionActivationService>();
        return services;
    }

    public static IEndpointRouteBuilder MapProvisioningEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/organizations/{organizationId:guid}/orders/{orderId:guid}").WithTags("Provisioning");
        // PROV-RETRY-01: platform admins provision (dry run or live); the organization's customer admin may only retry a live
        // provisioning that failed. Authorization is checked in the handler (see ProvisionAsync).
        g.MapPost("/provision", ProvisionAsync).Produces<ProvisioningStartedDto>(StatusCodes.Status202Accepted);
        g.MapGet("/provisioning", ListAsync).Produces<List<ProvisioningOperationDto>>();
        g.MapGet("/provisioning/readiness", ReadinessAsync).Produces<ProvisioningReadinessDto>();
        g.MapPost("/provisioning/{operationId:guid}/reconcile", ReconcileAsync).Produces<ProvisioningOperationDto>().RequireAuthorization(Policies.PlatformAdmin);
        return app;
    }

    /// <summary>Checks the live subscription and settles an operation whose outcome was unknown (Codex review H12).</summary>
    private static async Task<IResult> ReconcileAsync(
        Guid organizationId, Guid orderId, Guid operationId, AppDbContext db, ProvisioningService service, CancellationToken ct)
    {
        if (!await db.ProvisioningOperations.AnyAsync(p => p.Id == operationId && p.OrderId == orderId && p.OrganizationId == organizationId, ct))
        {
            return Results.NotFound();
        }
        try
        {
            return Results.Ok(ToDto(await service.ReconcileAsync(db, operationId, ct)));
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ex.Message);
        }
    }

    private static ProvisioningOperationDto ToDto(ProvisioningOperation p) =>
        new(p.Id, p.OrderLineId, p.Kind, p.Mode, p.Status, p.Attempts, p.PartnerCenterOrderId, p.PartnerCenterSubscriptionId,
            p.RequestPayload, p.Error, p.CreatedAt, p.CompletedAt, p.FailureCode, PartnerCenterErrorDetail.Parse(p.PartnerCenterError));

    private static IResult Conflict(string title, string? code = null) =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, title: title,
            extensions: code is null ? null : new Dictionary<string, object?> { ["code"] = code });

    /// <summary>English title of each blocking code; the portal shows its own Spanish message for the code.</summary>
    internal static string Describe(string code, PartnerCenterWriteMode mode) => code switch
    {
        ProvisioningErrorCodes.WriteDisabled => "Provisioning is disabled (PartnerCenter:Writes:Mode is Disabled).",
        ProvisioningErrorCodes.WriteDryRun => $"Live provisioning is not enabled (writes are {mode}).",
        ProvisioningErrorCodes.PartnerCenterDisabled => "Partner Center is not enabled (PartnerCenter:Enabled is false).",
        ProvisioningErrorCodes.TenantNotLinked => "The organization is not linked to a Partner Center customer.",
        ProvisioningErrorCodes.TenantNotAllowed => "This customer is not on the Partner Center write allowlist (nor authorized by an active self-service portal).",
        ProvisioningErrorCodes.AttestationMissing => "Partner-on-record attestation has not been accepted in configuration.",
        _ => code,
    };

    /// <summary>
    /// Starts provisioning an approved order. Dry run is the default; live requires writes in Live mode, an allowlisted
    /// customer, the partner attestation and the order number typed as confirmation. Every refusal carries a stable
    /// <c>code</c> (PROV-AUTO-01) so the portal can say exactly what is missing.
    /// </summary>
    private static async Task<IResult> ProvisionAsync(
        Guid organizationId, Guid orderId, ProvisionRequest request, AppDbContext db, ICurrentUser user,
        IOptions<PartnerCenterOptions> pcOptions, ProvisioningQueue queue, TimeProvider clock, Operations.AppInstance instance,
        IPartnerCenterClient partnerCenter, IPartnerCenterWriteAllowlist allowlist, HttpContext http, CancellationToken ct)
    {
        // PROV-RETRY-01: platform admins may do everything below. Anyone else must be the customer admin of this very
        // organization (a membership row, so another organization's admin gets 403 like a non-admin), and may only retry a
        // live provisioning that failed: dry runs, the first manual provisioning and reconciliation stay with the partner.
        var platformAdmin = http.User.IsInRole(PartnerRoles.PlatformAdmin);
        var customerRetry = false;
        if (!platformAdmin)
        {
            if (request.DryRun || await Marketplace.OrderEndpoints.MemberRoleAsync(db, organizationId, user, ct) != OrganizationRole.CustomerAdmin)
            {
                return Results.Forbid();
            }
            customerRetry = true;
        }

        var options = pcOptions.Value;
        var writes = options.Writes;
        if (writes.Mode == PartnerCenterWriteMode.Disabled)
        {
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: Describe(ProvisioningErrorCodes.WriteDisabled, writes.Mode),
                extensions: new Dictionary<string, object?> { ["code"] = ProvisioningErrorCodes.WriteDisabled });
        }

        var order = await db.Orders.Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == orderId && o.OrganizationId == organizationId, ct);
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == organizationId, ct);
        if (order is null || org is null)
        {
            return Results.NotFound();
        }
        // The first provisioning of an approved order is the partner's decision; any other status cannot be retried at all.
        if (customerRetry && order.Status != OrderStatus.ProvisioningFailed)
        {
            return order.Status == OrderStatus.Approved
                ? Results.Forbid()
                : Conflict($"Order is {order.Status}; only failed provisioning can be retried.", ProvisioningErrorCodes.InvalidOrderStatus);
        }
        if (!string.Equals(request.ConfirmOrderNumber?.Trim(), order.Number, StringComparison.Ordinal))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["confirmOrderNumber"] = ["Type the order number to confirm."] });
        }
        if (org.PartnerCenterTenantId is null)
        {
            return Conflict(Describe(ProvisioningErrorCodes.TenantNotLinked, writes.Mode), ProvisioningErrorCodes.TenantNotLinked);
        }

        var mode = request.DryRun ? ProvisioningMode.DryRun : ProvisioningMode.Live;
        if (mode == ProvisioningMode.Live)
        {
            if (await ProvisioningGate.CheckLiveAsync(options, org.PartnerCenterTenantId, allowlist, ct) is { } blocked)
            {
                return Conflict(Describe(blocked, writes.Mode), blocked);
            }
            if (order.Status is not (OrderStatus.Approved or OrderStatus.ProvisioningFailed))
            {
                return Conflict($"Order is {order.Status}; only approved orders (or failed provisioning) can be provisioned.", ProvisioningErrorCodes.InvalidOrderStatus);
            }
        }
        else if (order.Status != OrderStatus.Approved)
        {
            return Conflict($"Order is {order.Status}; dry runs are only for approved orders.", ProvisioningErrorCodes.InvalidOrderStatus);
        }

        var existing = await db.ProvisioningOperations.Where(p => p.OrderId == orderId && p.Mode == mode).ToListAsync(ct);
        var now = clock.GetUtcNow();
        // SUBS-NEW-01 / SUBS-QTY-01: a cancellation or reduction whose window closed is refused before anything is staged.
        if (mode == ProvisioningMode.Live &&
            await Marketplace.OrderEndpoints.ChangeWindowClosedAsync(db, partnerCenter, options, order, now, http.TraceIdentifier, ct) is { } closed)
        {
            return closed;
        }
        if (existing.Any(p => p.Status == ProvisioningStatus.InProgress && p.StartedAt > now.AddMinutes(-10)))
        {
            return Conflict("Provisioning is already running for this order.", ProvisioningErrorCodes.AlreadyRunning);
        }

        // The retry keeps the cart (and idempotency key) of the failed attempt, so it cannot buy twice. The customer admin is
        // recorded as the requester (RequestedBy and the audit entries' actor) and the run as their own portal's (SelfService).
        var (added, resumed) = ProvisioningGate.Stage(db, order, existing, mode, user.ObjectId!.Value, instance.Id,
            customerRetry ? ProvisioningTrigger.SelfService : ProvisioningTrigger.Manual);
        // Nothing to send (e.g. every line awaits reconciliation): starting a run would only race with reconciliation.
        if (added == 0 && resumed == 0)
        {
            return Conflict("Nothing to provision: lines already succeeded or need reconciliation first.", ProvisioningErrorCodes.NothingToProvision);
        }

        if (mode == ProvisioningMode.Live)
        {
            order.StartProvisioning();
        }
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // PROV-AUTO-02: a concurrent request (double click, another replica) changed the order or already staged this
            // line's purchase (one active live operation per line, optimistic concurrency on the order). Nothing is queued.
            return Conflict("Provisioning is already running for this order.", ProvisioningErrorCodes.AlreadyRunning);
        }
        await queue.EnqueueAsync(order.Id, mode, ct);
        // PROV-AUTO-01: always answer with a JSON body. An empty 202 made the portal's JSON parsing throw, so a run that
        // had actually started was shown as "Ocurrió un error inesperado".
        return Results.Accepted($"/api/v1/organizations/{organizationId}/orders/{orderId}/provisioning",
            new ProvisioningStartedDto(order.Id, mode, order.Status, added, resumed));
    }

    /// <summary>Whether this order's provisioning is automatic and, if not, which safeguard holds it (PROV-AUTO-01).</summary>
    private static async Task<IResult> ReadinessAsync(
        Guid organizationId, Guid orderId, AppDbContext db, IOptions<PartnerCenterOptions> pcOptions, TimeProvider clock,
        IPartnerCenterWriteAllowlist allowlist, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId && o.OrganizationId == organizationId, ct);
        if (order is null)
        {
            return Results.NotFound();
        }
        var options = pcOptions.Value;
        var tenantId = await db.Organizations.Where(o => o.Id == organizationId).Select(o => o.PartnerCenterTenantId).FirstOrDefaultAsync(ct);
        string? autoBlocked = null;
        if (options.Writes.AutoProvision)
        {
            // PROV-AUTO-02: judged as at the partner's approval (or now, while it is pending). Never seen on means any
            // order placed so far predates the activation that the next approval records.
            var activatedAt = await AutoProvisionActivation.PeekAsync(db, options.Writes, ct);
            autoBlocked = activatedAt is { } at
                ? ProvisioningGate.CheckAutoEligibility(order, options.Writes, at, order.PartnerReviewedAt ?? clock.GetUtcNow())
                : ProvisioningErrorCodes.AutoOrderPredatesActivation;
        }
        return Results.Ok(ProvisioningGate.Readiness(options, await ProvisioningGate.CheckLiveAsync(options, tenantId, allowlist, ct), autoBlocked));
    }

    private static async Task<IResult> ListAsync(Guid organizationId, Guid orderId, AppDbContext db, CancellationToken ct)
    {
        if (!await db.Orders.AnyAsync(o => o.Id == orderId && o.OrganizationId == organizationId, ct))
        {
            return Results.NotFound();
        }
        // Few operations per order: sort in memory (portable across database providers).
        var ops = await db.ProvisioningOperations.AsNoTracking().Where(p => p.OrderId == orderId).ToListAsync(ct);
        return Results.Ok(ops.OrderBy(p => p.CreatedAt).Select(ToDto));
    }
}
