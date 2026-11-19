using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;

namespace CspCommerce.Api.Tests;

/// <summary>What the live delivery of a managed-services plan leaves behind since MANAGED-02: an active enrollment with the order line's rate.</summary>
internal static class ManagedEnrollmentSeed
{
    public static void AddActiveEnrollment(this AppDbContext db, Guid organizationId, Order order, OrderLine line, DateTimeOffset startsAt) =>
        db.ManagedPlanEnrollments.Add(new ManagedPlanEnrollment
        {
            OrganizationId = organizationId,
            ServiceLine = line.ServiceLine!.Value,
            CatalogItemId = line.CatalogItemId,
            PlanName = line.ItemName!,
            Sku = line.Sku,
            PercentOfStatement = line.PercentOfStatement!.Value,
            PercentBase = line.PercentBase!.Value,
            Status = ManagedPlanEnrollmentStatus.Active,
            StartsAt = startsAt,
            SourceOrderLineId = line.Id,
            SourceOrderId = order.Id,
        });
}
