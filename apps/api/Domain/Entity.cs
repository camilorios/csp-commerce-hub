namespace CspCommerce.Api.Domain;

/// <summary>Base for persisted aggregates: audit fields, soft deletion and an optimistic concurrency token.</summary>
public abstract class Entity
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Regenerated on every update; clients echo it back to detect lost updates.</summary>
    public Guid ConcurrencyStamp { get; set; } = Guid.NewGuid();

    public DateTimeOffset CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }

    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }
}
