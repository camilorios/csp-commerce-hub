using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Marketplace;

public sealed record CreateQuoteRequest(string? Subject, string? Details, int? UserCount, string? Source);
public sealed record UpdateQuoteStatusRequest(QuoteStatus Status);

public sealed record QuoteRequestDto(
    Guid Id, Guid OrganizationId, string OrganizationName, string Subject, string? Details, int? UserCount, string? Source,
    QuoteStatus Status, string? RequestedByName, DateTimeOffset CreatedAt);

/// <summary>
/// Requests for professional services (implementing a use case, or a plan priced per engagement). Customers create
/// them for their organization; the partner follows them up from the console.
/// </summary>
public static class QuoteEndpoints
{
    public static IEndpointRouteBuilder MapQuoteEndpoints(this IEndpointRouteBuilder app)
    {
        var org = app.MapGroup("/api/v1/organizations/{organizationId:guid}/quote-requests").WithTags("Quotes");
        org.MapPost("/", CreateAsync).Produces<QuoteRequestDto>();
        org.MapGet("/", ListForOrganizationAsync).Produces<List<QuoteRequestDto>>();

        var all = app.MapGroup("/api/v1/quote-requests").WithTags("Quotes");
        all.MapGet("/", ListAllAsync).Produces<List<QuoteRequestDto>>().RequireAuthorization(Policies.PartnerStaff);
        all.MapPost("/{id:guid}/status", UpdateStatusAsync).Produces<QuoteRequestDto>().RequireAuthorization(Policies.ManageOrganizations);
        return app;
    }

    private static IQueryable<QuoteRequestDto> Project(AppDbContext db, IQueryable<QuoteRequest> query) =>
        query.Join(db.Organizations, q => q.OrganizationId, o => o.Id, (q, o) => new QuoteRequestDto(
            q.Id, q.OrganizationId, o.Name, q.Subject, q.Details, q.UserCount, q.Source, q.Status, q.RequestedByName, q.CreatedAt));

    private static async Task<IResult> CreateAsync(
        Guid organizationId, CreateQuoteRequest request, AppDbContext db, ICurrentUser user, HttpContext http, CancellationToken ct)
    {
        // The organization filter turns organizations the caller does not belong to into 404.
        if (!await db.Organizations.AnyAsync(o => o.Id == organizationId, ct))
        {
            return Results.NotFound();
        }
        var subject = request.Subject?.Trim() ?? "";
        var details = request.Details?.Trim();
        if (subject.Length is < 3 or > 200 || details?.Length > 4000 || request.UserCount is < 1 or > 1_000_000 || request.Source?.Length > 64)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["quote"] = ["Subject 3-200 chars, details up to 4000 chars and a positive number of users are required."],
            });
        }

        var quote = new QuoteRequest
        {
            OrganizationId = organizationId,
            Subject = subject,
            Details = string.IsNullOrEmpty(details) ? null : details,
            UserCount = request.UserCount,
            Source = request.Source?.Trim(),
            RequestedBy = user.ObjectId,
            RequestedByName = http.User.Identity?.Name ?? http.User.FindFirst("name")?.Value,
        };
        db.QuoteRequests.Add(quote);
        await db.SaveChangesAsync(ct);
        var dto = await Project(db, db.QuoteRequests.AsNoTracking().Where(q => q.Id == quote.Id)).SingleAsync(ct);
        return Results.Created($"/api/v1/organizations/{organizationId}/quote-requests/{quote.Id}", dto);
    }

    private static async Task<IResult> ListForOrganizationAsync(Guid organizationId, AppDbContext db, CancellationToken ct)
    {
        if (!await db.Organizations.AnyAsync(o => o.Id == organizationId, ct))
        {
            return Results.NotFound();
        }
        var rows = await Project(db, db.QuoteRequests.AsNoTracking().Where(q => q.OrganizationId == organizationId)).ToListAsync(ct);
        return Results.Ok(rows.OrderByDescending(q => q.CreatedAt));
    }

    private static async Task<IResult> ListAllAsync(AppDbContext db, QuoteStatus? status = null, CancellationToken ct = default)
    {
        var query = db.QuoteRequests.AsNoTracking();
        if (status is { } s)
        {
            query = query.Where(q => q.Status == s);
        }
        var rows = await Project(db, query).ToListAsync(ct);
        return Results.Ok(rows.OrderByDescending(q => q.CreatedAt).Take(500));
    }

    private static async Task<IResult> UpdateStatusAsync(Guid id, UpdateQuoteStatusRequest request, AppDbContext db, CancellationToken ct)
    {
        if (!Enum.IsDefined(request.Status))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["Unknown status."] });
        }
        var quote = await db.QuoteRequests.FirstOrDefaultAsync(q => q.Id == id, ct);
        if (quote is null)
        {
            return Results.NotFound();
        }
        quote.Status = request.Status;
        await db.SaveChangesAsync(ct);
        return Results.Ok(await Project(db, db.QuoteRequests.AsNoTracking().Where(q => q.Id == id)).SingleAsync(ct));
    }
}
