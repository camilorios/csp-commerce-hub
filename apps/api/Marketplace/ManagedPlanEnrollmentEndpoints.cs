using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Marketplace;

/// <summary>MANAGED-02: a customer's managed-services plan as the partner's console shows it.</summary>
public sealed record ManagedPlanEnrollmentDto(
    Guid Id, Guid OrganizationId, ManagedServiceLine ServiceLine, Guid CatalogItemId, string PlanName, string? Sku, decimal PercentOfStatement,
    ManagedServiceLine PercentBase, ManagedPlanEnrollmentStatus Status, ManagedPlanEnrollmentOrigin Origin, DateTimeOffset StartsAt,
    DateTimeOffset? EndsAt, Guid? SourceOrderId, Guid? SourceOrderLineId, DateTimeOffset? ConfirmedAt, Guid? ConfirmedBy, DateTimeOffset? EndedAt,
    Guid? EndedBy, string? EndReason, Guid ConcurrencyStamp, DateTimeOffset CreatedAt);

/// <summary>The partner's console reads these to offer the end date (D1).</summary>
public sealed record ManagedPlanEnrollmentListDto(
    IReadOnlyList<ManagedPlanEnrollmentDto> Items, ManagedPlanEndMode EndMode, ManagedLegacyPurchases LegacyPurchases, ManagedNewPlanStart NewPlanStart,
    DateTimeOffset EndOfCurrentMonth);

/// <summary>"Finalizar plan". <paramref name="EndsOn"/> is only read when D1 is ChosenDate.</summary>
public sealed record EndManagedPlanRequest(Guid ConcurrencyStamp, DateOnly? EndsOn = null, string? Reason = null);

/// <summary>"Confirmar" a plan delivered before MANAGED-02.</summary>
public sealed record ConfirmManagedPlanRequest(Guid ConcurrencyStamp);

public static class ManagedPlanEnrollmentEndpoints
{
    public static IEndpointRouteBuilder MapManagedPlanEnrollmentEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/organizations/{organizationId:guid}/managed-plans").WithTags("Organizations")
            .RequireAuthorization(Policies.ManageOrganizations);
        g.MapGet("/", ListAsync).Produces<ManagedPlanEnrollmentListDto>();
        g.MapPost("/{enrollmentId:guid}/end", EndAsync).Produces<ManagedPlanEnrollmentDto>();
        g.MapPost("/{enrollmentId:guid}/confirm", ConfirmAsync).Produces<ManagedPlanEnrollmentDto>();
        return app;
    }

    internal static ManagedPlanEnrollmentDto ToDto(ManagedPlanEnrollment e) => new(
        e.Id, e.OrganizationId, e.ServiceLine, e.CatalogItemId, e.PlanName, e.Sku, e.PercentOfStatement, e.PercentBase, e.Status, e.Origin,
        e.StartsAt, e.EndsAt, e.SourceOrderId, e.SourceOrderLineId, e.ConfirmedAt, e.ConfirmedBy, e.EndedAt, e.EndedBy, e.EndReason,
        e.ConcurrencyStamp, e.CreatedAt);

    private static IResult Conflict(string title, string? code = null) => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: title,
        extensions: code is null ? null : new Dictionary<string, object?> { ["code"] = code });

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    /// <summary>Every enrollment of the customer, open ones first, newest first.</summary>
    private static async Task<IResult> ListAsync(
        Guid organizationId, AppDbContext db, IOptions<ManagedServicesOptions> options, TimeProvider clock, CancellationToken ct)
    {
        if (!await db.Organizations.AnyAsync(o => o.Id == organizationId, ct))
        {
            return Results.NotFound();
        }
        var items = await db.ManagedPlanEnrollments.AsNoTracking().Where(e => e.OrganizationId == organizationId).ToListAsync(ct);
        var o = options.Value;
        return Results.Ok(new ManagedPlanEnrollmentListDto(
            items.OrderBy(e => e.Status == ManagedPlanEnrollmentStatus.Ended || e.EndsAt is not null).ThenByDescending(e => e.StartsAt)
                .Select(ToDto).ToList(),
            o.EndMode, o.LegacyPurchases, o.NewPlanStart, ManagedPlanEnrollments.EndOfMonth(clock.GetUtcNow())));
    }

    /// <summary>
    /// "Finalizar plan" (D1): an active plan is charged until the end of the current month (or the partner's date) and
    /// frees its service line at once, so the customer can order another plan of the line (it starts per D3). An unconfirmed
    /// plan, never charged, ends now. A plan still reserved by an order in progress is ended by rejecting or cancelling it. Recorded in the audit log (who and when) like every change.
    /// </summary>
    private static async Task<IResult> EndAsync(
        Guid organizationId, Guid enrollmentId, EndManagedPlanRequest request, AppDbContext db, ICurrentUser user, TimeProvider clock,
        IOptions<ManagedServicesOptions> options, PlanTagService planTags, CancellationToken ct)
    {
        var e = await db.ManagedPlanEnrollments.FirstOrDefaultAsync(x => x.Id == enrollmentId && x.OrganizationId == organizationId, ct);
        if (e is null)
        {
            return Results.NotFound();
        }
        if (request.Reason is { Length: > ManagedPlanEnrollment.EndReasonMaxLength })
        {
            return Invalid("reason", $"At most {ManagedPlanEnrollment.EndReasonMaxLength} characters.");
        }
        if (e.Status == ManagedPlanEnrollmentStatus.Requested)
        {
            return Conflict("This plan is still an order in progress: reject or cancel the order instead.");
        }
        if (!e.HoldsLine)
        {
            return Conflict("This plan has already ended or has an end date.");
        }
        var now = clock.GetUtcNow();
        var (endsAt, error) = ManagedPlanEnrollments.EndFor(e, options.Value, request.EndsOn, now);
        if (error is not null)
        {
            return Invalid("endsOn", error);
        }
        db.Entry(e).Property(x => x.ConcurrencyStamp).OriginalValue = request.ConcurrencyStamp;
        if (e.Status != ManagedPlanEnrollmentStatus.Active)
        {
            e.Status = ManagedPlanEnrollmentStatus.Ended;
        }
        e.EndsAt = endsAt;
        e.EndedAt = now;
        e.EndedBy = user.ObjectId;
        e.EndReason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The plan was modified by someone else. Reload and retry.");
        }
        // PLAN-TAGS-01: its tag in Partner Center goes too (written when allowed, else «Quitar etiqueta …» in the console).
        await planTags.OnPlanEndedAsync(db, e, e.Id.ToString(), ct);
        return Results.Ok(ToDto(e));
    }

    /// <summary>
    /// "Confirmar" (D2): a plan delivered before MANAGED-02 starts being charged, at the percentage frozen by the backfill,
    /// from the current month (earlier periods are never charged retroactively).
    /// </summary>
    private static async Task<IResult> ConfirmAsync(
        Guid organizationId, Guid enrollmentId, ConfirmManagedPlanRequest request, AppDbContext db, ICurrentUser user, TimeProvider clock,
        CancellationToken ct)
    {
        var e = await db.ManagedPlanEnrollments.FirstOrDefaultAsync(x => x.Id == enrollmentId && x.OrganizationId == organizationId, ct);
        if (e is null)
        {
            return Results.NotFound();
        }
        if (e.Status != ManagedPlanEnrollmentStatus.PendingConfirmation || e.EndsAt is not null)
        {
            return Conflict("Only a plan pending confirmation can be confirmed.");
        }
        var now = clock.GetUtcNow();
        db.Entry(e).Property(x => x.ConcurrencyStamp).OriginalValue = request.ConcurrencyStamp;
        ManagedPlanEnrollments.Confirm(e, user.ObjectId, now);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The plan was modified by someone else. Reload and retry.");
        }
        return Results.Ok(ToDto(e));
    }
}
