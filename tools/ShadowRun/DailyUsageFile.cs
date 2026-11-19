using System.Text;
using CspCommerce.Api.Billing;

namespace CspCommerce.ShadowRun;

/// <summary>One row of Microsoft's daily rated usage (new commerce, Azure plan), only the columns the shadow run compares.</summary>
public sealed record DailyUsage(
    string? CustomerId, string? CustomerName, string? InvoiceNumber, string? SubscriptionId, DateTimeOffset? ChargeStartDate, DateTimeOffset? ChargeEndDate,
    DateTimeOffset? UsageDate, decimal BillingPreTaxTotal, string? BillingCurrency);

/// <summary>
/// Reads the billed or unbilled daily rated usage CSV as Partner Center exports it (columns per
/// learn.microsoft.com/partner-center/billing/daily-rated-usage-recon-files: CustomerId, CustomerName, InvoiceNumber (billed
/// only), SubscriptionId, ChargeStartDate, ChargeEndDate, UsageDate, BillingPreTaxTotal, BillingCurrency, …), with the same
/// lenient number and date parsing as the invoice reconciliation.
/// </summary>
public static class DailyUsageFile
{
    public static async Task<List<DailyUsage>> ReadAsync(string path, CancellationToken ct)
    {
        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var csv = new CsvReader(reader);
        var header = await csv.ReadHeaderAsync(ct) ?? throw new ReconciliationFileException("El archivo de uso diario está vacío.");
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < header.Count; i++)
        {
            index.TryAdd(Normalize(header[i]), i);
        }
        foreach (var required in new[] { "customerid", "subscriptionid", "billingpretaxtotal" })
        {
            if (!index.ContainsKey(required))
            {
                throw new ReconciliationFileException($"{Path.GetFileName(path)} no es un archivo de uso diario calificado: falta la columna {required}.");
            }
        }
        var commaDecimals = csv.Delimiter == ';';
        var rows = new List<DailyUsage>();
        while (await csv.ReadRowAsync(ct) is { } row)
        {
            if (row.Count == 1 && string.IsNullOrWhiteSpace(row[0]))
            {
                continue;
            }
            string? S(string name) => index.TryGetValue(name, out var i) && i < row.Count ? ReconciliationFile.Clean(row[i]) : null;
            DateTimeOffset? T(string name) => S(name) is { } text ? ReconciliationFile.ParseDate(text, commaDecimals) : null;
            var total = S("billingpretaxtotal") is { } amount
                ? ReconciliationFile.ParseDecimal(amount, commaDecimals) ?? throw new ReconciliationFileException($"Fila {csv.RowNumber}: BillingPreTaxTotal «{amount}» no es un número.")
                : 0m;
            rows.Add(new DailyUsage(S("customerid"), S("customername"), S("invoicenumber"), S("subscriptionid"), T("chargestartdate"), T("chargeenddate"),
                T("usagedate"), total, S("billingcurrency")));
        }
        return rows;
    }

    private static string Normalize(string header) =>
        new(header.Trim().Trim('\uFEFF', '"').Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
