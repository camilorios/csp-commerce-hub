using Azure.Core;
using Azure.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CspCommerce.Api.Persistence;

public static class DatabaseServiceCollectionExtensions
{
    private const string PostgresEntraScope = "https://ossrdbms-aad.database.windows.net/.default";

    /// <summary>
    /// Registers PostgreSQL. With <c>Database:UseEntraAuthentication</c> the connection string has no password and
    /// the app's managed identity obtains short-lived Entra tokens, so no database secret exists anywhere.
    /// </summary>
    public static IServiceCollection AddPlatformDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(sp =>
        {
            var connectionString = configuration.GetConnectionString("Postgres")
                ?? throw new InvalidOperationException("Connection string 'Postgres' is not configured.");
            var builder = new NpgsqlDataSourceBuilder(connectionString);

            if (configuration.GetValue<bool>("Database:UseEntraAuthentication"))
            {
                // DefaultAzureCredential honours AZURE_CLIENT_ID to select the user-assigned managed identity.
                TokenCredential credential = new DefaultAzureCredential();
                builder.UsePeriodicPasswordProvider(
                    async (_, ct) => (await credential.GetTokenAsync(new TokenRequestContext([PostgresEntraScope]), ct)).Token,
                    successRefreshInterval: TimeSpan.FromMinutes(30),
                    failureRefreshInterval: TimeSpan.FromSeconds(10));
            }

            return builder.Build();
        });

        services.AddDbContext<AppDbContext>((sp, options) =>
            options.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));

        return services;
    }

    /// <summary>Applies pending migrations when <c>Database:MigrateOnStartup</c> is set (dev only; production uses a gated release step).</summary>
    public static async Task MigrateIfConfiguredAsync(this WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
        {
            return;
        }

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<AppDbContext>>();
        var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
        logger.LogInformation("Applying {Count} pending migrations", pending.Count);
        await db.Database.MigrateAsync();
    }
}
