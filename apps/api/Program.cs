using System.Text.Json.Serialization;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

if (!builder.Environment.IsDevelopment())
{
    builder.Logging.ClearProviders();
    builder.Logging.AddJsonConsole(o => o.IncludeScopes = true);
}

builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddPlatformSecurity(builder.Configuration);
builder.Services.AddPartnerCenter();

builder.Services.AddDbContext<AppDbContext>((sp, options) =>
{
    var connectionString = sp.GetRequiredService<IConfiguration>().GetConnectionString("Postgres")
        ?? throw new InvalidOperationException("Connection string 'Postgres' is not configured.");
    options.UseNpgsql(connectionString);
});

builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>("database", tags: ["ready"]);

var app = builder.Build();

app.UseExceptionHandler();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

// Liveness: process is up. Kept at /health for compatibility with existing deployment docs.
app.MapGet("/health", () => Results.Ok(new { status = "healthy", service = "csp-commerce-api" }))
    .AllowAnonymous();
// Readiness: dependencies (database) reachable.
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") })
    .AllowAnonymous();

app.MapGet("/api/v1/catalog", () => Results.Ok(new
{
    mode = "sample",
    products = new[] {
        new { id = "sample-m365", name = "Microsoft 365 (sample)", purchasable = false },
        new { id = "sample-azure", name = "Azure (sample)", purchasable = false }
    }
}));

app.MapOrganizationEndpoints();
app.MapPartnerCenterEndpoints();

app.Run();

public partial class Program { }
