using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Marketplace;

/// <summary>PLAN-TAGS-01: an item of the console «Etiquetas de plan en Partner Center».</summary>
public sealed record PlanTagTaskDto(
    Guid Id, Guid OrganizationId, string OrganizationName, Guid? CustomerTenantId, PlanTagTaskKind Kind, PlanTagTaskStatus Status,
    ManagedServiceLine ServiceLine, string Tag, string? ReplacesTag, string Detail, Guid? EnrollmentId, DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt, Guid? CompletedBy, Guid ConcurrencyStamp);

/// <summary>The console's list, with whether the Hub can write tags itself (it cannot while no documented API exists).</summary>
public sealed record PlanTagTaskListDto(IReadOnlyList<PlanTagTaskDto> Items, int OpenCount, bool WritesEnabled);

public sealed record CompletePlanTagTaskRequest(Guid ConcurrencyStamp);

public static class PlanTagEndpoints
{
    public const int MaxItems = 200;

    public static IEndpointRouteBuilder MapPlanTagEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/plan-tag-tasks").WithTags("Organizations").RequireAuthorization(Policies.ManageOrganizations);
        g.MapGet("/", ListAsync).Produces<PlanTagTaskListDto>();
        g.MapPost("/{id:guid}/done", CompleteAsync).Produces<PlanTagTaskDto>();
        return app;
    }

    /// <summary>Open items first (or only), newest first; <paramref name="organizationId"/> narrows to one customer.</summary>
    private static async Task<IResult> ListAsync(
        AppDbContext db, Microsoft.Extensions.Options.IOptions<PartnerCenter.PartnerCenterOptions> options, bool open = true, Guid? organizationId = null,
        CancellationToken ct = default)
    {
        var query = db.PlanTagTasks.AsNoTracking();
        if (organizationId is { } org)
        {
            query = query.Where(t => t.OrganizationId == org);
        }
        var openCount = await query.CountAsync(t => t.Status == PlanTagTaskStatus.Open, ct);
        if (open)
        {
            query = query.Where(t => t.Status == PlanTagTaskStatus.Open);
        }
        var rows = await (
            from t in query
            join o in db.Organizations.AsNoTracking() on t.OrganizationId equals o.Id
            select new { t, o.Name, o.PartnerCenterTenantId }).ToListAsync(ct);
        var items = rows
            .OrderBy(r => r.t.Status).ThenByDescending(r => r.t.CreatedAt).Take(MaxItems)
            .Select(r => ToDto(r.t, r.Name, r.PartnerCenterTenantId)).ToList();
        var writes = options.Value.Writes;
        return Results.Ok(new PlanTagTaskListDto(items, openCount, writes.CustomerTags && writes.Mode == PartnerCenter.PartnerCenterWriteMode.Live));
    }

    /// <summary>The operator did it in Partner Center (or read the notice). The next customer sync checks the tags anyway.</summary>
    private static async Task<IResult> CompleteAsync(
        Guid id, CompletePlanTagTaskRequest request, AppDbContext db, ICurrentUser user, TimeProvider clock, CancellationToken ct)
    {
        var task = await db.PlanTagTasks.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (task is null)
        {
            return Results.NotFound();
        }
        if (task.Status != PlanTagTaskStatus.Open)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "This item is already done.");
        }
        db.Entry(task).Property(x => x.ConcurrencyStamp).OriginalValue = request.ConcurrencyStamp;
        PlanTagService.Complete(task, user.ObjectId, clock.GetUtcNow());
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "The item was modified by someone else. Reload and retry.");
        }
        var org = await db.Organizations.AsNoTracking().Where(o => o.Id == task.OrganizationId).Select(o => new { o.Name, o.PartnerCenterTenantId }).FirstAsync(ct);
        return Results.Ok(ToDto(task, org.Name, org.PartnerCenterTenantId));
    }

    private static PlanTagTaskDto ToDto(PlanTagTask t, string orgName, Guid? tenantId) => new(
        t.Id, t.OrganizationId, orgName, tenantId, t.Kind, t.Status, t.ServiceLine, t.Tag, t.ReplacesTag, t.Detail, t.EnrollmentId, t.CreatedAt,
        t.CompletedAt, t.CompletedBy, t.ConcurrencyStamp);
}
