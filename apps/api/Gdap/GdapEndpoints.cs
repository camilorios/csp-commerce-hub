using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using CspCommerce.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Gdap;

/// <summary>A customer's GDAP state. <c>Enabled=false</c> while <c>Gdap:Enabled</c> is off (the portal hides it).</summary>
public sealed record GdapStatusDto(bool Enabled, GdapState State, DateTimeOffset? EndsAt, bool AutoExtends, DateTimeOffset? CheckedAt);

/// <summary>Partner overview: last reads and how many customers are in each state.</summary>
public sealed record GdapOverviewDto(
    bool Enabled,
    bool Verified,
    DateTimeOffset? LastReadAt,
    DateTimeOffset? LastAttemptAt,
    bool? LastAttemptSucceeded,
    string? LastError,
    List<GdapStateCountDto> Customers);

public sealed record GdapStateCountDto(GdapState State, int Count);

public static class GdapEndpoints
{
    public static IServiceCollection AddGdap(this IServiceCollection services)
    {
        services.AddOptions<GdapOptions>().BindConfiguration(GdapOptions.Section)
            .Validate(o => Uri.TryCreate(o.GraphBaseUrl, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps,
                "Gdap:GraphBaseUrl must be an https URL.")
            .Validate(o => o.ExpiringDays is >= 1 and <= 365, "Gdap:ExpiringDays must be between 1 and 365.")
            .Validate(o => o.StaleAfterHours is >= 1 and <= 24 * 30, "Gdap:StaleAfterHours must be between 1 and 720.")
            .Validate(o => o.MaxPages is >= 1 and <= 1000, "Gdap:MaxPages must be between 1 and 1000.")
            .ValidateOnStart();
        // Same secretless app credential and handler as billing (federated managed identity).
        services.TryAddSingleton<IGraphTokenProvider, AzureIdentityGraphTokenProvider>();
        services.TryAddTransient<GraphAuthHandler>();
        services.AddHttpClient(GdapGraphClient.HttpClientName, (sp, http) =>
            {
                var url = sp.GetRequiredService<IOptions<GdapOptions>>().Value.GraphBaseUrl;
                http.BaseAddress = new Uri(url.EndsWith('/') ? url : url + "/");
            })
            .AddHttpMessageHandler<GraphAuthHandler>();
        services.AddSingleton<IGdapGraphClient, GdapGraphClient>();
        services.AddSingleton<GdapStatusReader>();
        services.AddSingleton<GdapSyncService>();
        // ADMIN-SUP-01: the support dashboard's GDAP column reads this mirror (replaces the default NoGdapSource).
        services.Replace(ServiceDescriptor.Singleton<ISupportDashboardGdapSource, GdapDashboardSource>());
        return services;
    }

    public static IEndpointRouteBuilder MapGdapEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/organizations/{id:guid}/gdap", OrganizationStatusAsync).WithTags("Gdap").Produces<GdapStatusDto>()
            .WithSummary("Estado de la relación de administración delegada (GDAP) del cliente con el partner.");
        app.MapGet("/api/v1/gdap/summary", SummaryAsync).WithTags("Gdap").Produces<GdapOverviewDto>()
            .RequireAuthorization(Policies.PartnerStaff)
            .WithSummary("Resumen GDAP para la consola: últimas lecturas de Microsoft Graph y clientes por estado.");
        return app;
    }

    public static GdapStatusDto ToDto(GdapSnapshot snapshot, Guid? tenantId)
    {
        var s = snapshot.For(tenantId);
        return new GdapStatusDto(snapshot.Enabled, s.State, s.EndsAt, s.AutoExtends, snapshot.Verified ? snapshot.LastSuccess?.CompletedAt : null);
    }

    private static async Task<IResult> OrganizationStatusAsync(Guid id, AppDbContext db, GdapStatusReader reader, CancellationToken ct)
    {
        // Members only: the query filter makes other organizations indistinguishable from missing ones.
        var org = await db.Organizations.AsNoTracking().Where(o => o.Id == id).Select(o => new { o.PartnerCenterTenantId }).FirstOrDefaultAsync(ct);
        if (org is null)
        {
            return Results.NotFound();
        }
        var snapshot = await reader.LoadAsync(db, org.PartnerCenterTenantId ?? Guid.Empty, ct);
        return Results.Ok(ToDto(snapshot, org.PartnerCenterTenantId));
    }

    private static async Task<IResult> SummaryAsync(AppDbContext db, GdapStatusReader reader, CancellationToken ct)
    {
        var snapshot = await reader.LoadAsync(db, null, ct);
        var counts = Enum.GetValues<GdapState>().ToDictionary(s => s, _ => 0);
        if (snapshot.Enabled)
        {
            var tenants = await db.Organizations.AsNoTracking().Select(o => o.PartnerCenterTenantId).ToListAsync(ct);
            foreach (var t in tenants)
            {
                counts[snapshot.For(t).State]++;
            }
        }
        return Results.Ok(new GdapOverviewDto(
            snapshot.Enabled,
            snapshot.Verified,
            snapshot.LastSuccess?.CompletedAt,
            snapshot.LastAttempt?.CompletedAt,
            snapshot.LastAttempt?.Succeeded,
            snapshot.LastAttempt is { Succeeded: false } failed ? failed.Error : null,
            counts.Select(c => new GdapStateCountDto(c.Key, c.Value)).ToList()));
    }
}
