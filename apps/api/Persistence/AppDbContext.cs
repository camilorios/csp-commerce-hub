using CspCommerce.Api.Domain;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace CspCommerce.Api.Persistence;

public class AppDbContext(DbContextOptions<AppDbContext> options, ICurrentUser currentUser, TimeProvider clock)
    : DbContext(options)
{
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<OrganizationMembership> OrganizationMemberships => Set<OrganizationMembership>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<CustomerSubscription> CustomerSubscriptions => Set<CustomerSubscription>();
    public DbSet<PartnerCenterProduct> PartnerCenterProducts => Set<PartnerCenterProduct>();
    public DbSet<SyncRun> SyncRuns => Set<SyncRun>();

    // Read by the global query filters on every query, so isolation follows the current request's caller.
    private Guid CurrentUserId => currentUser.ObjectId ?? Guid.Empty;
    private bool CurrentUserIsPartnerStaff => currentUser.IsPartnerStaff;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Organization>(b =>
        {
            b.ToTable("organizations");
            b.Property(o => o.Name).HasMaxLength(Organization.NameMaxLength).IsRequired();
            b.Property(o => o.CountryCode).HasMaxLength(2).IsFixedLength().IsRequired();
            b.Property(o => o.Status).HasConversion<string>().HasMaxLength(32);
            b.Property(o => o.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(o => o.PartnerCenterTenantId).IsUnique();
            b.HasIndex(o => o.Name);
            // Tenant isolation: customers only see organizations they belong to.
            b.HasQueryFilter(o => !o.IsDeleted &&
                (CurrentUserIsPartnerStaff ||
                 o.Memberships.Any(m => !m.IsDeleted && m.UserObjectId == CurrentUserId)));
        });

        modelBuilder.Entity<OrganizationMembership>(b =>
        {
            b.ToTable("organization_memberships");
            b.Property(m => m.Role).HasConversion<string>().HasMaxLength(32);
            b.Property(m => m.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(m => new { m.OrganizationId, m.UserObjectId }).IsUnique();
            b.HasIndex(m => m.UserObjectId);
            b.HasOne(m => m.Organization).WithMany(o => o.Memberships)
                .HasForeignKey(m => m.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(m => !m.IsDeleted);
        });

        modelBuilder.Entity<CustomerSubscription>(b =>
        {
            b.ToTable("customer_subscriptions");
            b.Property(x => x.PartnerCenterSubscriptionId).HasMaxLength(64);
            b.Property(x => x.OfferId).HasMaxLength(128);
            b.Property(x => x.OfferName).HasMaxLength(256);
            b.Property(x => x.FriendlyName).HasMaxLength(256);
            b.Property(x => x.ProductType).HasMaxLength(64);
            b.Property(x => x.UnitType).HasMaxLength(64);
            b.Property(x => x.Status).HasMaxLength(32);
            b.Property(x => x.BillingCycle).HasMaxLength(32);
            b.Property(x => x.TermDuration).HasMaxLength(16);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => x.PartnerCenterSubscriptionId).IsUnique();
            b.HasIndex(x => x.OrganizationId);
            b.HasOne(x => x.Organization).WithMany()
                .HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            // Tenant-owned: same isolation rule as organizations, keyed by OrganizationId.
            b.HasQueryFilter(x => !x.IsDeleted &&
                (CurrentUserIsPartnerStaff ||
                 OrganizationMemberships.Any(m => m.OrganizationId == x.OrganizationId && m.UserObjectId == CurrentUserId)));
        });

        modelBuilder.Entity<PartnerCenterProduct>(b =>
        {
            b.ToTable("partner_center_products");
            b.Property(x => x.ProductId).HasMaxLength(64);
            b.Property(x => x.Country).HasMaxLength(2).IsFixedLength();
            b.Property(x => x.TargetView).HasMaxLength(64);
            b.Property(x => x.Title).HasMaxLength(512);
            b.Property(x => x.Description).HasMaxLength(4000);
            b.Property(x => x.ProductType).HasMaxLength(64);
            b.Property(x => x.PublisherName).HasMaxLength(256);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => new { x.ProductId, x.Country, x.TargetView }).IsUnique();
            b.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<SyncRun>(b =>
        {
            b.ToTable("sync_runs");
            b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            b.Property(x => x.Error).HasMaxLength(2000);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => new { x.Kind, x.Status });
            b.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<AuditEntry>(b =>
        {
            b.ToTable("audit_entries");
            b.Property(a => a.Action).HasMaxLength(32);
            b.Property(a => a.EntityType).HasMaxLength(128);
            b.Property(a => a.ChangedProperties).HasMaxLength(2000);
            b.Property(a => a.CorrelationId).HasMaxLength(64);
            b.HasIndex(a => new { a.EntityType, a.EntityId });
            b.HasIndex(a => a.OccurredAt);
        });
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ApplyAuditRules();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ApplyAuditRules();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    private void ApplyAuditRules()
    {
        var now = clock.GetUtcNow();
        var actor = currentUser.ObjectId;
        var audits = new List<AuditEntry>();

        foreach (var entry in ChangeTracker.Entries<Entity>().ToList())
        {
            string action;
            switch (entry.State)
            {
                case EntityState.Added:
                    entry.Entity.CreatedAt = now;
                    entry.Entity.CreatedBy = actor;
                    action = "Created";
                    break;
                case EntityState.Deleted:
                    // Soft delete: keep the row for audit and reconciliation.
                    entry.State = EntityState.Modified;
                    entry.Entity.IsDeleted = true;
                    entry.Entity.DeletedAt = now;
                    entry.Entity.DeletedBy = actor;
                    Touch(entry, now, actor);
                    action = "Deleted";
                    break;
                case EntityState.Modified:
                    Touch(entry, now, actor);
                    action = "Updated";
                    break;
                default:
                    continue;
            }

            audits.Add(new AuditEntry
            {
                OccurredAt = now,
                ActorObjectId = actor,
                Action = action,
                EntityType = entry.Metadata.ClrType.Name,
                EntityId = entry.Entity.Id,
                ChangedProperties = action == "Updated" ? ChangedPropertyNames(entry) : null,
                CorrelationId = currentUser.CorrelationId,
            });
        }

        AuditEntries.AddRange(audits);
    }

    private static void Touch(EntityEntry<Entity> entry, DateTimeOffset now, Guid? actor)
    {
        entry.Entity.UpdatedAt = now;
        entry.Entity.UpdatedBy = actor;
        entry.Entity.ConcurrencyStamp = Guid.NewGuid();
    }

    private static string ChangedPropertyNames(EntityEntry<Entity> entry)
    {
        string[] bookkeeping = [nameof(Entity.ConcurrencyStamp), nameof(Entity.UpdatedAt), nameof(Entity.UpdatedBy)];
        return string.Join(',', entry.Properties
            .Where(p => p.IsModified && !bookkeeping.Contains(p.Metadata.Name))
            .Select(p => p.Metadata.Name));
    }
}
