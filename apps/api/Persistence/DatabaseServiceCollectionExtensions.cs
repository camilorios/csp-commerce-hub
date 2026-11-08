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

    /// <summary>
    /// Migration job entry point (<c>--migrate-only</c>), run as the database administrator identity: applies pending
    /// migrations, then gives the application identity (<c>Database:ApplicationRole</c>) DML-only access, so the API
    /// itself never needs DDL or administrator rights (Codex review H11).
    /// </summary>
    public static async Task MigrateAndGrantAsync(this WebApplication app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<AppDbContext>>();
        var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
        logger.LogInformation("Applying {Count} pending migrations", pending.Count);
        await db.Database.MigrateAsync();
        // Default use-case recommendations (Diagnóstico 4.4), only into an empty table.
        logger.LogInformation("Seeded {Count} use cases", await Marketplace.UseCaseSeed.SeedIfEmptyAsync(db, default));

        var role = app.Configuration["Database:ApplicationRole"];
        if (string.IsNullOrWhiteSpace(role))
        {
            return;
        }
        // Entra principals are created through pgaadauth_create_principal, which only exists in the server's
        // "postgres" database; the grants themselves run in the application database.
        var grants = ApplicationRoleGrants(role);
        Console.WriteLine($"Grant step (postgres database): {grants[0]}");
        await ExecuteInPostgresDatabaseAsync(app.Configuration, grants[0]);
        foreach (var sql in grants.Skip(1))
        {
#pragma warning disable EF1002 // The role name is validated by ApplicationRoleGrants and quoted as an identifier.
            Console.WriteLine($"Grant step: {sql}");
            await db.Database.ExecuteSqlRawAsync(sql);
#pragma warning restore EF1002
        }
        logger.LogInformation("Granted DML-only access to {Role}", role);
    }

    /// <summary>
    /// SQL that creates the Entra principal for the application identity (if missing) and grants DML on the schema,
    /// including tables created by future migrations. Only identity names with letters, digits, '-' and '_' are accepted.
    /// </summary>
    public static IReadOnlyList<string> ApplicationRoleGrants(string role)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(role, "^[A-Za-z0-9_-]{1,63}$"))
        {
            throw new ArgumentException("Invalid application role name.", nameof(role));
        }
        var id = $"\"{role}\"";
        return
        [
            $"DO $$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{role}') THEN PERFORM pgaadauth_create_principal('{role}', false, false); END IF; END $$;",
            $"GRANT USAGE ON SCHEMA public TO {id};",
            $"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO {id};",
            $"GRANT USAGE, SELECT, UPDATE ON ALL SEQUENCES IN SCHEMA public TO {id};",
            $"ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO {id};",
            $"ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT USAGE, SELECT, UPDATE ON SEQUENCES TO {id};",
            // An identity that used to be the server's Entra admin keeps azure_pg_admin: drop it (best effort, logged).
            $"DO $$ BEGIN IF pg_has_role('{role}', 'azure_pg_admin', 'MEMBER') THEN REVOKE azure_pg_admin FROM {id}; END IF; " +
            $"EXCEPTION WHEN undefined_object OR insufficient_privilege THEN RAISE WARNING 'Could not revoke azure_pg_admin from {role}'; END $$;",
        ];
    }

    /// <summary>Runs one statement in the server's built-in "postgres" database with the same identity.</summary>
    private static async Task ExecuteInPostgresDatabaseAsync(IConfiguration configuration, string sql)
    {
        var csb = new NpgsqlConnectionStringBuilder(configuration.GetConnectionString("Postgres")) { Database = "postgres" };
        var builder = new NpgsqlDataSourceBuilder(csb.ConnectionString);
        if (configuration.GetValue<bool>("Database:UseEntraAuthentication"))
        {
            TokenCredential credential = new DefaultAzureCredential();
            builder.UsePasswordProvider(
                _ => credential.GetToken(new TokenRequestContext([PostgresEntraScope]), default).Token,
                async (_, ct) => (await credential.GetTokenAsync(new TokenRequestContext([PostgresEntraScope]), ct)).Token);
        }
        await using var source = builder.Build();
#pragma warning disable CA2100 // Only called with statements built from a validated role name.
        await using var cmd = source.CreateCommand(sql);
#pragma warning restore CA2100
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Applies pending migrations when <c>Database:MigrateOnStartup</c> is set (dev only; production uses the migration job).</summary>
    public static async Task MigrateIfConfiguredAsync(this WebApplication app)
    {
        // Only for local development: deployed environments migrate from the --migrate-only job, so replicas never race
        // to apply migrations (Diagnóstico BE-07).
        if (!app.Configuration.GetValue<bool>("Database:MigrateOnStartup") || !app.Environment.IsDevelopment())
        {
            return;
        }

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<AppDbContext>>();
        var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
        logger.LogInformation("Applying {Count} pending migrations", pending.Count);
        await db.Database.MigrateAsync();
        await Marketplace.UseCaseSeed.SeedIfEmptyAsync(db, default);
    }
}
