using CspCommerce.Api.Domain;
using CspCommerce.Api.Operations;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

public sealed class EnterpriseReadinessTests : IDisposable
{
    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task StartupRecovery_ClosesInterruptedWork_Safely()
    {
        var org = await _factory.SeedOrganizationAsync("Recovery Org");
        var ids = await _factory.WithDbAsync(async db =>
        {
            var order = new Order { OrganizationId = org.Id, Number = "ORD-REC-1", Status = OrderStatus.Provisioning };
            var purchase = new OrderLine { Kind = OrderLineKind.NewSubscription, Quantity = 1 };
            var change = new OrderLine { Kind = OrderLineKind.QuantityChange, Quantity = 5 };
            order.Lines.AddRange([purchase, change]);
            db.Orders.Add(order);
            var category = new ProductCategory { Name = "C", Slug = "c" };
            var item = new CatalogItem { Sku = "S", Name = "N", Category = category };
            db.CatalogItems.Add(item);
            purchase.CatalogItemId = change.CatalogItemId = item.Id;
            var running = new SyncRun { Kind = SyncKind.Subscriptions, Status = SyncStatus.Running };
            var done = new SyncRun { Kind = SyncKind.Customers, Status = SyncStatus.Succeeded };
            var buy = new ProvisioningOperation { OrderId = order.Id, OrderLineId = purchase.Id, OrganizationId = org.Id, Kind = OrderLineKind.NewSubscription, Mode = ProvisioningMode.Live, Status = ProvisioningStatus.InProgress, CartId = "cart-1" };
            var patch = new ProvisioningOperation { OrderId = order.Id, OrderLineId = change.Id, OrganizationId = org.Id, Kind = OrderLineKind.QuantityChange, Mode = ProvisioningMode.Live, Status = ProvisioningStatus.InProgress };
            var invoice = new PartnerInvoice { InvoiceNumber = "G000REC01", IngestStatus = InvoiceIngestStatus.Ingesting };
            db.AddRange(running, done, buy, patch, invoice);
            await db.SaveChangesAsync();
            return (Order: order.Id, Running: running.Id, Done: done.Id, Buy: buy.Id, Patch: patch.Id, Invoice: invoice.Id);
        });

        var result = await _factory.WithDbAsync(db => StartupRecovery.RecoverAsync(db, TimeProvider.System, CancellationToken.None));
        var again = await _factory.WithDbAsync(db => StartupRecovery.RecoverAsync(db, TimeProvider.System, CancellationToken.None));

        Assert.Equal(new RecoveryResult(1, 1, 1, 1), result);
        Assert.Equal(new RecoveryResult(0, 0, 0, 0), again); // idempotent
        await _factory.WithDbAsync(async db =>
        {
            Assert.Equal(SyncStatus.Failed, (await db.SyncRuns.SingleAsync(r => r.Id == ids.Running)).Status);
            Assert.Equal(SyncStatus.Succeeded, (await db.SyncRuns.SingleAsync(r => r.Id == ids.Done)).Status);
            var buy = await db.ProvisioningOperations.SingleAsync(p => p.Id == ids.Buy);
            Assert.Equal((ProvisioningStatus.Failed, "cart-1"), (buy.Status, buy.CartId)); // retry resumes the same cart
            Assert.Equal(ProvisioningStatus.NeedsReconciliation, (await db.ProvisioningOperations.SingleAsync(p => p.Id == ids.Patch)).Status);
            Assert.Equal(OrderStatus.ProvisioningFailed, (await db.Orders.SingleAsync(o => o.Id == ids.Order)).Status);
            Assert.Equal(InvoiceIngestStatus.Failed, (await db.PartnerInvoices.SingleAsync(i => i.Id == ids.Invoice)).IngestStatus);
            return 0;
        });
    }

    [Fact]
    public async Task H01_Recovery_LeavesWorkOfLiveInstances_AndRecoversStoppedOnes()
    {
        var now = DateTimeOffset.UtcNow;
        var (alive, gone) = (Guid.NewGuid(), Guid.NewGuid());
        var ids = await _factory.WithDbAsync(async db =>
        {
            db.WorkerInstances.Add(new WorkerInstance { Id = alive, StartedAt = now, HeartbeatAt = now });
            db.WorkerInstances.Add(new WorkerInstance { Id = gone, StartedAt = now.AddHours(-1), HeartbeatAt = now.AddMinutes(-10) });
            // Another replica is importing this invoice right now; a second one was owned by a replica that died.
            var busy = new PartnerInvoice { InvoiceNumber = "G000LIVE1", IngestStatus = InvoiceIngestStatus.Ingesting, OwnerInstanceId = alive };
            var orphan = new PartnerInvoice { InvoiceNumber = "G000DEAD1", IngestStatus = InvoiceIngestStatus.Ingesting, OwnerInstanceId = gone };
            var running = new SyncRun { Kind = SyncKind.Customers, Status = SyncStatus.Running, OwnerInstanceId = alive };
            db.AddRange(busy, orphan, running);
            await db.SaveChangesAsync();
            return (Busy: busy.Id, Orphan: orphan.Id, Running: running.Id);
        });

        var result = await _factory.WithDbAsync(db => StartupRecovery.RecoverAsync(db, TimeProvider.System, CancellationToken.None, Guid.NewGuid()));

        Assert.Equal(new RecoveryResult(0, 0, 0, 1), result);
        await _factory.WithDbAsync(async db =>
        {
            Assert.Equal(InvoiceIngestStatus.Ingesting, (await db.PartnerInvoices.SingleAsync(i => i.Id == ids.Busy)).IngestStatus);
            Assert.Equal(InvoiceIngestStatus.Failed, (await db.PartnerInvoices.SingleAsync(i => i.Id == ids.Orphan)).IngestStatus);
            Assert.Equal(SyncStatus.Running, (await db.SyncRuns.SingleAsync(r => r.Id == ids.Running)).Status);
            return 0;
        });
    }

    [Fact]
    public async Task H01_Heartbeat_RegistersThisInstance()
    {
        var id = Guid.NewGuid();
        await _factory.WithDbAsync(async db => { await InstanceHeartbeatService.BeatAsync(db, id, TimeProvider.System, CancellationToken.None); return 0; });
        var row = await _factory.WithDbAsync(db => db.WorkerInstances.SingleAsync(i => i.Id == id));
        Assert.True(row.HeartbeatAt > DateTimeOffset.UtcNow.AddMinutes(-1));
    }

    [Fact]
    public async Task Api_SendsSecurityHeaders()
    {
        var response = await _factory.CreateClient().GetAsync("/health");

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Contains("default-src 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("max-age=", response.Headers.GetValues("Strict-Transport-Security").Single());
    }
}
