using System.Collections.Concurrent;
using CspCommerce.Api.Domain;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Security;

/// <summary>ACCESS-AUTO-03: what the live lookup decided about a tenant that signed in.</summary>
public enum CustomerTenantLookupResult
{
    /// <summary>Already an organization of the portal (snapshot, database or a recent lookup).</summary>
    Known,

    /// <summary>Partner Center knows the tenant as a customer: its organization was created just now.</summary>
    Onboarded,

    /// <summary>Partner Center answered 404 (not a customer of the partner), or the partner removed that organization.</summary>
    NotCustomer,

    /// <summary>Partner Center failed or did not answer in time: fail closed, never cached.</summary>
    Unavailable,

    /// <summary>
    /// Unknown tenant and the user is not a Global Administrator (no Global Administrator in <c>wids</c>): Partner Center is
    /// not asked and no organization is created; rejected with the access rule's reason (<c>NotGlobalAdmin</c> or
    /// <c>WidsMissing</c>). Never cached: a Global Administrator of the same tenant is still looked up.
    /// </summary>
    GlobalAdminRequired,
}

/// <summary>
/// ACCESS-AUTO-03: a customer tenant that is not an organization yet is looked up in Partner Center while it signs in
/// (<c>GET /v1/customers/{tid}</c>, read only), as camilorios/portal-soporte does in <c>OnTokenValidated</c>. When Partner
/// Center knows it, its organization is created on the fly (idempotent across requests and replicas, audited) and a sync of
/// its subscriptions is queued; a 404 rejects it (<c>TenantNotCustomer</c>) and a failure rejects it too
/// (<c>PartnerCenterUnavailable</c>, fail closed). Answers are cached for <see cref="CustomerAccessOptions.LiveTenantLookupCacheSeconds"/>
/// (positive and negative, never failures) and concurrent sign-ins of the same tenant share one lookup. Only a Global
/// Administrator of the customer (Global Administrator in <c>wids</c>) triggers the lookup and the creation: anyone else
/// of an unknown tenant is rejected before asking Partner Center (<see cref="CustomerTenantLookupResult.GlobalAdminRequired"/>). With
/// <c>PartnerCenter:Enabled=false</c> (or <see cref="CustomerAccessOptions.LiveTenantLookup"/> off) nothing is looked up:
/// only synced organizations are accepted, as before.
/// </summary>
public sealed class CustomerTenantOnboarding(
    CustomerTenantDirectory directory,
    IServiceScopeFactory scopes,
    IMemoryCache cache,
    IOptions<CustomerAccessOptions> options,
    IOptions<PartnerCenterOptions> partnerCenter,
    TimeProvider clock,
    ILogger<CustomerTenantOnboarding> logger)
{
    /// <summary>Audit action of an organization created by the live lookup.</summary>
    public const string AuditOnboarded = "OrganizationOnboarded";

    /// <summary>Audit reason of <see cref="AuditOnboarded"/> (fits <see cref="AuditEntry.ReasonMaxLength"/>).</summary>
    public const string AuditReason = "PartnerCenterLiveLookup";

    private readonly ConcurrentDictionary<Guid, Lazy<Task<CustomerTenantLookupResult>>> _inFlight = new();

    /// <summary>Whether a tenant that is not an organization yet may be looked up in Partner Center.</summary>
    public bool LiveLookupEnabled => partnerCenter.Value.Enabled && options.Value.LiveTenantLookup;

    public static string CacheKey(Guid tenantId) => $"cspch.tenant-lookup:{tenantId:N}";

    /// <summary>
    /// Decides whether <paramref name="tenantId"/> is a customer, creating its organization when Partner Center knows it.
    /// Partner Center is only asked (and the organization only created) when <paramref name="isGlobalAdmin"/>.
    /// </summary>
    public async Task<CustomerTenantLookupResult> ResolveAsync(Guid tenantId, bool isGlobalAdmin, Guid? userObjectId, string? correlationId, CancellationToken ct)
    {
        if (directory.IsCustomerTenant(tenantId))
        {
            return CustomerTenantLookupResult.Known;
        }
        if (!LiveLookupEnabled)
        {
            return CustomerTenantLookupResult.NotCustomer;
        }
        if (cache.TryGetValue(CacheKey(tenantId), out CustomerTenantLookupResult cached))
        {
            return cached;
        }
        if (!isGlobalAdmin)
        {
            // Only a Global Administrator of the customer brings its organization in: no Partner Center call, nothing created.
            logger.LogInformation("Live customer lookup of tenant {TenantId} skipped: the user is not a Global Administrator", tenantId);
            return CustomerTenantLookupResult.GlobalAdminRequired;
        }

        // One lookup per tenant at a time in this process: the second sign-in waits for the first one's answer. The shared
        // task does not follow any caller's cancellation (only its own timeout), so an aborted request does not fail the rest.
        var lookup = _inFlight.GetOrAdd(tenantId, id => new Lazy<Task<CustomerTenantLookupResult>>(
            () => LookupAsync(id, userObjectId, correlationId ?? Guid.NewGuid().ToString("N")), LazyThreadSafetyMode.ExecutionAndPublication));
        var task = lookup.Value;
        // Forget it once finished (whoever waits): later sign-ins read the cache, or look up again after a failure.
        _ = task.ContinueWith(_ => _inFlight.TryRemove(KeyValuePair.Create(tenantId, lookup)), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return await task.WaitAsync(ct);
    }

    private async Task<CustomerTenantLookupResult> LookupAsync(Guid tenantId, Guid? userObjectId, string correlationId)
    {
        try
        {
            var result = await LookupCoreAsync(tenantId, userObjectId, correlationId);
            var seconds = options.Value.LiveTenantLookupCacheSeconds;
            if (result != CustomerTenantLookupResult.Unavailable && seconds > 0)
            {
                // Onboarded is cached as Known: the organization exists from now on.
                cache.Set(CacheKey(tenantId), result == CustomerTenantLookupResult.NotCustomer ? result : CustomerTenantLookupResult.Known,
                    TimeSpan.FromSeconds(seconds));
            }
            return result;
        }
        catch (Exception ex)
        {
            // Database down or anything unexpected: fail closed, like a Partner Center failure.
            logger.LogError(ex, "Live customer lookup of tenant {TenantId} failed", tenantId);
            return CustomerTenantLookupResult.Unavailable;
        }
    }

    private async Task<CustomerTenantLookupResult> LookupCoreAsync(Guid tenantId, Guid? userObjectId, string correlationId)
    {
        using var scope = scopes.CreateScope();
        var dbOptions = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
        ICurrentUser actor = userObjectId is { } oid ? new CustomerAccessActor(oid, tenantId, correlationId) : new SystemActor(correlationId);
        await using var db = new AppDbContext(dbOptions, actor, clock);

        // 1) Another replica (or a sync) may have created it after this replica's snapshot.
        var existing = await FindAsync(db, tenantId);
        if (existing is not null)
        {
            return Existing(existing.Value, tenantId);
        }

        // 2) Partner Center, read only, with a short timeout of its own (a sign-in must not hang on throttling retries).
        PcCustomer? customer;
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(1, options.Value.LiveTenantLookupTimeoutSeconds))))
        {
            try
            {
                var client = scope.ServiceProvider.GetRequiredService<IPartnerCenterClient>();
                customer = await client.GetCustomerAsync(tenantId, correlationId, timeout.Token);
            }
            catch (PartnerCenterException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
            {
                logger.LogInformation("Live customer lookup: tenant {TenantId} is not a Partner Center customer (request {RequestId})", tenantId, ex.RequestId);
                return CustomerTenantLookupResult.NotCustomer;
            }
            catch (PartnerCenterException ex)
            {
                logger.LogWarning("Live customer lookup of tenant {TenantId} failed: HTTP {Status}{Code} (request {RequestId})",
                    tenantId, ex.StatusCode, ex.ErrorCode is { } c ? $" code {c}" : "", ex.RequestId);
                return CustomerTenantLookupResult.Unavailable;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or NotSupportedException)
            {
                logger.LogWarning("Live customer lookup of tenant {TenantId} failed: {Error}", tenantId,
                    timeout.IsCancellationRequested ? "timeout" : ex.GetType().Name);
                return CustomerTenantLookupResult.Unavailable;
            }
        }
        if (customer is null || !Guid.TryParse(customer.Id, out var customerId) || customerId != tenantId)
        {
            // An answer that is not this customer (or none at all) proves nothing: fail closed.
            logger.LogWarning("Live customer lookup of tenant {TenantId}: Partner Center answered without that customer", tenantId);
            return CustomerTenantLookupResult.Unavailable;
        }

        // 3) Create its organization, like the customer sync would.
        var org = NewOrganization(customer, tenantId);
        db.Organizations.Add(org);
        db.AuditEntries.Add(new AuditEntry
        {
            OccurredAt = clock.GetUtcNow(),
            ActorObjectId = userObjectId,
            Action = AuditOnboarded,
            EntityType = nameof(Organization),
            EntityId = org.Id,
            CorrelationId = correlationId,
            TenantId = tenantId,
            Reason = AuditReason,
        });
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex)
        {
            // Another replica (or a customer sync) created it first: unique PartnerCenterTenantId. Theirs stands.
            db.ChangeTracker.Clear();
            var winner = await FindAsync(db, tenantId);
            if (winner is null)
            {
                logger.LogError(ex, "Creating the organization of tenant {TenantId} failed", tenantId);
                return CustomerTenantLookupResult.Unavailable;
            }
            logger.LogInformation("Organization of tenant {TenantId} was created concurrently; using it", tenantId);
            return Existing(winner.Value, tenantId);
        }
        directory.Add(tenantId);
        logger.LogInformation("Customer tenant {TenantId} onboarded from Partner Center as organization {OrganizationId}", tenantId, org.Id);

        await QueueSubscriptionSyncAsync(scope.ServiceProvider, db, org.Id, tenantId, userObjectId);
        return CustomerTenantLookupResult.Onboarded;
    }

    private CustomerTenantLookupResult Existing((Guid Id, bool IsDeleted) org, Guid tenantId)
    {
        if (org.IsDeleted)
        {
            // The partner removed this customer's organization on purpose: it is not brought back by a sign-in.
            logger.LogWarning("Tenant {TenantId} signed in but its organization {OrganizationId} was deleted; rejected", tenantId, org.Id);
            return CustomerTenantLookupResult.NotCustomer;
        }
        directory.Add(tenantId);
        return CustomerTenantLookupResult.Known;
    }

    private static async Task<(Guid Id, bool IsDeleted)?> FindAsync(AppDbContext db, Guid tenantId)
    {
        var row = await db.Organizations.IgnoreQueryFilters().AsNoTracking()
            .Where(o => o.PartnerCenterTenantId == tenantId)
            .Select(o => new { o.Id, o.IsDeleted })
            .FirstOrDefaultAsync();
        return row is null ? null : (row.Id, row.IsDeleted);
    }

    private Organization NewOrganization(PcCustomer customer, Guid tenantId)
    {
        var name = customer.CompanyProfile?.CompanyName?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            name = customer.CompanyProfile?.Domain?.Trim();
        }
        if (string.IsNullOrEmpty(name))
        {
            name = tenantId.ToString();
        }
        var org = new Organization
        {
            Name = name.Length > Organization.NameMaxLength ? name[..Organization.NameMaxLength] : name,
            CountryCode = partnerCenter.Value.DefaultCountryCode.ToUpperInvariant(),
            PartnerCenterTenantId = tenantId,
        };
        if (customer.Tags is { } tags)
        {
            // PLAN-TAGS-01: as the customer sync stores them; the next customer sync reconciles the plan.
            org.PartnerCenterTags = Marketplace.PlanTagParser.Join(tags);
            org.PartnerCenterTagsChangedAt = clock.GetUtcNow();
        }
        return org;
    }

    /// <summary>
    /// The normal subscription sync of the new organization (read only), as the customer's «Actualizar» queues it. Best
    /// effort: the periodic sync or the customer's «Actualizar» does it later if this fails or is not allowed.
    /// </summary>
    private async Task QueueSubscriptionSyncAsync(IServiceProvider services, AppDbContext db, Guid organizationId, Guid tenantId, Guid? userObjectId)
    {
        var o = partnerCenter.Value;
        if (o.SubscriptionSyncTenantIds is { Length: > 0 } allow && !allow.Any(t => Guid.TryParse(t, out var g) && g == tenantId))
        {
            return;
        }
        try
        {
            var run = new SyncRun
            {
                Kind = SyncKind.Subscriptions,
                Status = SyncStatus.Pending,
                Trigger = SyncTrigger.FirstSignIn,
                Scope = organizationId.ToString(),
                OrganizationId = organizationId,
                RequestedBy = userObjectId,
                OwnerInstanceId = services.GetRequiredService<Operations.AppInstance>().Id,
            };
            db.SyncRuns.Add(run);
            await db.SaveChangesAsync();
            await services.GetRequiredService<SyncQueue>().EnqueueAsync(run.Id, CancellationToken.None);
        }
        catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Could not queue the first subscription sync of organization {OrganizationId}", organizationId);
        }
    }
}
