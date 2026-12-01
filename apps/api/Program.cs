using Scalar.AspNetCore;
using System.Text.Json.Serialization;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using CspCommerce.Api.Billing;
using CspCommerce.Api.Gdap;
using CspCommerce.Api.Learning;
using CspCommerce.Api.LicenseInsight;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Notifications;
using CspCommerce.Api.Operations;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Provisioning;
using CspCommerce.Api.Security;
using CspCommerce.Api.Support;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

if (!builder.Environment.IsDevelopment())
{
    builder.Logging.ClearProviders();
    builder.Logging.AddJsonConsole(o => o.IncludeScopes = true);
}

// Every problem carries the request's correlation ID (PROV-AUTO-01): the exception handler clears the response headers
// of a 500, so the X-Correlation-ID header alone is lost exactly when support needs it.
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
{
    if (ctx.HttpContext.Items[CorrelationIdMiddleware.ItemKey] is string correlationId)
    {
        ctx.ProblemDetails.Extensions["correlationId"] = correlationId;
        ctx.HttpContext.Response.Headers[CorrelationIdMiddleware.HeaderName] = correlationId;
    }
});
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    // Numbers travel as JSON numbers only, so the OpenAPI contract (and the generated client) types them exactly.
    o.SerializerOptions.NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict;
});
// OpenAPI description of every endpoint (Diagnóstico BE-09): served and browsable (Scalar) only in Development; the
// committed copy in apps/api/openapi/v1.json is what the portal's TypeScript client is generated from.
builder.Services.AddOpenApi();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddPlatformSecurity(builder.Configuration, builder.Environment);
builder.Services.AddPartnerCenter();
builder.Services.AddMarketplace();
builder.Services.AddProvisioning();
builder.Services.AddBilling();
builder.Services.AddNotifications();
builder.Services.AddSupport();
builder.Services.AddLearning();
builder.Services.AddGdap();
builder.Services.AddCustomerHome();
builder.Services.AddLicenseInsight();
// Closes out work interrupted by a restart before any new work is accepted.
builder.Services.AddSingleton<AppInstance>();
builder.Services.AddHostedService<InstanceHeartbeatService>();

// Browser clients (the portal) call the API cross-origin with bearer tokens; no cookies are accepted. Every verb the
// API maps must be listed here or the browser blocks it (Diagnóstico v2 V2-01: PATCH was missing and broke editing a
// cart line); PortalSupportTests checks the list against the mapped endpoints.
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(allowedOrigins)
    .WithHeaders("Authorization", "Content-Type", "X-Correlation-ID")
    .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE")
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

// Migration job mode: migrate, grant the API's least-privilege role, and exit without serving requests.
if (args.Contains("--migrate-only"))
{
    try
    {
        await app.MigrateAndGrantAsync();
        Console.WriteLine("Migration job completed.");
        return;
    }
    catch (Exception ex)
    {
        // Written synchronously: the async logger may not flush before a failing job container exits.
        Console.Error.WriteLine($"Migration job failed: {ex}");
        Environment.ExitCode = 1;
        return;
    }
}

await app.MigrateIfConfiguredAsync();
await app.SeedDevelopmentDataIfConfiguredAsync();

app.UseExceptionHandler();
app.Use(async (context, next) =>
{
    // The API only serves JSON: deny framing, sniffing and any active content.
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["X-Frame-Options"] = "DENY";
    headers["Referrer-Policy"] = "no-referrer";
    headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
    headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
    headers["Cache-Control"] = "no-store";
    await next();
});
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseCors();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
// ACCESS-AUTO-01: customer-tenant users enter only as Global Administrators of a synced, active organization.
app.UseMiddleware<CustomerAccessMiddleware>();

// Liveness: process is up. Kept at /health for compatibility with existing deployment docs.
app.MapGet("/health", () => Results.Ok(new { status = "healthy", service = "csp-commerce-api" }))
    .AllowAnonymous();
// Readiness: dependencies (database) reachable.
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") })
    .AllowAnonymous();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    app.MapScalarApiReference().AllowAnonymous();
}

app.MapOrganizationEndpoints();
app.MapSelfServicePortalEndpoints();
app.MapPartnerCenterEndpoints();
app.MapSubscriptionRenewalEndpoints();
app.MapOnlineSyncEndpoints();
app.MapCatalogEndpoints();
app.MapPriceListEndpoints();
app.MapUseCaseEndpoints();
app.MapQuoteEndpoints();
app.MapOrderEndpoints();
app.MapManagedPlanEnrollmentEndpoints();
app.MapPlanTagEndpoints();
app.MapSubscriptionChangeEndpoints();
app.MapProvisioningEndpoints();
app.MapLicenseActionNotificationEndpoints();
app.MapBillingEndpoints();
app.MapSupportEndpoints();
app.MapLearningEndpoints();
app.MapSupportDashboardEndpoints();
app.MapGdapEndpoints();
app.MapCustomerHomeEndpoints();
app.MapLicenseInsightEndpoints();
app.MapPlanActivityEndpoints();
app.MapMeEndpoints();
var customerAccess = app.Configuration.GetSection(CustomerAccessOptions.Section).Get<CustomerAccessOptions>() ?? new();
if (customerAccess.RequireActiveGdap && !app.Configuration.GetValue<bool>($"{GdapOptions.Section}:Enabled"))
{
    app.Logger.LogWarning("CustomerAccess:RequireActiveGdap=true is ignored while Gdap:Enabled=false: customer access does not require GDAP. " +
        "Turn the GDAP read on (GDAP_ENABLED) for the requirement to apply.");
}
if (AuthModes.Resolve(app.Configuration, app.Environment) == AuthModes.Dev)
{
    app.Logger.LogWarning("Auth:Mode=Dev: simulated sign-in is enabled. Never use this mode outside local development and tests.");
    app.MapDevAuthEndpoints();
}

await app.RunAsync();

public partial class Program { }
