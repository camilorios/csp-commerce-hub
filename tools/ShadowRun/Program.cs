using System.Globalization;
using CspCommerce.Api.Marketplace;

// MANAGED-02 shadow run (read-only). Usage: docs/integrations/MANAGED-SHADOW-RUN.md
//   dotnet run --project tools/ShadowRun -- --connection "<copy>" --recon invoice.csv [--recon …] [--daily-usage usage.csv]
//     [--months 2026-10,2026-11] [--invoices G000000001] [--fallback-margin 0] [--legacy-purchases PendingConfirmation]
//     [--end-mode EndOfCurrentMonth] [--new-plan-start NextPeriod] [--statement-tenants <guid>,…] --out diff.csv
namespace CspCommerce.ShadowRun;

/// <summary>Command line of the shadow run (a named class: the API project already has the global top-level Program).</summary>
public static class ShadowRunProgram
{
    public static async Task<int> Main(string[] args)
    {
        var recon = new List<string>();
        var usage = new List<string>();
        string? connection = null, output = null;
        var months = new List<string>();
        var invoices = new List<string>();
        var tenants = new List<Guid>();
        decimal fallback = 0m;
        var managed = new ManagedServicesOptions();
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Falta el valor de {args[i]}.");
            static IEnumerable<string> List(string value) => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            switch (args[i])
            {
                case "--recon": recon.Add(Next()); break;
                case "--daily-usage": usage.Add(Next()); break;
                case "--connection": connection = Next(); break;
                case "--out": output = Next(); break;
                case "--months": months.AddRange(List(Next())); break;
                case "--invoices": invoices.AddRange(List(Next())); break;
                case "--statement-tenants": tenants.AddRange(List(Next()).Select(Guid.Parse)); break;
                case "--fallback-margin": fallback = decimal.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--legacy-purchases": managed.LegacyPurchases = Enum.Parse<ManagedLegacyPurchases>(Next()); break;
                case "--end-mode": managed.EndMode = Enum.Parse<ManagedPlanEndMode>(Next()); break;
                case "--new-plan-start": managed.NewPlanStart = Enum.Parse<ManagedNewPlanStart>(Next()); break;
                default:
                    Console.Error.WriteLine($"Argumento desconocido: {args[i]}. Ver docs/integrations/MANAGED-SHADOW-RUN.md");
                    return 2;
            }
        }
        connection ??= Environment.GetEnvironmentVariable("SHADOW_RUN_CONNECTION");
        if (recon.Count == 0 || connection is null || output is null)
        {
            Console.Error.WriteLine("Uso: --connection <copia> (o SHADOW_RUN_CONNECTION) --recon <conciliación.csv> [--recon …] [--daily-usage <uso.csv>] " +
                                    "[--months yyyy-MM,…] [--invoices G…,…] --out <diff.csv>");
            return 2;
        }
        var result = await ShadowRunner.RunAsync(new ShadowOptions
        {
            ReconciliationFiles = recon,
            DailyUsageFiles = usage,
            ConnectionString = connection,
            Months = months,
            Invoices = invoices,
            OutputPath = output,
            FallbackMarginPercent = fallback,
            Managed = managed,
            StatementTenantIds = tenants,
        }, CancellationToken.None);
        Console.WriteLine($"Facturas recalculadas: {string.Join(", ", result.InvoicesRecalculated)}");
        Console.WriteLine($"Filas del diff: {result.Rows.Count} → {output}");
        foreach (var (cause, count) in result.CountByCause)
        {
            Console.WriteLine($"  {cause}: {count}");
        }
        // Exit code 1 when something differs, so a pipeline can tell a clean run apart.
        return result.Rows.All(r => r.Cause == ShadowRunner.Same) ? 0 : 1;
    }
}
