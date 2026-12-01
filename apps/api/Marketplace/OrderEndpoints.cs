using System.Security.Cryptography;
using CspCommerce.Api.Domain;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Provisioning;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Marketplace;

public sealed record OrderLineDto(
    Guid Id, OrderLineKind Kind, Guid CatalogItemId, Guid? TargetSubscriptionId, int Quantity, int? PreviousQuantity,
    decimal UnitPriceUsd, decimal LineTotalUsd, string? ItemName, string? Sku, string? TermDuration, string? BillingCycle,
    // MANAGED-01: a percentage plan's rate and base; its amount is calculated in the monthly statement of account.
    decimal? PercentOfStatement = null, ManagedServiceLine? PercentBase = null, ManagedServiceLine? ServiceLine = null);

/// <summary>A page of orders and the cursor of the next page (null on the last page).</summary>
public sealed record OrderPage(IReadOnlyList<OrderDto> Items, string? NextCursor);

/// <summary>Total of the lines charged on one billing cycle (monthly, annual, triennial or one-time).</summary>
public sealed record CycleTotalDto(string BillingCycle, decimal TotalUsd);

public sealed record OrderDto(
    Guid Id, Guid OrganizationId, string Number, OrderStatus Status, IReadOnlyList<OrderLineDto> Lines,
    decimal TotalUsd, string? LocalCurrency, decimal? TotalLocal, decimal? ExchangeRateUsed, DateOnly? ExchangeRateDate,
    DateTimeOffset CreatedAt, Guid? CreatedBy, DateTimeOffset? SubmittedAt, Guid? SubmittedBy, Guid? CustomerApprovedBy, Guid? PartnerReviewedBy,
    string? RejectionReason, Guid ConcurrencyStamp, IReadOnlyList<CycleTotalDto> TotalsByCycle, decimal EstimatedMonthlyUsd,
    DateTimeOffset? CustomerApprovedAt, DateTimeOffset? PartnerReviewedAt,
    DateTimeOffset? PurchaseTermsAcceptedAt = null, Guid? PurchaseTermsAcceptedBy = null, string? PurchaseTermsVersion = null,
    // SYNC-ONLINE-01: approved by the customer's own confirmation (self-service direct execution), or why it could not be.
    bool SelfServiceApproved = false, string? SelfServiceHoldCode = null);

/// <summary>New item (catalogItemId + quantity), quantity change (subscriptionId + newQuantity) or cancellation (subscriptionId + cancel).</summary>
public sealed record AddOrderLineRequest(Guid? CatalogItemId, int? Quantity, Guid? SubscriptionId, int? NewQuantity, bool Cancel = false);
/// <summary>New quantity for a line still in the cart (new subscriptions only).</summary>
public sealed record UpdateOrderLineRequest(int Quantity);

/// <summary>
/// Workflow action on an order. <paramref name="AcceptPurchaseTerms"/> is required to submit an order with term
/// licenses (CART-TERMS-01): billing frequency, term and licenses of each line, and the portal's 6-day cancellation window.
/// </summary>
public sealed record OrderActionRequest(Guid ConcurrencyStamp, string? Reason, bool AcceptPurchaseTerms = false);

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

    internal static OrderDto ToDto(Order o)
    {
        var lines = o.Lines.Where(l => !l.IsDeleted).ToList();
        // MANAGED-01: percentage plans have no amount until the statement is generated, so they are not in the cycle totals.
        var byCycle = lines.Where(l => l.PercentOfStatement is null).GroupBy(l => BillingCycles.Normalize(l.BillingCycle))
            .Select(g => new CycleTotalDto(g.Key, g.Sum(l => l.LineTotalUsd)))
            .OrderBy(t => BillingCycles.Months(t.BillingCycle) ?? int.MaxValue).ToList();
        // A monthly equivalent is labelled as an estimate in the portal; one-time charges are excluded.
        var monthly = decimal.Round(byCycle.Where(t => BillingCycles.Months(t.BillingCycle) is not null)
            .Sum(t => t.TotalUsd / BillingCycles.Months(t.BillingCycle)!.Value), 2, MidpointRounding.AwayFromZero);
        return new(
            o.Id, o.OrganizationId, o.Number, o.Status,
            lines.OrderBy(l => l.CreatedAt).Select(l => new OrderLineDto(
                l.Id, l.Kind, l.CatalogItemId, l.TargetSubscriptionId, l.Quantity, l.PreviousQuantity, l.UnitPriceUsd, l.LineTotalUsd,
                l.ItemName, l.Sku, l.TermDuration, l.BillingCycle, l.PercentOfStatement, l.PercentBase, l.ServiceLine)).ToList(),
            o.TotalUsd, o.LocalCurrency, o.TotalLocal, o.ExchangeRateUsed, o.ExchangeRateDate, o.CreatedAt, o.CreatedBy, o.SubmittedAt, o.SubmittedBy,
            o.CustomerApprovedBy, o.PartnerReviewedBy, o.RejectionReason, o.ConcurrencyStamp, byCycle, monthly,
            o.CustomerApprovedAt, o.PartnerReviewedAt, o.PurchaseTermsAcceptedAt, o.PurchaseTermsAcceptedBy, o.PurchaseTermsVersion,
            o.SelfServiceApproved, o.SelfServiceHoldCode);
    }

    private static IResult Conflict(string title, string? code = null) => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: title,
        extensions: code is null ? null : new Dictionary<string, object?> { ["code"] = code });

    private static IResult Invalid(string field, string message, string? code = null) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] },
            extensions: code is null ? null : new Dictionary<string, object?> { ["code"] = code });

    /// <summary>
    /// SUBS-NEW-01 / SUBS-QTY-01: cancellations and license reductions only move forward while the portal's window is open
    /// (see <see cref="SubscriptionChangeRules.WindowClosedAsync"/>).
    /// </summary>
    internal static Task<IResult?> ChangeWindowClosedAsync(
        AppDbContext db, IPartnerCenterClient partnerCenter, PartnerCenterOptions options, Order order, DateTimeOffset now, string traceId,
        CancellationToken ct) =>
        SubscriptionChangeRules.WindowClosedAsync(db, partnerCenter, options, order, now, traceId, ct);

    /// <summary>A new, unique order number: creation date (sortable, the paging cursor) plus random hex.</summary>
    internal static string NewOrderNumber(TimeProvider clock) =>
        $"ORD-{clock.GetUtcNow():yyyyMMdd}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(4))}";

    /// <summary>The caller's role in the organization, or null for non-members (including partner staff).</summary>
    internal static Task<OrganizationRole?> MemberRoleAsync(AppDbContext db, Guid organizationId, ICurrentUser user, CancellationToken ct) =>
        db.OrganizationMemberships.Where(m => m.OrganizationId == organizationId && m.UserObjectId == user.ObjectId)
            .Select(m => (OrganizationRole?)m.Role).FirstOrDefaultAsync(ct);

    internal static Task<Order?> LoadAsync(AppDbContext db, Guid organizationId, Guid orderId, CancellationToken ct) =>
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
            Number = NewOrderNumber(clock),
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
    internal static bool IsOtherUsersDraft(Order order, ICurrentUser user) =>
        order.Status == OrderStatus.Draft && order.CreatedBy != user.ObjectId;

    /// <summary>Adds a purchase, quantity change or cancellation to the caller's cart (logic in <see cref="AddOrderLineHandler"/>).</summary>
    private static async Task<IResult> AddLineAsync(
        Guid organizationId, Guid orderId, AddOrderLineRequest request, AddOrderLineHandler handler, HttpContext http, CancellationToken ct) =>
        ToResult(await handler.HandleAsync(organizationId, orderId, request, http.TraceIdentifier, ct));

    private static async Task<IResult> RemoveLineAsync(Guid organizationId, Guid orderId, Guid lineId, RemoveOrderLineHandler handler, CancellationToken ct) =>
        ToResult(await handler.HandleAsync(organizationId, orderId, lineId, ct));

    /// <summary>Changes the quantity of a new-subscription line in the caller's cart (Diagnóstico UX-04).</summary>
    private static async Task<IResult> UpdateLineAsync(
        Guid organizationId, Guid orderId, Guid lineId, UpdateOrderLineRequest request, UpdateOrderLineHandler handler, CancellationToken ct) =>
        ToResult(await handler.HandleAsync(organizationId, orderId, lineId, request, ct));

    /// <summary>Maps a use-case outcome to the HTTP responses the endpoints always returned.</summary>
    internal static IResult ToResult(OrderUseCaseResult result) => result.Outcome switch
    {
        OrderUseCaseOutcome.Ok => Results.Ok(ToDto(result.Order!)),
        OrderUseCaseOutcome.NotFound => Results.NotFound(),
        OrderUseCaseOutcome.Conflict => Conflict(result.Message!, result.Code),
        _ => Invalid(result.Field!, result.Message!, result.Code),
    };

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
        catch (DbUpdateException ex) when (ManagedPlanEnrollments.IsLineTakenViolation(ex))
        {
            // MANAGED-02: another submission reserved the same managed-services line at the same time; the unique index decided.
            return await LineTakenConflictAsync(db, order, ct);
        }
        catch (DbUpdateException)
        {
            // PROV-AUTO-02: e.g. a concurrent approval already staged this line's purchase (one active live operation per line).
            return Conflict("The order was modified by someone else. Reload and retry.");
        }
        return Results.Ok(ToDto(order));
    }

    /// <summary>The 409 of a managed-services line taken by another order, naming the line that lost the race.</summary>
    private static async Task<IResult> LineTakenConflictAsync(AppDbContext db, Order order, CancellationToken ct)
    {
        var managed = order.Lines.Where(l => !l.IsDeleted && ManagedPlanEnrollments.IsPercentPlan(l)).Select(l => (l.Id, Line: l.ServiceLine!.Value)).ToList();
        db.ChangeTracker.Clear();
        foreach (var (id, line) in managed)
        {
            if (await ManagedServicePlans.LineConflictAsync(db, order.OrganizationId, order.Id, id, line, ct) is { } taken)
            {
                return Conflict(taken, ManagedServicePlans.LineTakenCode(line));
            }
        }
        var first = managed.Count > 0 ? managed[0].Line : ManagedServiceLine.Microsoft365;
        return Conflict($"Another order took the {ManagedServicePlans.LineName(first)} managed-services line at the same time. " +
                        "Only one plan per service line is allowed.", ManagedServicePlans.LineTakenCode(first));
    }

    private static async Task<IResult> SubmitAsync(
        Guid organizationId, Guid orderId, OrderActionRequest request, AppDbContext db, ICurrentUser user, PricingService pricing,
        TimeProvider clock, IPartnerCenterClient partnerCenter, IOptions<PartnerCenterOptions> pcOptions, HttpContext http,
        ProvisioningQueue queue, Operations.AppInstance instance, IPartnerCenterWriteAllowlist allowlist, CancellationToken ct)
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
            var priceChanged = new List<string>();
            foreach (var line in lines)
            {
                if (!items.TryGetValue(line.CatalogItemId, out var item) || (line.Kind == OrderLineKind.NewSubscription && !visible.Contains(item.Id)))
                {
                    return Conflict("An item in this order is no longer available.");
                }
                // MANAGED-02: a percentage plan keeps the rate and base the customer saw when adding it; if the catalog changed
                // them since, the cart takes the new ones and the customer must confirm again (never charged in silence).
                if (line.Kind == OrderLineKind.NewSubscription && (line.PercentOfStatement is not null || item.IsPercentPriced) &&
                    (line.PercentOfStatement != (item.IsPercentPriced ? item.PercentOfStatement : null) ||
                     line.PercentBase != (item.IsPercentPriced ? item.EffectivePercentBase : null)))
                {
                    priceChanged.Add($"{item.Name}: {ManagedServicePlans.PercentText(line.PercentOfStatement ?? 0)}% → " +
                                     $"{ManagedServicePlans.PercentText(item.PercentOfStatement ?? 0)}%");
                }
                line.UnitPriceUsd = Pricing.UnitPriceUsd(item, prices.GetValueOrDefault(item.Id));
                line.SnapshotItem(item);
                line.LineTotalUsd = line.UnitPriceUsd * (line.Quantity - (line.PreviousQuantity ?? 0));
            }
            order.TotalUsd = lines.Sum(l => l.LineTotalUsd);
            if (priceChanged.Count > 0)
            {
                // The draft is saved with the new rate (nothing is submitted), so the cart shows it before the customer confirms.
                await db.SaveChangesAsync(ct);
                return Conflict($"The managed-services plan rate changed since it was added to the cart ({string.Join("; ", priceChanged)}). " +
                                "Review the cart and submit again to accept it.", ManagedPlanEnrollments.PriceChangedCode);
            }
            // MANAGED-01: re-check one plan per service line at submission (another order may have taken it meanwhile).
            foreach (var managed in lines.Where(l => l.Kind == OrderLineKind.NewSubscription && l.ServiceLine is not null))
            {
                if (await ManagedServicePlans.LineConflictAsync(db, organizationId, order.Id, managed.Id, managed.ServiceLine!.Value, ct) is { } taken)
                {
                    db.ChangeTracker.Clear();
                    return Conflict(taken, ManagedServicePlans.LineTakenCode(managed.ServiceLine.Value));
                }
            }
            var rate = await pricing.CurrentLocalRateAsync(ct);
            order.ExchangeRateUsed = rate?.Rate;
            order.ExchangeRateDate = rate?.EffectiveDate;
            order.LocalCurrency = rate?.ToCurrency;
            order.TotalLocal = rate is null ? null : Pricing.ToLocal(order.TotalUsd, rate);
        }

        var now = clock.GetUtcNow();
        if (order.Status == OrderStatus.Draft)
        {
            // CART-TERMS-01: term licenses are only sent once the customer explicitly accepts their conditions; the
            // acceptance (who, when, which text) is kept on the order for audit.
            if (PurchaseTerms.AreRequired(order))
            {
                if (!request.AcceptPurchaseTerms)
                {
                    db.ChangeTracker.Clear();
                    return Invalid("acceptPurchaseTerms",
                        "Accept the purchase conditions (billing, term, licenses and the 6-day cancellation window) to submit this order.",
                        NceRules.PurchaseTermsRequiredCode);
                }
                order.PurchaseTermsAcceptedAt = now;
                order.PurchaseTermsAcceptedBy = user.ObjectId;
                order.PurchaseTermsVersion = PurchaseTerms.Version;
            }
            if (await ChangeWindowClosedAsync(db, partnerCenter, pcOptions.Value, order, now, http.TraceIdentifier, ct) is { } closed)
            {
                db.ChangeTracker.Clear();
                return closed;
            }
            // MANAGED-02: the submission reserves each managed-services line in the same save; the unique index refuses a
            // second open plan of the line, so two submissions at once cannot both succeed.
            await ManagedPlanEnrollments.ReserveAsync(db, order, lines, now, ct);
        }

        if (order.Status != OrderStatus.Draft)
        {
            return await TransitionAsync(db, order, request.ConcurrencyStamp,
                () => order.Submit(user.ObjectId!.Value, role == OrganizationRole.CustomerAdmin, now), ct);
        }
        // SYNC-ONLINE-01: the request goes to the change log with the order, and a customer admin's confirmation executes it
        // directly when self-service direct execution is on and every safeguard allows it.
        await ChangeLog.AddRequestedAsync(db, ChangeLogActor.FromHttp(http, user, ChangeSource.SelfServicePortal), order, now, ct);
        var decision = role == OrganizationRole.CustomerAdmin
            ? await SelfServiceExecution.DecideAsync(db, pcOptions.Value, allowlist, order, now, ct)
            : SelfServiceDecision.NotApplicable;
        return await SubmitAndMaybeExecuteAsync(db, order, request.ConcurrencyStamp, decision, user, queue, instance, now,
            () => order.Submit(user.ObjectId!.Value, role == OrganizationRole.CustomerAdmin, now), ct);
    }

    /// <summary>
    /// Runs a customer's transition (submission or customer approval) and, with SYNC-ONLINE-01's self-service direct
    /// execution, approves and stages it in the same save, then queues it only once that save succeeded.
    /// </summary>
    internal static async Task<IResult> SubmitAndMaybeExecuteAsync(
        AppDbContext db, Order order, Guid concurrencyStamp, SelfServiceDecision decision, ICurrentUser user, ProvisioningQueue queue,
        Operations.AppInstance instance, DateTimeOffset now, Action transition, CancellationToken ct)
    {
        List<ProvisioningOperation> existing = decision.Execute
            ? await db.ProvisioningOperations.Where(p => p.OrderId == order.Id && p.Mode == ProvisioningMode.Live).ToListAsync(ct)
            : [];
        var staged = false;
        var result = await TransitionAsync(db, order, concurrencyStamp, () =>
        {
            transition();
            staged = SelfServiceExecution.Apply(db, order, decision, existing, user.ObjectId!.Value, instance.Id, now);
        }, ct);
        if (staged && result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status200OK })
        {
            await queue.EnqueueAsync(order.Id, ProvisioningMode.Live, ct);
        }
        return result;
    }

    private static async Task<IResult> CustomerApproveAsync(
        Guid organizationId, Guid orderId, OrderActionRequest request, AppDbContext db, ICurrentUser user, TimeProvider clock,
        IPartnerCenterClient partnerCenter, IOptions<PartnerCenterOptions> pcOptions, HttpContext http,
        ProvisioningQueue queue, Operations.AppInstance instance, IPartnerCenterWriteAllowlist allowlist, CancellationToken ct)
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
        if (order.Status == OrderStatus.PendingCustomerApproval &&
            await ChangeWindowClosedAsync(db, partnerCenter, pcOptions.Value, order, clock.GetUtcNow(), http.TraceIdentifier, ct) is { } closed)
        {
            return closed;
        }
        var now = clock.GetUtcNow();
        var decision = order.Status == OrderStatus.PendingCustomerApproval
            ? await SelfServiceExecution.DecideAsync(db, pcOptions.Value, allowlist, order, now, ct)
            : SelfServiceDecision.NotApplicable;
        return await SubmitAndMaybeExecuteAsync(db, order, request.ConcurrencyStamp, decision, user, queue, instance, now,
            () => order.ApproveAsCustomer(user.ObjectId!.Value, now), ct);
    }

    /// <summary>
    /// The partner's review. With PartnerCenter:Writes:AutoProvision (PROV-AUTO-01) and every live-write safeguard met for
    /// this customer, the approval and the provisioning operations are saved together (the persisted operations are the
    /// outbox) and the order is queued for Partner Center; otherwise it stays Approved for manual provisioning.
    /// PROV-AUTO-02: only this transition queues anything, and only for an order placed after AutoProvision was turned on
    /// and within PartnerCenter:Writes:AutoProvisionMaxOrderAgeHours; the order is queued only once the approval is saved.
    /// </summary>
    private static async Task<IResult> PartnerApproveAsync(
        Guid organizationId, Guid orderId, OrderActionRequest request, AppDbContext db, ICurrentUser user, TimeProvider clock,
        IOptions<PartnerCenterOptions> pcOptions, ProvisioningQueue queue, Operations.AppInstance instance, ILoggerFactory loggers,
        IPartnerCenterClient partnerCenter, IPartnerCenterWriteAllowlist allowlist, HttpContext http, CancellationToken ct)
    {
        var order = await LoadAsync(db, organizationId, orderId, ct);
        if (order is null)
        {
            return Results.NotFound();
        }
        // SUBS-QTY-01: the approval itself must happen before the portal's window closes for cancellations and reductions.
        if (order.Status == OrderStatus.PendingPartnerReview &&
            await ChangeWindowClosedAsync(db, partnerCenter, pcOptions.Value, order, clock.GetUtcNow(), http.TraceIdentifier, ct) is { } closed)
        {
            return closed;
        }
        var logger = loggers.CreateLogger("CspCommerce.Api.Provisioning.AutoProvision");
        var options = pcOptions.Value;
        var now = clock.GetUtcNow();
        var tenantId = await db.Organizations.Where(o => o.Id == organizationId).Select(o => o.PartnerCenterTenantId).FirstOrDefaultAsync(ct);
        // PROV-AUTO-03: the effective allowlist (the variable, plus customers with an active self-service portal when enabled).
        var auto = options.Writes.AutoProvision && order.Status == OrderStatus.PendingPartnerReview &&
                   await ProvisioningGate.CheckLiveAsync(options, tenantId, allowlist, ct) is null;
        if (auto)
        {
            var activatedAt = await AutoProvisionActivation.CutoffAsync(db, options.Writes, now, ct);
            if (ProvisioningGate.CheckAutoEligibility(order, options.Writes, activatedAt, now) is { } refused)
            {
                auto = false;
                logger.LogWarning("Order {OrderId} approved without automatic provisioning: {Code}", order.Id, refused);
            }
        }
        List<ProvisioningOperation> existing = auto
            ? await db.ProvisioningOperations.Where(p => p.OrderId == orderId && p.Mode == ProvisioningMode.Live).ToListAsync(ct)
            : [];
        var staged = false;
        var result = await TransitionAsync(db, order, request.ConcurrencyStamp, () =>
        {
            order.ApproveAsPartner(user.ObjectId!.Value, now);
            if (auto && ProvisioningGate.Stage(db, order, existing, ProvisioningMode.Live, user.ObjectId!.Value, instance.Id,
                    ProvisioningTrigger.AutoOnApproval).Added > 0)
            {
                order.StartProvisioning();
                staged = true;
            }
        }, ct);
        // Queue only what was actually saved: a refused or conflicting approval (409) must not enqueue anything.
        if (staged && result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status200OK })
        {
            await queue.EnqueueAsync(order.Id, ProvisioningMode.Live, ct);
            logger.LogInformation("Order {OrderId} approved by the partner and queued for automatic provisioning", order.Id);
        }
        return result;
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
        // QTY-REJECT-01: a rejection only closes the request. It never touches the subscription it targets (quantity and
        // status stay as they are) and sends nothing to Partner Center; the change log records exactly that.
        var now = clock.GetUtcNow();
        var source = byPartner ? ChangeSource.AdminConsole : ChangeSource.SelfServicePortal;
        var entries = await ChangeLog.ClosedWithoutChangeAsync(db, ChangeLogActor.FromHttp(http, user, source), order, ChangeResult.Rejected, now, ct);
        return await TransitionAsync(db, order, request.ConcurrencyStamp, () =>
        {
            order.Reject(user.ObjectId!.Value, byPartner, request.Reason ?? "", now);
            db.SubscriptionChangeLog.AddRange(entries);
        }, ct);
    }

    private static async Task<IResult> CancelAsync(
        Guid organizationId, Guid orderId, OrderActionRequest request, AppDbContext db, ICurrentUser user, TimeProvider clock,
        HttpContext http, CancellationToken ct)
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
        // QTY-REJECT-01: withdrawing a submitted request never touches the subscription; drafts were never logged.
        var entries = order.Status == OrderStatus.Draft ? []
            : await ChangeLog.ClosedWithoutChangeAsync(db, ChangeLogActor.FromHttp(http, user, ChangeSource.SelfServicePortal), order,
                ChangeResult.Withdrawn, clock.GetUtcNow(), ct);
        return await TransitionAsync(db, order, request.ConcurrencyStamp, () =>
        {
            order.Cancel();
            db.SubscriptionChangeLog.AddRange(entries);
        }, ct);
    }
}
