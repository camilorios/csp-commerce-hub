using System.Text.Json.Serialization;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using CspCommerce.Api.Billing;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Provisioning;
using CspCommerce.Api.Security;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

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
builder.Services.AddMarketplace();
builder.Services.AddProvisioning();
builder.Services.AddBilling();

// Browser clients (the portal) call the API cross-origin with bearer tokens; no cookies are accepted.
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(allowedOrigins)
    .WithHeaders("Authorization", "Content-Type", "X-Correlation-ID")
    .WithMethods("GET", "POST", "PUT", "DELETE")
    .WithExposedHeaders("X-Correlation-ID")));

builder.Services.AddPlatformDatabase(builder.Configuration);

// Telemetry to Application Insights only when a connection string is provided (Azure); no-op locally and in tests.
if (!string.IsNullOrEmpty(builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
{
    builder.Services.AddOpenTelemetry().UseAzureMonitor();
}

builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>("database", tags: ["ready"]);

var app = builder.Build();

await app.MigrateIfConfiguredAsync();

app.UseExceptionHandler();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseCors();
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
app.MapCatalogEndpoints();
app.MapOrderEndpoints();
app.MapProvisioningEndpoints();
app.MapBillingEndpoints();
app.MapMeEndpoints();

await app.RunAsync();

public partial class Program { }
