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
    DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt);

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
        return services;
    }

    public static IEndpointRouteBuilder MapProvisioningEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/organizations/{organizationId:guid}/orders/{orderId:guid}").WithTags("Provisioning");
        g.MapPost("/provision", ProvisionAsync).RequireAuthorization(Policies.PlatformAdmin);
        g.MapGet("/provisioning", ListAsync).Produces<List<ProvisioningOperationDto>>();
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
            p.RequestPayload, p.Error, p.CreatedAt, p.CompletedAt);

    private static IResult Conflict(string title) => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: title);

    /// <summary>
    /// Starts provisioning an approved order. Dry run is the default; live requires writes in Live mode, an allowlisted
    /// customer, the partner attestation and the order number typed as confirmation.
    /// </summary>
    private static async Task<IResult> ProvisionAsync(
        Guid organizationId, Guid orderId, ProvisionRequest request, AppDbContext db, ICurrentUser user,
        IOptions<PartnerCenterOptions> pcOptions, ProvisioningQueue queue, TimeProvider clock, Operations.AppInstance instance, CancellationToken ct)
    {
        var writes = pcOptions.Value.Writes;
        if (writes.Mode == PartnerCenterWriteMode.Disabled)
        {
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Provisioning is disabled.");
        }

        var order = await db.Orders.Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == orderId && o.OrganizationId == organizationId, ct);
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == organizationId, ct);
        if (order is null || org is null)
        {
            return Results.NotFound();
        }
        if (!string.Equals(request.ConfirmOrderNumber?.Trim(), order.Number, StringComparison.Ordinal))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["confirmOrderNumber"] = ["Type the order number to confirm."] });
        }
        if (org.PartnerCenterTenantId is not { } tenantId)
        {
            return Conflict("The organization is not linked to a Partner Center customer.");
        }

        var mode = request.DryRun ? ProvisioningMode.DryRun : ProvisioningMode.Live;
        if (mode == ProvisioningMode.Live)
        {
            if (writes.Mode != PartnerCenterWriteMode.Live)
            {
                return Conflict($"Live provisioning is not enabled (writes are {writes.Mode}).");
            }
            if (!writes.IsTenantAllowed(tenantId))
            {
                return Conflict("This customer is not on the Partner Center write allowlist.");
            }
            if (!writes.PartnerOnRecordAttestationAccepted)
            {
                return Conflict("Partner-on-record attestation has not been accepted in configuration.");
            }
            if (order.Status is not (OrderStatus.Approved or OrderStatus.ProvisioningFailed))
            {
                return Conflict($"Order is {order.Status}; only approved orders (or failed provisioning) can be provisioned.");
            }
        }
        else if (order.Status != OrderStatus.Approved)
        {
            return Conflict($"Order is {order.Status}; dry runs are only for approved orders.");
        }

        var existing = await db.ProvisioningOperations.Where(p => p.OrderId == orderId && p.Mode == mode).ToListAsync(ct);
        var now = clock.GetUtcNow();
        if (existing.Any(p => p.Status == ProvisioningStatus.InProgress && p.StartedAt > now.AddMinutes(-10)))
        {
            return Conflict("Provisioning is already running for this order.");
        }

        var added = 0;
        var resumed = 0;
        foreach (var line in order.Lines.Where(l => !l.IsDeleted))
        {
            var latest = existing.Where(p => p.OrderLineId == line.Id).OrderByDescending(p => p.CreatedAt).FirstOrDefault();
            // Interrupted operations (pending, or stuck in progress after a restart) are resumed, not duplicated.
            if (latest?.Status is ProvisioningStatus.Pending or ProvisioningStatus.InProgress)
            {
                // This instance's queue takes the work over.
                latest.OwnerInstanceId = instance.Id;
                resumed++;
                continue;
            }
            // Never repeat a live change that succeeded or whose outcome must be reconciled first.
            if (mode == ProvisioningMode.Live && latest?.Status is ProvisioningStatus.Succeeded or ProvisioningStatus.Accepted or ProvisioningStatus.NeedsReconciliation)
            {
                continue;
            }
            db.ProvisioningOperations.Add(new ProvisioningOperation
            {
                OrderId = order.Id,
                OrderLineId = line.Id,
                OrganizationId = organizationId,
                Kind = line.Kind,
                Mode = mode,
                RequestedBy = user.ObjectId!.Value,
                // A retried purchase checks out the cart it already created (idempotent) instead of buying again.
                CartId = mode == ProvisioningMode.Live ? latest?.CartId : null,
                OwnerInstanceId = instance.Id,
            });
            added++;
        }
        // Nothing to send (e.g. every line awaits reconciliation): starting a run would only race with reconciliation.
        if (added == 0 && resumed == 0)
        {
            return Conflict("Nothing to provision: lines already succeeded or need reconciliation first.");
        }

        if (mode == ProvisioningMode.Live)
        {
            order.StartProvisioning();
        }
        await db.SaveChangesAsync(ct);
        await queue.EnqueueAsync(order.Id, mode, ct);
        return Results.Accepted($"/api/v1/organizations/{organizationId}/orders/{orderId}/provisioning");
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
