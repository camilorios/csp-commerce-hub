using CspCommerce.Api.Domain;

namespace CspCommerce.Api.Billing;

public sealed record FiscalCertification(string AuthorizationNumber, string Series, string Number, DateTimeOffset CertifiedAt);

/// <summary>
/// Electronic invoicing (Guatemala: FEL, certified by a SAT-authorized certifier). A statement becomes a fiscal
/// document only through a configured provider; generating a statement is not fiscal compliance (ADR 0003).
/// </summary>
public interface IElectronicInvoicingProvider
{
    string Name { get; }
    bool IsConfigured { get; }
    Task<FiscalCertification> CertifyAsync(CustomerStatement statement, Organization organization, CancellationToken ct);
}

/// <summary>Default until a certifier is chosen and homologated: issuing is refused.</summary>
public sealed class NotConfiguredElectronicInvoicingProvider : IElectronicInvoicingProvider
{
    public string Name => "none";
    public bool IsConfigured => false;

    public Task<FiscalCertification> CertifyAsync(CustomerStatement statement, Organization organization, CancellationToken ct) =>
        throw new InvalidOperationException("No FEL certifier is configured.");
}

/// <summary>
/// Contract for handing approved statements to the ERP (e.g. ERPNext) for receivables and general ledger.
/// Amounts are in the statement currency; cost is included for margin accounting and never shown to customers.
/// </summary>
public sealed record ErpStatementExport(
    string StatementNumber,
    string Status,
    Guid OrganizationId,
    string OrganizationName,
    string CountryCode,
    Guid? CustomerTenantId,
    string MicrosoftInvoiceNumber,
    DateTimeOffset? PeriodStart,
    DateTimeOffset? PeriodEnd,
    string Currency,
    decimal RevenueTotal,
    decimal CostTotal,
    string? FiscalAuthorizationNumber,
    IReadOnlyList<ErpStatementLine> Lines);

public sealed record ErpStatementLine(string Description, string? SubscriptionId, decimal Quantity, decimal Revenue, decimal Cost, string Kind);
