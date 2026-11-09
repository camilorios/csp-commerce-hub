using CspCommerce.Api.Domain;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Provisioning;
using CspCommerce.Api.Security;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

/// <summary>PROV-AUTO-01: the live-write safeguards shared by manual and automatic provisioning.</summary>
public sealed class ProvisioningGateTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    private static PartnerCenterOptions Options(PartnerCenterWriteMode mode = PartnerCenterWriteMode.Live, bool enabled = true,
        bool attested = true, bool auto = true, Guid? allowed = null) => new()
        {
            Enabled = enabled,
            Writes = new PartnerCenterWriteOptions
            {
                Mode = mode,
                TenantAllowlist = [(allowed ?? Tenant).ToString()],
                PartnerOnRecordAttestationAccepted = attested,
                AutoProvision = auto,
            },
        };

    [Fact]
    public void Live_AllowlistedAttested_IsAllowed_AndAutomatic()
    {
        Assert.Null(ProvisioningGate.CheckLive(Options(), Tenant));
        var readiness = ProvisioningGate.Readiness(Options(), Tenant);
        Assert.True(readiness.Automatic);
        Assert.Null(readiness.BlockedCode);
    }

    [Fact]
    public void EachMissingSafeguard_HasItsOwnCode()
    {
        Assert.Equal(ProvisioningErrorCodes.WriteDisabled, ProvisioningGate.CheckLive(Options(PartnerCenterWriteMode.Disabled), Tenant));
        Assert.Equal(ProvisioningErrorCodes.WriteDryRun, ProvisioningGate.CheckLive(Options(PartnerCenterWriteMode.DryRun), Tenant));
        Assert.Equal(ProvisioningErrorCodes.PartnerCenterDisabled, ProvisioningGate.CheckLive(Options(enabled: false), Tenant));
        Assert.Equal(ProvisioningErrorCodes.TenantNotLinked, ProvisioningGate.CheckLive(Options(), null));
        Assert.Equal(ProvisioningErrorCodes.TenantNotAllowed, ProvisioningGate.CheckLive(Options(allowed: Guid.NewGuid()), Tenant));
        Assert.Equal(ProvisioningErrorCodes.AttestationMissing, ProvisioningGate.CheckLive(Options(attested: false), Tenant));
    }

    [Fact]
    public void AutoProvisionOff_IsManualEvenWhenLiveIsAllowed()
    {
        var readiness = ProvisioningGate.Readiness(Options(auto: false), Tenant);
        Assert.True(readiness.LiveAllowed);
        Assert.False(readiness.Automatic);
        Assert.Equal(ProvisioningErrorCodes.AutoProvisionOff, readiness.BlockedCode);
    }

    [Fact]
    public void AutoProvision_IsOffByDefault() => Assert.False(new PartnerCenterWriteOptions().AutoProvision);

    // ---- PROV-AUTO-02: guards against re-provisioning ----

    private static readonly DateTimeOffset Activated = new(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);

    private static Order OrderPlacedAt(DateTimeOffset? submittedAt, DateTimeOffset? createdAt = null) =>
        new() { Number = "ORD-TEST", SubmittedAt = submittedAt, CreatedAt = createdAt ?? submittedAt ?? Activated };

    [Fact]
    public void AutoEligibility_OrderPlacedBeforeActivation_IsRefused()
    {
        var writes = Options().Writes;
        Assert.Equal(ProvisioningErrorCodes.AutoOrderPredatesActivation,
            ProvisioningGate.CheckAutoEligibility(OrderPlacedAt(Activated.AddSeconds(-1)), writes, Activated, Activated.AddMinutes(5)));
        Assert.Null(ProvisioningGate.CheckAutoEligibility(OrderPlacedAt(Activated), writes, Activated, Activated.AddMinutes(5)));
    }

    [Fact]
    public void AutoEligibility_OrderOlderThanTheWindow_IsRefused_TheBoundaryIsAllowed()
    {
        var writes = Options().Writes;
        Assert.Equal(24, writes.AutoProvisionMaxOrderAgeHours);
        var placed = Activated.AddHours(1);
        Assert.Null(ProvisioningGate.CheckAutoEligibility(OrderPlacedAt(placed), writes, Activated, placed.AddHours(24)));
        Assert.Equal(ProvisioningErrorCodes.AutoOrderTooOld,
            ProvisioningGate.CheckAutoEligibility(OrderPlacedAt(placed), writes, Activated, placed.AddHours(24).AddSeconds(1)));
        writes.AutoProvisionMaxOrderAgeHours = 48;
        Assert.Null(ProvisioningGate.CheckAutoEligibility(OrderPlacedAt(placed), writes, Activated, placed.AddHours(30)));
    }

    [Fact]
    public void AutoEligibility_UsesTheSubmission_OrTheCreationWhenNeverSubmitted()
    {
        var writes = Options().Writes;
        // An old cart submitted after the activation is a new request.
        Assert.Null(ProvisioningGate.CheckAutoEligibility(OrderPlacedAt(Activated.AddHours(1), Activated.AddDays(-5)), writes, Activated, Activated.AddHours(2)));
        Assert.Equal(ProvisioningErrorCodes.AutoOrderPredatesActivation,
            ProvisioningGate.CheckAutoEligibility(OrderPlacedAt(null, Activated.AddDays(-1)), writes, Activated, Activated.AddHours(2)));
    }

    [Fact]
    public void Readiness_ReportsTheAutoBlock_OnlyWhenTheFlagIsOn()
    {
        var on = ProvisioningGate.Readiness(Options(), Tenant, ProvisioningErrorCodes.AutoOrderTooOld);
        Assert.True(on.LiveAllowed);
        Assert.False(on.Automatic);
        Assert.Equal(ProvisioningErrorCodes.AutoOrderTooOld, on.BlockedCode);
        Assert.Equal(ProvisioningErrorCodes.AutoProvisionOff,
            ProvisioningGate.Readiness(Options(auto: false), Tenant, ProvisioningErrorCodes.AutoOrderTooOld).BlockedCode);
        // A missing safeguard wins over the order's own block.
        Assert.Equal(ProvisioningErrorCodes.TenantNotAllowed,
            ProvisioningGate.Readiness(Options(allowed: Guid.NewGuid()), Tenant, ProvisioningErrorCodes.AutoOrderTooOld).BlockedCode);
    }

    [Fact]
    public void LineIdempotencyKey_IsStablePerLine_AndDiffersBetweenLines()
    {
        var line = Guid.NewGuid();
        Assert.Equal(ProvisioningGate.LineIdempotencyKey(line), ProvisioningGate.LineIdempotencyKey(line));
        Assert.NotEqual(ProvisioningGate.LineIdempotencyKey(line), ProvisioningGate.LineIdempotencyKey(Guid.NewGuid()));
        Assert.NotEqual(Guid.Empty, ProvisioningGate.LineIdempotencyKey(line));
    }

    private static (SqliteConnection, AppDbContext) InMemoryDb()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options, new SystemActor(), TimeProvider.System);
        db.Database.EnsureCreated();
        return (connection, db);
    }

    private static (Order Order, OrderLine Line) OrderWithPurchase()
    {
        var line = new OrderLine { Kind = OrderLineKind.NewSubscription, CatalogItemId = Guid.NewGuid(), Quantity = 1 };
        return (new Order { Number = "ORD-TEST", Status = OrderStatus.Approved, Lines = [line] }, line);
    }

    private static ProvisioningOperation Previous(OrderLine line, ProvisioningStatus status, string? cartId = null, Guid? key = null) => new()
    {
        OrderLineId = line.Id,
        Kind = OrderLineKind.NewSubscription,
        Mode = ProvisioningMode.Live,
        Status = status,
        CartId = cartId,
        IdempotencyKey = key,
    };

    [Theory]
    [InlineData(ProvisioningStatus.Succeeded)]
    [InlineData(ProvisioningStatus.Accepted)]
    [InlineData(ProvisioningStatus.NeedsReconciliation)]
    public void Stage_NeverAddsALivePurchase_ForALineThatSucceededOrAwaitsReconciliation(ProvisioningStatus status)
    {
        var (connection, db) = InMemoryDb();
        using (connection)
        using (db)
        {
            var (order, line) = OrderWithPurchase();
            Assert.Equal((0, 0), ProvisioningGate.Stage(db, order, [Previous(line, status)], ProvisioningMode.Live, Guid.NewGuid(), Guid.NewGuid()));
            Assert.Empty(db.ChangeTracker.Entries<ProvisioningOperation>());
        }
    }

    [Fact]
    public void Stage_RetryOfAFailedPurchase_KeepsTheCartAndTheLineKey()
    {
        var (connection, db) = InMemoryDb();
        using (connection)
        using (db)
        {
            var (order, line) = OrderWithPurchase();
            var key = Guid.NewGuid();
            Assert.Equal((1, 0), ProvisioningGate.Stage(db, order, [Previous(line, ProvisioningStatus.Failed, "cart-1", key)], ProvisioningMode.Live, Guid.NewGuid(), Guid.NewGuid()));
            var added = db.ChangeTracker.Entries<ProvisioningOperation>().Single().Entity;
            Assert.Equal("cart-1", added.CartId);
            Assert.Equal(key, added.IdempotencyKey);
        }
    }

    [Fact]
    public void Stage_FirstLivePurchase_UsesTheLineKey_DryRunsHaveNone()
    {
        var (connection, db) = InMemoryDb();
        using (connection)
        using (db)
        {
            var (order, line) = OrderWithPurchase();
            ProvisioningGate.Stage(db, order, [], ProvisioningMode.Live, Guid.NewGuid(), Guid.NewGuid());
            ProvisioningGate.Stage(db, order, [], ProvisioningMode.DryRun, Guid.NewGuid(), Guid.NewGuid());
            var ops = db.ChangeTracker.Entries<ProvisioningOperation>().Select(e => e.Entity).ToList();
            Assert.Equal(ProvisioningGate.LineIdempotencyKey(line.Id), ops.Single(o => o.Mode == ProvisioningMode.Live).IdempotencyKey);
            Assert.Null(ops.Single(o => o.Mode == ProvisioningMode.DryRun).IdempotencyKey);
        }
    }

    [Fact]
    public void AutoProvisionWindow_DefaultsTo24Hours_AndHasNoActivationOverride()
    {
        var writes = new PartnerCenterWriteOptions();
        Assert.Equal(24, writes.AutoProvisionMaxOrderAgeHours);
        Assert.Null(writes.AutoProvisionEnabledAt);
    }

    [Fact]
    public async Task Activation_IsRecordedOnce_ForgottenWhenOff_AndTheConfiguredTimeWins()
    {
        var (connection, db) = InMemoryDb();
        using (connection)
        await using (db)
        {
            var writes = new PartnerCenterWriteOptions { AutoProvision = true };
            await AutoProvisionActivation.SyncAsync(db, writes, Activated, CancellationToken.None);
            await AutoProvisionActivation.SyncAsync(db, writes, Activated.AddHours(3), CancellationToken.None);
            Assert.Equal(Activated, await AutoProvisionActivation.CutoffAsync(db, writes, Activated.AddHours(5), CancellationToken.None));

            writes.AutoProvisionEnabledAt = Activated.AddDays(-1);
            Assert.Equal(Activated.AddDays(-1), await AutoProvisionActivation.CutoffAsync(db, writes, Activated.AddHours(5), CancellationToken.None));

            await AutoProvisionActivation.SyncAsync(db, new PartnerCenterWriteOptions { AutoProvision = false }, Activated.AddHours(6), CancellationToken.None);
            Assert.Null(await AutoProvisionActivation.PeekAsync(db, new PartnerCenterWriteOptions(), CancellationToken.None));
            // Re-enabled: a new cutoff, recorded by the first approval when the start-up record is missing.
            Assert.Equal(Activated.AddHours(7), await AutoProvisionActivation.CutoffAsync(db, new PartnerCenterWriteOptions { AutoProvision = true }, Activated.AddHours(7), CancellationToken.None));
        }
    }
}
