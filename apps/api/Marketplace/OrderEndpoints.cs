using System.Security.Cryptography;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using CspCommerce.Api.PartnerCenter;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Marketplace;

public sealed record OrderLineDto(
    Guid Id, OrderLineKind Kind, Guid CatalogItemId, Guid? TargetSubscriptionId, int Quantity, int? PreviousQuantity,
    decimal UnitPriceUsd, decimal LineTotalUsd, string? ItemName, string? Sku, string? TermDuration, string? BillingCycle);

/// <summary>A page of orders and the cursor of the next page (null on the last page).</summary>
public sealed record OrderPage(IReadOnlyList<OrderDto> Items, string? NextCursor);

/// <summary>Total of the lines charged on one billing cycle (monthly, annual, triennial or one-time).</summary>
public sealed record CycleTotalDto(string BillingCycle, decimal TotalUsd);

public sealed record OrderDto(
    Guid Id, Guid OrganizationId, string Number, OrderStatus Status, IReadOnlyList<OrderLineDto> Lines,
    decimal TotalUsd, string? LocalCurrency, decimal? TotalLocal, decimal? ExchangeRateUsed, DateOnly? ExchangeRateDate,
    DateTimeOffset CreatedAt, Guid? CreatedBy, DateTimeOffset? SubmittedAt, Guid? SubmittedBy, Guid? CustomerApprovedBy, Guid? PartnerReviewedBy,
    string? RejectionReason, Guid ConcurrencyStamp, IReadOnlyList<CycleTotalDto> TotalsByCycle, decimal EstimatedMonthlyUsd,
    DateTimeOffset? CustomerApprovedAt, DateTimeOffset? PartnerReviewedAt);

/// <summary>New item (catalogItemId + quantity), quantity change (subscriptionId + newQuantity) or cancellation (subscriptionId + cancel).</summary>
public sealed record AddOrderLineRequest(Guid? CatalogItemId, int? Quantity, Guid? SubscriptionId, int? NewQuantity, bool Cancel = false);
/// <summary>New quantity for a line still in the cart (new subscriptions only).</summary>
public sealed record UpdateOrderLineRequest(int Quantity);

public sealed record OrderActionRequest(Guid ConcurrencyStamp, string? Reason);

public static class OrderEndpoints
{
    public static IEndpointRouteBuilder MapOrderEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/organizations/{organizationId:guid}/orders").WithTags("Orders");
        g.MapGet("/", ListAsync).Produces<List<OrderDto>>();
        g.MapPost("/", CreateDraftAsync).Produces<OrderDto>();
        g.MapPost("/draft", CreateDraftAsync).Produces<OrderDto>();
        g.MapGet("/{orderId:guid}", GetAsync).Produces<OrderDto>().WithName("GetOrder");
        g.MapPost("/{orderId:guid}/lines", AddLineAsync).Produces<OrderDto>();
        g.MapDelete("/{orderId:guid}/lines/{lineId:guid}", RemoveLineAsync).Produces<OrderDto>();
        g.MapPatch("/{orderId:guid}/lines/{lineId:guid}", UpdateLineAsync).Produces<OrderDto>();
        g.MapPost("/{orderId:guid}/submit", SubmitAsync).Produces<OrderDto>();
        g.MapPost("/{orderId:guid}/customer-approval", CustomerApproveAsync).Produces<OrderDto>();
        g.MapPost("/{orderId:guid}/partner-approval", PartnerApproveAsync).Produces<OrderDto>().RequireAuthorization(Policies.ManageOrganizations);
        g.MapPost("/{orderId:guid}/reject", RejectAsync).Produces<OrderDto>();
        g.MapPost("/{orderId:guid}/cancel", CancelAsync).Produces<OrderDto>();

        // Partner review queue across all organizations.
        app.MapGet("/api/v1/orders", ListAllAsync).Produces<OrderPage>().WithTags("Orders").RequireAuthorization(Policies.PartnerStaff);
        return app;
    }

    public const int MaxPageSize = 200;

    /// <summary>
    /// Partner review queue across organizations, oldest first, paginated by cursor (Diagnóstico BE-05) so no order
    /// drops out of view as volume grows. Order numbers start with the creation date and are unique, which makes them a
    /// stable, provider-independent cursor. Optional filters: organization and creation date range.
    /// </summary>
    private static async Task<IResult> ListAllAsync(
        AppDbContext db, OrderStatus status = OrderStatus.PendingPartnerReview, Guid? organizationId = null, DateOnly? from = null,
        DateOnly? to = null, string? cursor = null, int pageSize = 50, CancellationToken ct = default)
    {
        var query = db.Orders.AsNoTracking().Include(o => o.Lines).Where(o => o.Status == status);
        if (organizationId is { } org)
        {
            query = query.Where(o => o.OrganizationId == org);
        }
        if (from is { } f)
        {
            var key = $"ORD-{f:yyyyMMdd}";
            query = query.Where(o => string.Compare(o.Number, key) >= 0);
        }
        if (to is { } t)
        {
            var key = $"ORD-{t.AddDays(1):yyyyMMdd}";
            query = query.Where(o => string.Compare(o.Number, key) < 0);
        }
        if (!string.IsNullOrEmpty(cursor))
        {
            query = query.Where(o => string.Compare(o.Number, cursor) > 0);
        }
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        var orders = await query.OrderBy(o => o.Number).Take(pageSize + 1).ToListAsync(ct);
        var next = orders.Count > pageSize ? orders[pageSize - 1].Number : null;
        return Results.Ok(new OrderPage(orders.Take(pageSize).Select(ToDto).ToList(), next));
    }

    private static OrderDto ToDto(Order o)
    {
        var lines = o.Lines.Where(l => !l.IsDeleted).ToList();
        var byCycle = lines.GroupBy(l => BillingCycles.Normalize(l.BillingCycle))
            .Select(g => new CycleTotalDto(g.Key, g.Sum(l => l.LineTotalUsd)))
            .OrderBy(t => BillingCycles.Months(t.BillingCycle) ?? int.MaxValue).ToList();
        // A monthly equivalent is labelled as an estimate in the portal; one-time charges are excluded.
        var monthly = decimal.Round(byCycle.Where(t => BillingCycles.Months(t.BillingCycle) is not null)
            .Sum(t => t.TotalUsd / BillingCycles.Months(t.BillingCycle)!.Value), 2, MidpointRounding.AwayFromZero);
        return new(
            o.Id, o.OrganizationId, o.Number, o.Status,
            lines.OrderBy(l => l.CreatedAt).Select(l => new OrderLineDto(
                l.Id, l.Kind, l.CatalogItemId, l.TargetSubscriptionId, l.Quantity, l.PreviousQuantity, l.UnitPriceUsd, l.LineTotalUsd,
                l.ItemName, l.Sku, l.TermDuration, l.BillingCycle)).ToList(),
            o.TotalUsd, o.LocalCurrency, o.TotalLocal, o.ExchangeRateUsed, o.ExchangeRateDate, o.CreatedAt, o.CreatedBy, o.SubmittedAt, o.SubmittedBy,
            o.CustomerApprovedBy, o.PartnerReviewedBy, o.RejectionReason, o.ConcurrencyStamp, byCycle, monthly,
            o.CustomerApprovedAt, o.PartnerReviewedAt);
    }

    private static IResult Conflict(string title) => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: title);

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    /// <summary>The caller's role in the organization, or null for non-members (including partner staff).</summary>
    private static Task<OrganizationRole?> MemberRoleAsync(AppDbContext db, Guid organizationId, ICurrentUser user, CancellationToken ct) =>
        db.OrganizationMemberships.Where(m => m.OrganizationId == organizationId && m.UserObjectId == user.ObjectId)
            .Select(m => (OrganizationRole?)m.Role).FirstOrDefaultAsync(ct);

    private static Task<Order?> LoadAsync(AppDbContext db, Guid organizationId, Guid orderId, CancellationToken ct) =>
        db.Orders.Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == orderId && o.OrganizationId == organizationId, ct);

    private static async Task<IResult> ListAsync(
        Guid organizationId, AppDbContext db, ICurrentUser user, OrderStatus? status = null, string? before = null, int pageSize = 100, CancellationToken ct = default)
    {
        if (!await db.Organizations.AnyAsync(o => o.Id == organizationId, ct))
        {
            return Results.NotFound();
        }
        var query = db.Orders.AsNoTracking().Include(o => o.Lines).Where(o => o.OrganizationId == organizationId);
        // A draft is a personal cart: customers only see their own; submitted orders are visible to the organization.
        if (!user.IsPartnerStaff)
        {
            query = query.Where(o => o.Status != OrderStatus.Draft || o.CreatedBy == user.ObjectId);
        }
        if (status is { } s)
        {
            query = query.Where(o => o.Status == s);
        }
        if (!string.IsNullOrEmpty(before))
        {
            query = query.Where(o => string.Compare(o.Number, before) < 0);
        }
        // Newest first; pass the last number as "before" to read older orders (Diagnóstico BE-05).
        var orders = await query.OrderByDescending(o => o.Number).Take(Math.Clamp(pageSize, 1, MaxPageSize)).ToListAsync(ct);
        return Results.Ok(orders.Select(ToDto));
    }

    private static async Task<IResult> GetAsync(Guid organizationId, Guid orderId, AppDbContext db, CancellationToken ct) =>
        await LoadAsync(db, organizationId, orderId, ct) is { } order ? Results.Ok(ToDto(order)) : Results.NotFound();

    /// <summary>
    /// Returns the caller's cart (their single draft in this organization), creating it if needed. Idempotent: a unique
    /// partial index allows one draft per user and organization, so concurrent calls converge on the same draft.
    /// </summary>
    private static async Task<IResult> CreateDraftAsync(Guid organizationId, AppDbContext db, ICurrentUser user, TimeProvider clock, CancellationToken ct)
    {
        // Only members of the organization can open purchase requests; partner staff review them.
        if (await MemberRoleAsync(db, organizationId, user, ct) is null)
        {
            return await db.Organizations.AnyAsync(o => o.Id == organizationId, ct) ? Results.Forbid() : Results.NotFound();
        }
        if (await FindDraftAsync(db, organizationId, user, ct) is { } existing)
        {
            return Results.Ok(ToDto(existing));
        }
        var order = new Order
        {
            OrganizationId = organizationId,
            Number = $"ORD-{clock.GetUtcNow():yyyyMMdd}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(4))}",
        };
        db.Orders.Add(order);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another request created the draft first: return that one.
            db.ChangeTracker.Clear();
            if (await FindDraftAsync(db, organizationId, user, ct) is { } winner)
            {
                return Results.Ok(ToDto(winner));
            }
            throw;
        }
        return Results.CreatedAtRoute("GetOrder", new { organizationId, orderId = order.Id }, ToDto(order));
    }

    private static Task<Order?> FindDraftAsync(AppDbContext db, Guid organizationId, ICurrentUser user, CancellationToken ct) =>
        db.Orders.Include(o => o.Lines)
            .FirstOrDefaultAsync(o => o.OrganizationId == organizationId && o.Status == OrderStatus.Draft && o.CreatedBy == user.ObjectId, ct);

    /// <summary>Only the user who owns a draft can change or submit it.</summary>
    private static bool IsOtherUsersDraft(Order order, ICurrentUser user) =>
        order.Status == OrderStatus.Draft && order.CreatedBy != user.ObjectId;

    private static async Task<IResult> AddLineAsync(
        Guid organizationId, Guid orderId, AddOrderLineRequest request, AppDbContext db, ICurrentUser user, PricingService pricing,
        TimeProvider clock, IPartnerCenterClient partnerCenter, IOptions<PartnerCenterOptions> pcOptions, HttpContext http, CancellationToken ct)
    {
        if (await MemberRoleAsync(db, organizationId, user, ct) is null)
        {
            return Results.NotFound();
        }
        var order = await LoadAsync(db, organizationId, orderId, ct);
        if (order is null || IsOtherUsersDraft(order, user))
        {
            return Results.NotFound();
        }
        if (order.Status != OrderStatus.Draft)
        {
            return Conflict("Only draft orders can be edited.");
        }

        var prices = await pricing.CustomerPricesAsync(organizationId, ct);
        OrderLine line;
        if (request.CatalogItemId is { } itemId)
        {
            var item = await pricing.VisibleItems(organizationId).FirstOrDefaultAsync(i => i.Id == itemId, ct);
            if (item is null)
            {
                return Invalid("catalogItemId", "Item not found or not available.");
            }
            if (item.IsQuoteOnly)
            {
                return Invalid("catalogItemId", "This plan is priced per engagement; request a quote from your provider.");
            }
            var quantity = request.Quantity ?? 0;
            if (quantity < item.MinQuantity || quantity > item.MaxQuantity)
            {
                return Invalid("quantity", $"Quantity must be between {item.MinQuantity} and {item.MaxQuantity}.");
            }
            var unit = Pricing.UnitPriceUsd(item, prices.GetValueOrDefault(item.Id));
            line = new OrderLine { Kind = OrderLineKind.NewSubscription, CatalogItemId = item.Id, Quantity = quantity, UnitPriceUsd = unit, LineTotalUsd = unit * quantity };
        }
        else if (request.SubscriptionId is { } subscriptionId)
        {
            var sub = await db.CustomerSubscriptions.FirstOrDefaultAsync(s => s.Id == subscriptionId && s.OrganizationId == organizationId, ct);
            if (sub is null || sub.MissingFromSourceSince is not null || !string.Equals(sub.Status, "active", StringComparison.OrdinalIgnoreCase))
            {
                return Invalid("subscriptionId", "Subscription not found or not active.");
            }
            var item = await FindCatalogItemForSubscriptionAsync(db, sub, ct);
            if (item is null)
            {
                return Invalid("subscriptionId", "No catalog item is mapped to this subscription's offer.");
            }
            if (order.Lines.Any(l => !l.IsDeleted && l.TargetSubscriptionId == sub.Id))
            {
                return Conflict("This order already changes that subscription.");
            }
            if (request.Cancel)
            {
                // NCE pre-check; re-validated against the live subscription at provisioning.
                if (!(sub.CancellationAllowedUntilDate > clock.GetUtcNow()))
                {
                    return Invalid("cancel", "The NCE cancellation window has closed for this subscription.");
                }
                var cancelUnit = Pricing.UnitPriceUsd(item, prices.GetValueOrDefault(item.Id));
                line = new OrderLine
                {
                    Kind = OrderLineKind.Cancellation,
                    CatalogItemId = item.Id,
                    TargetSubscriptionId = sub.Id,
                    Quantity = 0,
                    PreviousQuantity = sub.Quantity,
                    UnitPriceUsd = cancelUnit,
                    LineTotalUsd = -cancelUnit * sub.Quantity,
                };
            }
            else
            {
                var newQuantity = request.NewQuantity ?? 0;
                if (newQuantity == sub.Quantity || newQuantity < item.MinQuantity || newQuantity > item.MaxQuantity)
                {
                    return Invalid("newQuantity", $"New quantity must differ from {sub.Quantity} and be between {item.MinQuantity} and {item.MaxQuantity}.");
                }
                // NCE pre-check: inside the general cancellation window any reduction is allowed; after it, only licenses
                // added recently (each with its own refundable window) can be removed, read live. Re-validated at provisioning.
                if (newQuantity < sub.Quantity && !(sub.CancellationAllowedUntilDate > clock.GetUtcNow()))
                {
                    var tenant = await db.Organizations.Where(o => o.Id == organizationId).Select(o => o.PartnerCenterTenantId).SingleAsync(ct);
                    if (!pcOptions.Value.Enabled || tenant is null)
                    {
                        return Invalid("newQuantity", "Quantity reductions are only allowed within the subscription's cancellation window.");
                    }
                    var state = NceSubscriptionState.FromResource(
                        await partnerCenter.GetSubscriptionResourceAsync(tenant.Value, sub.PartnerCenterSubscriptionId, http.TraceIdentifier, ct));
                    var reducible = NceRules.ReducibleQuantity(state, clock.GetUtcNow());
                    if (sub.Quantity - newQuantity > reducible)
                    {
                        return Invalid("newQuantity", reducible == 0
                            ? "The cancellation window has closed and no recently added licenses can be removed."
                            : $"Only {reducible} recently added licenses can still be removed (minimum quantity {sub.Quantity - reducible}).");
                    }
                }
                var unit = Pricing.UnitPriceUsd(item, prices.GetValueOrDefault(item.Id));
                line = new OrderLine
                {
                    Kind = OrderLineKind.QuantityChange,
                    CatalogItemId = item.Id,
                    TargetSubscriptionId = sub.Id,
                    Quantity = newQuantity,
                    PreviousQuantity = sub.Quantity,
                    UnitPriceUsd = unit,
                    LineTotalUsd = unit * (newQuantity - sub.Quantity),
                };
            }
        }
        else
        {
            return Invalid("line", "Provide catalogItemId + quantity, subscriptionId + newQuantity, or subscriptionId + cancel.");
        }

        line.OrderId = order.Id;
        line.SnapshotItem(await db.CatalogItems.AsNoTracking().SingleAsync(i => i.Id == line.CatalogItemId, ct));
        db.OrderLines.Add(line); // explicit Add: a preset Guid key would otherwise be treated as an existing row
        order.TotalUsd = order.Lines.Where(l => !l.IsDeleted).Sum(l => l.LineTotalUsd);
        await db.SaveChangesAsync(ct);
        return Results.Ok(ToDto(order));
    }

    /// <summary>Catalog item of a subscription's exact offer (offer IDs are "{productId}:{skuId}:{availabilityId}"): product, SKU and availability or term/billing cycle.</summary>
    private static async Task<CatalogItem?> FindCatalogItemForSubscriptionAsync(AppDbContext db, CustomerSubscription sub, CancellationToken ct)
    {
        var parts = sub.OfferId?.Split(':') ?? [];
        if (parts.Length < 2)
        {
            return null;
        }
        var sameSku = await db.CatalogItems.Where(i => i.PartnerCenterProductId == parts[0] && i.PartnerCenterSkuId == parts[1]).ToListAsync(ct);
        return Billing.Rebilling.ResolveItem(sameSku, parts.Length > 2 ? parts[2] : null, sub.TermDuration, sub.BillingCycle);
    }

    private static async Task<IResult> RemoveLineAsync(Guid organizationId, Guid orderId, Guid lineId, AppDbContext db, ICurrentUser user, CancellationToken ct)
    {
        if (await MemberRoleAsync(db, organizationId, user, ct) is null)
        {
            return Results.NotFound();
        }
        var order = await LoadAsync(db, organizationId, orderId, ct);
        var line = order?.Lines.FirstOrDefault(l => l.Id == lineId && !l.IsDeleted);
        if (order is null || line is null || IsOtherUsersDraft(order, user))
        {
            return Results.NotFound();
        }
        if (order.Status != OrderStatus.Draft)
        {
            return Conflict("Only draft orders can be edited.");
        }
        db.OrderLines.Remove(line);
        order.TotalUsd = order.Lines.Where(l => l != line && !l.IsDeleted).Sum(l => l.LineTotalUsd);
        await db.SaveChangesAsync(ct);
        return Results.Ok(ToDto(await LoadAsync(db, organizationId, orderId, ct) ?? order));
    }

    /// <summary>Changes the quantity of a new-subscription line in the caller's cart (Diagnóstico UX-04).</summary>
    private static async Task<IResult> UpdateLineAsync(
        Guid organizationId, Guid orderId, Guid lineId, UpdateOrderLineRequest request, AppDbContext db, ICurrentUser user, CancellationToken ct)
    {
        if (await MemberRoleAsync(db, organizationId, user, ct) is null)
        {
            return Results.NotFound();
        }
        var order = await LoadAsync(db, organizationId, orderId, ct);
        var line = order?.Lines.FirstOrDefault(l => l.Id == lineId && !l.IsDeleted);
        if (order is null || line is null || IsOtherUsersDraft(order, user))
        {
            return Results.NotFound();
        }
        if (order.Status != OrderStatus.Draft)
        {
            return Conflict("Only draft orders can be edited.");
        }
        if (line.Kind != OrderLineKind.NewSubscription)
        {
            return Invalid("quantity", "Only new purchases can change quantity in the cart; remove the line and request the change again.");
        }
        var item = await db.CatalogItems.AsNoTracking().SingleAsync(i => i.Id == line.CatalogItemId, ct);
        if (request.Quantity < item.MinQuantity || request.Quantity > item.MaxQuantity)
        {
            return Invalid("quantity", $"Quantity must be between {item.MinQuantity} and {item.MaxQuantity}.");
        }
        line.Quantity = request.Quantity;
        line.LineTotalUsd = line.UnitPriceUsd * request.Quantity;
        order.TotalUsd = order.Lines.Where(l => !l.IsDeleted).Sum(l => l.LineTotalUsd);
        await db.SaveChangesAsync(ct);
        return Results.Ok(ToDto(order));
    }

    /// <summary>Runs a workflow transition with optimistic concurrency, mapping rule violations to 409.</summary>
    private static async Task<IResult> TransitionAsync(
        AppDbContext db, Order order, Guid concurrencyStamp, Action transition, CancellationToken ct)
    {
        db.Entry(order).Property(o => o.ConcurrencyStamp).OriginalValue = concurrencyStamp;
        try
        {
            transition();
            await db.SaveChangesAsync(ct);
        }
        catch (OrderWorkflowException ex)
        {
            return Conflict(ex.Message);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The order was modified by someone else. Reload and retry.");
        }
        return Results.Ok(ToDto(order));
    }

    private static async Task<IResult> SubmitAsync(
        Guid organizationId, Guid orderId, OrderActionRequest request, AppDbContext db, ICurrentUser user, PricingService pricing,
        TimeProvider clock, CancellationToken ct)
    {
        var role = await MemberRoleAsync(db, organizationId, user, ct);
        var order = role is null ? null : await LoadAsync(db, organizationId, orderId, ct);
        if (order is null || IsOtherUsersDraft(order, user))
        {
            return Results.NotFound();
        }

        // Freeze prices at submission: recompute every line with current customer pricing and snapshot the FX rate.
        var lines = order.Lines.Where(l => !l.IsDeleted).ToList();
        if (order.Status == OrderStatus.Draft && lines.Count > 0)
        {
            var prices = await pricing.CustomerPricesAsync(organizationId, ct);
            var itemIds = lines.Select(l => l.CatalogItemId).ToList();
            var items = await db.CatalogItems.Where(i => itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
            var visible = await pricing.VisibleItems(organizationId).Where(i => itemIds.Contains(i.Id)).Select(i => i.Id).ToListAsync(ct);
            foreach (var line in lines)
            {
                if (!items.TryGetValue(line.CatalogItemId, out var item) || (line.Kind == OrderLineKind.NewSubscription && !visible.Contains(item.Id)))
                {
                    return Conflict("An item in this order is no longer available.");
                }
                line.UnitPriceUsd = Pricing.UnitPriceUsd(item, prices.GetValueOrDefault(item.Id));
                line.SnapshotItem(item);
                line.LineTotalUsd = line.UnitPriceUsd * (line.Quantity - (line.PreviousQuantity ?? 0));
            }
            order.TotalUsd = lines.Sum(l => l.LineTotalUsd);
            var rate = await pricing.CurrentLocalRateAsync(ct);
            order.ExchangeRateUsed = rate?.Rate;
            order.ExchangeRateDate = rate?.EffectiveDate;
            order.LocalCurrency = rate?.ToCurrency;
            order.TotalLocal = rate is null ? null : Pricing.ToLocal(order.TotalUsd, rate);
        }

        return await TransitionAsync(db, order, request.ConcurrencyStamp,
            () => order.Submit(user.ObjectId!.Value, role == OrganizationRole.CustomerAdmin, clock.GetUtcNow()), ct);
    }

    private static async Task<IResult> CustomerApproveAsync(
        Guid organizationId, Guid orderId, OrderActionRequest request, AppDbContext db, ICurrentUser user, TimeProvider clock, CancellationToken ct)
    {
        var role = await MemberRoleAsync(db, organizationId, user, ct);
        var order = role is null ? null : await LoadAsync(db, organizationId, orderId, ct);
        if (order is null)
        {
            return Results.NotFound();
        }
        if (role != OrganizationRole.CustomerAdmin)
        {
            return Results.Forbid();
        }
        return await TransitionAsync(db, order, request.ConcurrencyStamp, () => order.ApproveAsCustomer(user.ObjectId!.Value, clock.GetUtcNow()), ct);
    }

    private static async Task<IResult> PartnerApproveAsync(
        Guid organizationId, Guid orderId, OrderActionRequest request, AppDbContext db, ICurrentUser user, TimeProvider clock, CancellationToken ct)
    {
        var order = await LoadAsync(db, organizationId, orderId, ct);
        if (order is null)
        {
            return Results.NotFound();
        }
        return await TransitionAsync(db, order, request.ConcurrencyStamp, () => order.ApproveAsPartner(user.ObjectId!.Value, clock.GetUtcNow()), ct);
    }

    private static async Task<IResult> RejectAsync(
        Guid organizationId, Guid orderId, OrderActionRequest request, AppDbContext db, ICurrentUser user, TimeProvider clock,
        HttpContext http, CancellationToken ct)
    {
        var order = await LoadAsync(db, organizationId, orderId, ct);
        if (order is null)
        {
            return Results.NotFound();
        }
        var isManager = http.User.IsInRole(PartnerRoles.PlatformAdmin) || http.User.IsInRole(PartnerRoles.PartnerOperator);
        var role = await MemberRoleAsync(db, organizationId, user, ct);
        // Partner managers reject at partner review; customer admins reject at customer approval.
        var byPartner = order.Status == OrderStatus.PendingPartnerReview;
        if (byPartner ? !isManager : role != OrganizationRole.CustomerAdmin)
        {
            return Results.Forbid();
        }
        return await TransitionAsync(db, order, request.ConcurrencyStamp,
            () => order.Reject(user.ObjectId!.Value, byPartner, request.Reason ?? "", clock.GetUtcNow()), ct);
    }

    private static async Task<IResult> CancelAsync(
        Guid organizationId, Guid orderId, OrderActionRequest request, AppDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var role = await MemberRoleAsync(db, organizationId, user, ct);
        var order = role is null ? null : await LoadAsync(db, organizationId, orderId, ct);
        if (order is null)
        {
            return Results.NotFound();
        }
        // Only the creator or a customer admin may withdraw a request.
        if (role != OrganizationRole.CustomerAdmin && order.CreatedBy != user.ObjectId)
        {
            return Results.Forbid();
        }
        return await TransitionAsync(db, order, request.ConcurrencyStamp, order.Cancel, ct);
    }
}
