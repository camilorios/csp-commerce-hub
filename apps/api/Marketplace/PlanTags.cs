using System.Text.RegularExpressions;
using CspCommerce.Api.Domain;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Provisioning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Marketplace;

/// <summary>PLAN-TAGS-01: the level of a managed-services plan as a customer tag names it.</summary>
public enum PlanTagLevel
{
    Business = 1,
    Enterprise = 2,
    VIP = 3,
}

/// <summary>PLAN-TAGS-01: one plan tag of a customer in Partner Center, «M365 = Enterprise» or «Azure = Business».</summary>
public sealed record PlanTag(ManagedServiceLine Line, PlanTagLevel Level)
{
    /// <summary>The technology as the tag writes it.</summary>
    public static string Technology(ManagedServiceLine line) => line == ManagedServiceLine.Azure ? "Azure" : "M365";

    /// <summary>The canonical text the Hub writes or asks the operator to assign.</summary>
    public string Text => $"{Technology(Line)} = {Level}";
}

/// <summary>
/// PLAN-TAGS-01: the customer's tags read as plans. <see cref="Plans"/> has, per technology, the tag that counts (the highest
/// level when there are several); <see cref="Conflicts"/> lists, per technology with more than one level, every level found.
/// </summary>
public sealed record ParsedPlanTags(IReadOnlyDictionary<ManagedServiceLine, PlanTag> Plans, IReadOnlyDictionary<ManagedServiceLine, IReadOnlyList<PlanTag>> Conflicts);

/// <summary>
/// PLAN-TAGS-01: the only accepted format is «&lt;Tecnología&gt; = &lt;Plan&gt;» with Tecnología M365 or Azure and Plan Business,
/// Enterprise or VIP, tolerating spaces and letter case («m365=enterprise», « Azure  =  VIP »). Any other tag, including the
/// old «Plan-*» of portal-soporte, is ignored: it neither creates nor ends a plan.
/// </summary>
public static partial class PlanTagParser
{
    [GeneratedRegex(@"^\s*(?<tech>m365|azure)\s*=\s*(?<plan>business|enterprise|vip)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static PlanTag? Parse(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }
        var m = Pattern().Match(tag);
        if (!m.Success)
        {
            return null;
        }
        var line = m.Groups["tech"].Value.Equals("azure", StringComparison.OrdinalIgnoreCase) ? ManagedServiceLine.Azure : ManagedServiceLine.Microsoft365;
        var level = m.Groups["plan"].Value.ToUpperInvariant() switch
        {
            "BUSINESS" => PlanTagLevel.Business,
            "ENTERPRISE" => PlanTagLevel.Enterprise,
            _ => PlanTagLevel.VIP,
        };
        return new PlanTag(line, level);
    }

    public static ParsedPlanTags ParseAll(IEnumerable<string> tags)
    {
        var found = tags.Select(Parse).OfType<PlanTag>().Distinct().ToList();
        var plans = new Dictionary<ManagedServiceLine, PlanTag>();
        var conflicts = new Dictionary<ManagedServiceLine, IReadOnlyList<PlanTag>>();
        foreach (var group in found.GroupBy(t => t.Line))
        {
            var levels = group.OrderByDescending(t => t.Level).ToList();
            plans[group.Key] = levels[0];
            if (levels.Count > 1)
            {
                conflicts[group.Key] = levels;
            }
        }
        return new ParsedPlanTags(plans, conflicts);
    }

    /// <summary>The stored form (one tag per line) back to a list; null stays null (tags unknown).</summary>
    public static List<string>? Split(string? stored) =>
        stored is null ? null : stored.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    public static string Join(IEnumerable<string> tags) =>
        string.Join('\n', tags.Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.Ordinal));

    /// <summary>The level of a plan in the Hub, from its SKU (catalog templates) or, for older plans, its name.</summary>
    public static PlanTagLevel? LevelOf(ManagedPlanEnrollment e)
    {
        var template = ManagedServicePlans.Templates.FirstOrDefault(t => string.Equals(t.Sku, e.Sku, StringComparison.OrdinalIgnoreCase));
        var name = template?.Name ?? e.PlanName;
        foreach (var level in new[] { PlanTagLevel.VIP, PlanTagLevel.Enterprise, PlanTagLevel.Business })
        {
            if (name.Contains(level.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                return level;
            }
        }
        return null;
    }

    /// <summary>
    /// The tags to write so the customer has <paramref name="tag"/>: the current ones without any other plan tag of the same
    /// technology, plus the new one. Every other tag (of the other technology, «Plan-*», the partner's own) is kept as is.
    /// </summary>
    public static List<string> Replace(IReadOnlyList<string> current, PlanTag tag)
    {
        var kept = current.Where(t => Parse(t) is not { } p || p.Line != tag.Line).ToList();
        kept.Add(tag.Text);
        return kept;
    }

    /// <summary>The current tags without any plan tag of <paramref name="line"/>.</summary>
    public static List<string> Remove(IReadOnlyList<string> current, ManagedServiceLine line) =>
        current.Where(t => Parse(t) is not { } p || p.Line != line).ToList();
}

/// <summary>PLAN-TAGS-01: the result of writing the customer's tags in Partner Center.</summary>
public sealed record CustomerTagWriteResult(bool Written, string? Error = null);

/// <summary>
/// PLAN-TAGS-01: writes a customer's tags in Partner Center. Only called after <see cref="ProvisioningWriteGuard.CheckCustomerTags"/>
/// allows it (flag <c>PartnerCenter:Writes:CustomerTags</c>, Live mode, allowlisted tenant, only plan tags of one technology change).
/// </summary>
public interface ICustomerTagWriter
{
    Task<CustomerTagWriteResult> ReplaceTagsAsync(Guid customerTenantId, IReadOnlyList<string> tags, string correlationId, CancellationToken ct);
}

/// <summary>
/// PLAN-TAGS-01: the default writer. Microsoft Learn documents the customer's <c>tags</c> as a read property of the Customer
/// resource (https://learn.microsoft.com/en-us/partner-center/developer/customer-resources) and tag management only in the
/// Partner Center UI (https://learn.microsoft.com/en-us/partner-center/customers/manage-customers-with-tags); the REST
/// reference of customer accounts (https://learn.microsoft.com/en-us/rest/api/partner-center/manage-customer-accounts) has no
/// operation that writes them. The Hub does not call undocumented endpoints, so this writer never sends anything and the
/// operator gets the console task «Asignar etiqueta … en Partner Center» instead.
/// </summary>
public sealed class UndocumentedCustomerTagWriter : ICustomerTagWriter
{
    public const string NoDocumentedApi = "Partner Center no documenta una API para escribir etiquetas del cliente; se asigna a mano.";

    public Task<CustomerTagWriteResult> ReplaceTagsAsync(Guid customerTenantId, IReadOnlyList<string> tags, string correlationId, CancellationToken ct) =>
        Task.FromResult(new CustomerTagWriteResult(false, NoDocumentedApi));
}

/// <summary>PLAN-TAGS-01: what a reconciliation of the customers' tags did.</summary>
public sealed record PlanTagReconcileCounts(int Customers, int Created, int Ended, int Notices);

/// <summary>
/// PLAN-TAGS-01: the plan of a customer is the Hub's enrollment plus its tags in Partner Center, in both directions.
/// <list type="bullet">
/// <item>(a) A self-service plan that becomes active writes its tag (replacing the other level of the same technology) when
/// <c>PartnerCenter:Writes:CustomerTags</c> and the write guard allow it; otherwise the console gets «Asignar etiqueta …».</item>
/// <item>(b) A tag without a plan in the Hub creates one with origin PartnerCenterTag, pending the partner's confirmation (never charged before).</item>
/// <item>(c) A tag that was seen on a plan and disappears ends the plan per the current EndMode (D1), logged in
/// <c>subscription_change_log</c> with a console notice.</item>
/// <item>Two levels of one technology: the higher one counts, with a console notice.</item>
/// </list>
/// A technology with an open «Asignar»/«Quitar» task, or a plan still reserved by an order in progress, is left alone until it is resolved.
/// </summary>
public sealed class PlanTagService(
    ICustomerTagWriter writer,
    IOptions<PartnerCenterOptions> partnerCenter,
    IOptions<ManagedServicesOptions> managedServices,
    TimeProvider clock,
    ILogger<PlanTagService> logger,
    IPartnerCenterWriteAllowlist allowlist)
{
    public const string ManualTaskCode = "customer-tag-manual-task";
    public const string WrittenCode = "customer-tag-written";
    public const string DetectedCode = "customer-tag-detected";

    private static readonly ManagedServiceLine[] Lines = [ManagedServiceLine.Microsoft365, ManagedServiceLine.Azure];

    /// <summary>Every customer whose tags the last customer sync read (<see cref="Organization.PartnerCenterTags"/> not null).</summary>
    public async Task<PlanTagReconcileCounts> ReconcileAllAsync(AppDbContext db, string correlationId, CancellationToken ct)
    {
        var ids = await db.Organizations.AsNoTracking().Where(o => o.PartnerCenterTags != null).Select(o => o.Id).ToListAsync(ct);
        int created = 0, ended = 0, notices = 0;
        foreach (var id in ids)
        {
            var c = await ReconcileAsync(db, id, correlationId, ct);
            created += c.Created;
            ended += c.Ended;
            notices += c.Notices;
        }
        return new PlanTagReconcileCounts(ids.Count, created, ended, notices);
    }

    /// <summary>Reconciles one customer's plans with its tags. Idempotent: a second run with the same tags changes nothing.</summary>
    public async Task<PlanTagReconcileCounts> ReconcileAsync(AppDbContext db, Guid organizationId, string correlationId, CancellationToken ct)
    {
        var org = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == organizationId, ct);
        var tags = PlanTagParser.Split(org?.PartnerCenterTags);
        if (org is null || tags is null)
        {
            return new(0, 0, 0, 0);
        }
        var now = clock.GetUtcNow();
        var parsed = PlanTagParser.ParseAll(tags);
        var open = await db.PlanTagTasks.Where(t => t.OrganizationId == organizationId && t.Status == PlanTagTaskStatus.Open).ToListAsync(ct);
        int created = 0, ended = 0, notices = 0;
        var wanted = new HashSet<string>(StringComparer.Ordinal);

        foreach (var line in Lines)
        {
            parsed.Plans.TryGetValue(line, out var tag);
            if (parsed.Conflicts.TryGetValue(line, out var levels))
            {
                var key = $"{PlanTagTaskKind.TierConflict}:{line}:{string.Join('|', levels.Select(l => l.Level))}";
                wanted.Add(key);
                notices += Notice(db, open, organizationId, PlanTagTaskKind.TierConflict, line, tag!.Text, key, null,
                    $"El cliente tiene varias etiquetas de {ManagedServicePlans.LineName(line)} ({string.Join(", ", levels.Select(l => $"«{l.Text}»"))}). " +
                    $"Se toma la de mayor nivel, «{tag.Text}»; quita las demás en Partner Center.", now);
            }

            // An operator change of this technology in progress: resolved when the tags show it, until then the line is left alone.
            foreach (var task in open.Where(t => t.ServiceLine == line && t.Kind is PlanTagTaskKind.AssignTag or PlanTagTaskKind.RemoveTag).ToList())
            {
                var done = task.Kind == PlanTagTaskKind.AssignTag
                    ? tag is not null && string.Equals(tag.Text, PlanTagParser.Parse(task.Tag)?.Text, StringComparison.Ordinal) && !parsed.Conflicts.ContainsKey(line)
                    : tag is null || !string.Equals(tag.Text, PlanTagParser.Parse(task.Tag)?.Text, StringComparison.Ordinal);
                if (done)
                {
                    Complete(task, null, now);
                    open.Remove(task);
                }
            }
            if (open.Any(t => t.ServiceLine == line && t.Kind is PlanTagTaskKind.AssignTag or PlanTagTaskKind.RemoveTag))
            {
                continue;
            }

            var current = (await db.ManagedPlanEnrollments
                    .Where(e => e.OrganizationId == organizationId && e.ServiceLine == line && e.EndsAt == null &&
                                e.Status != ManagedPlanEnrollmentStatus.Ended)
                    .ToListAsync(ct))
                .OrderByDescending(e => e.StartsAt).FirstOrDefault();
            if (current?.Status == ManagedPlanEnrollmentStatus.Requested)
            {
                continue; // a purchase in progress decides; its activation writes (or asks for) the tag
            }

            if (tag is not null && current is null)
            {
                var e = await CreateFromTagAsync(db, org, tag, now, ct);
                if (e is null)
                {
                    var key = $"{PlanTagTaskKind.PlanMismatch}:{line}:{tag.Text}:catalog";
                    wanted.Add(key);
                    notices += Notice(db, open, organizationId, PlanTagTaskKind.PlanMismatch, line, tag.Text, key, null,
                        $"La etiqueta «{tag.Text}» no tiene un plan publicado en el catálogo del Hub: no se creó la inscripción.", now);
                    continue;
                }
                created++;
                Log(db, org, ChangeAction.PlanTagAdded, e.PlanName, null, tag.Text, ChangeResult.Detected, DetectedCode,
                    $"Etiqueta «{tag.Text}» en Partner Center sin plan en el Hub: plan creado pendiente de confirmación del partner.", correlationId, now);
                notices += Notice(db, open, organizationId, PlanTagTaskKind.EnrollmentCreated, line, tag.Text,
                    $"{PlanTagTaskKind.EnrollmentCreated}:{line}:{tag.Text}:{e.Id:N}", e.Id,
                    $"Se creó el plan {e.PlanName} de {ManagedServicePlans.LineName(line)} desde la etiqueta «{tag.Text}». " +
                    "No se cobra hasta que lo confirmes en «Planes de servicios administrados».", now);
                continue;
            }

            if (tag is not null && current is not null)
            {
                var level = PlanTagParser.LevelOf(current);
                if (level == tag.Level)
                {
                    current.TagSeenAt ??= now;
                    continue;
                }
                if (current.Origin == ManagedPlanEnrollmentOrigin.PartnerCenterTag && current.Status == ManagedPlanEnrollmentStatus.PendingConfirmation)
                {
                    // The tag of a plan the partner has not confirmed changed level: the unconfirmed plan follows it.
                    var previous = current.PlanName;
                    EndUnconfirmed(current, $"La etiqueta cambió a «{tag.Text}» en Partner Center.", now);
                    await db.SaveChangesAsync(ct);
                    var replacement = await CreateFromTagAsync(db, org, tag, now, ct);
                    ended++;
                    Log(db, org, ChangeAction.PlanTagRemoved, previous, level is { } l ? new PlanTag(line, l).Text : null, tag.Text, ChangeResult.Detected,
                        DetectedCode, $"La etiqueta del plan sin confirmar cambió a «{tag.Text}».", correlationId, now);
                    if (replacement is not null)
                    {
                        created++;
                        Log(db, org, ChangeAction.PlanTagAdded, replacement.PlanName, null, tag.Text, ChangeResult.Detected, DetectedCode,
                            $"Plan creado desde la etiqueta «{tag.Text}», pendiente de confirmación del partner.", correlationId, now);
                    }
                    continue;
                }
                var mismatch = $"{PlanTagTaskKind.PlanMismatch}:{line}:{tag.Text}";
                wanted.Add(mismatch);
                notices += Notice(db, open, organizationId, PlanTagTaskKind.PlanMismatch, line, tag.Text, mismatch, current.Id,
                    $"El plan de {ManagedServicePlans.LineName(line)} en el Hub es {current.PlanName} y la etiqueta en Partner Center dice «{tag.Text}». " +
                    "El Hub no cambia un plan confirmado por una etiqueta: finaliza el plan o corrige la etiqueta.", now);
                continue;
            }

            if (tag is null && current is not null && current.TagSeenAt is not null)
            {
                // (c) The tag was on this plan and was removed in Partner Center: the plan ends per D1.
                var removed = PlanTagParser.LevelOf(current) is { } lv ? new PlanTag(line, lv).Text : current.PlanName;
                var reason = $"Etiqueta «{removed}» eliminada en Partner Center.";
                if (current.Status == ManagedPlanEnrollmentStatus.Active)
                {
                    current.EndsAt = managedServices.Value.EndMode == ManagedPlanEndMode.EndOfCurrentMonth
                        ? ManagedPlanEnrollments.EndOfMonth(now)
                        : ManagedPlanEnrollments.EndOfDay(DateOnly.FromDateTime(now.UtcDateTime));
                    current.EndedAt = now;
                    current.EndReason = reason;
                }
                else
                {
                    EndUnconfirmed(current, reason, now);
                }
                ended++;
                Log(db, org, ChangeAction.PlanTagRemoved, current.PlanName, removed, null, ChangeResult.Detected, DetectedCode,
                    current.Status == ManagedPlanEnrollmentStatus.Active
                        ? $"{reason} El plan se cobra hasta {current.EndsAt:yyyy-MM-dd} (UTC) y termina."
                        : $"{reason} El plan no estaba confirmado y termina sin cobro.", correlationId, now);
                notices += Notice(db, open, organizationId, PlanTagTaskKind.EnrollmentEnded, line, removed,
                    $"{PlanTagTaskKind.EnrollmentEnded}:{line}:{current.Id:N}", current.Id,
                    $"Se finalizó el plan {current.PlanName} de {ManagedServicePlans.LineName(line)} porque la etiqueta «{removed}» ya no está en Partner Center" +
                    (current.Status == ManagedPlanEnrollmentStatus.Active ? $" (se cobra hasta {current.EndsAt:yyyy-MM-dd})." : "."), now);
            }
        }

        // Conflicts and mismatches that no longer hold are resolved by this sync.
        foreach (var stale in open.Where(t => t.Kind is PlanTagTaskKind.TierConflict or PlanTagTaskKind.PlanMismatch && !wanted.Contains(t.DedupKey)))
        {
            Complete(stale, null, now);
        }
        await db.SaveChangesAsync(ct);
        return new(1, created, ended, notices);
    }

    /// <summary>
    /// (a) After a self-service plan becomes active: write its tag in Partner Center when every safeguard allows it, else
    /// leave «Asignar etiqueta … en Partner Center» in the console. Never fails the provisioning: errors become the task.
    /// </summary>
    public async Task OnPlanActivatedAsync(AppDbContext db, Guid orderLineId, string correlationId, CancellationToken ct)
    {
        try
        {
            var e = await db.ManagedPlanEnrollments.FirstOrDefaultAsync(x => x.SourceOrderLineId == orderLineId, ct);
            if (e is null || e.Status != ManagedPlanEnrollmentStatus.Active || PlanTagParser.LevelOf(e) is not { } level)
            {
                return;
            }
            var org = await db.Organizations.FirstAsync(o => o.Id == e.OrganizationId, ct);
            var tag = new PlanTag(e.ServiceLine, level);
            var current = PlanTagParser.Split(org.PartnerCenterTags);
            var parsed = current is null ? null : PlanTagParser.ParseAll(current);
            if (parsed is not null && parsed.Plans.TryGetValue(e.ServiceLine, out var have) && have == tag && !parsed.Conflicts.ContainsKey(e.ServiceLine))
            {
                e.TagSeenAt ??= clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
                return;
            }
            var replaces = parsed is not null && parsed.Plans.TryGetValue(e.ServiceLine, out var old) ? old.Text : null;
            await WriteOrAskAsync(db, org, e, tag, PlanTagParser.Replace(current ?? [], tag), current, replaces, PlanTagKindForWrite.Assign, correlationId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Could not record the plan tag of order line {OrderLineId}", orderLineId);
        }
    }

    /// <summary>
    /// After the partner ends a plan in the console: its tag, if still on the customer, must go too (otherwise the next sync
    /// would create the plan again). Written when allowed, else «Quitar etiqueta … en Partner Center». Tracked changes; saves.
    /// </summary>
    public async Task OnPlanEndedAsync(AppDbContext db, ManagedPlanEnrollment e, string correlationId, CancellationToken ct)
    {
        try
        {
            var org = await db.Organizations.FirstAsync(o => o.Id == e.OrganizationId, ct);
            var current = PlanTagParser.Split(org.PartnerCenterTags);
            if (current is null || !PlanTagParser.ParseAll(current).Plans.TryGetValue(e.ServiceLine, out var tag))
            {
                return;
            }
            await WriteOrAskAsync(db, org, e, tag, PlanTagParser.Remove(current, e.ServiceLine), current, null, PlanTagKindForWrite.Remove, correlationId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Could not record the tag removal of plan {EnrollmentId}", e.Id);
        }
    }

    private enum PlanTagKindForWrite
    {
        Assign,
        Remove,
    }

    private async Task WriteOrAskAsync(
        AppDbContext db, Organization org, ManagedPlanEnrollment e, PlanTag tag, List<string> desired, List<string>? current, string? replaces,
        PlanTagKindForWrite kind, string correlationId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var source = kind == PlanTagKindForWrite.Assign ? ChangeSource.AutoProvisioning : ChangeSource.AdminConsole;
        var action = kind == PlanTagKindForWrite.Assign ? ChangeAction.PlanTagAdded : ChangeAction.PlanTagRemoved;
        // PROV-AUTO-03: the same effective allowlist as every other live write (asked only when tags may be written at all).
        var writes = partnerCenter.Value.Writes;
        var tenantAllowed = writes.CustomerTags && writes.Mode == PartnerCenterWriteMode.Live && org.PartnerCenterTenantId is { } tagTenant &&
                            await allowlist.IsAllowedAsync(tagTenant, ct);
        var refused = ProvisioningWriteGuard.CheckCustomerTags(writes, org.PartnerCenterTenantId, tenantAllowed, current, desired, tag.Line);
        if (refused is null)
        {
            var result = await writer.ReplaceTagsAsync(org.PartnerCenterTenantId!.Value, desired, correlationId, ct);
            if (result.Written)
            {
                org.PartnerCenterTags = PlanTagParser.Join(desired);
                org.PartnerCenterTagsChangedAt = now;
                if (kind == PlanTagKindForWrite.Assign)
                {
                    e.TagSeenAt = now;
                }
                Log(db, org, action, e.PlanName, kind == PlanTagKindForWrite.Assign ? replaces : tag.Text, kind == PlanTagKindForWrite.Assign ? tag.Text : null,
                    ChangeResult.Sent, WrittenCode, kind == PlanTagKindForWrite.Assign
                        ? $"Etiqueta «{tag.Text}» escrita en Partner Center{(replaces is null ? "" : $" en lugar de «{replaces}»")}."
                        : $"Etiqueta «{tag.Text}» quitada en Partner Center.", correlationId, now, source);
                await db.SaveChangesAsync(ct);
                return;
            }
            refused = result.Error ?? "La escritura de etiquetas no se completó.";
        }

        var open = await db.PlanTagTasks.Where(t => t.OrganizationId == org.Id && t.Status == PlanTagTaskStatus.Open).ToListAsync(ct);
        // A newer change of the same technology supersedes the previous pending one.
        foreach (var stale in open.Where(t => t.ServiceLine == tag.Line && t.Kind is PlanTagTaskKind.AssignTag or PlanTagTaskKind.RemoveTag))
        {
            Complete(stale, null, now);
        }
        var taskKind = kind == PlanTagKindForWrite.Assign ? PlanTagTaskKind.AssignTag : PlanTagTaskKind.RemoveTag;
        var detail = kind == PlanTagKindForWrite.Assign
            ? $"Asignar etiqueta «{tag.Text}» en Partner Center{(replaces is null ? "" : $" y quitar «{replaces}»")}: el plan {e.PlanName} quedó activo en el Hub."
            : $"Quitar etiqueta «{tag.Text}» en Partner Center: el plan {e.PlanName} se finalizó en el Hub.";
        db.PlanTagTasks.Add(new PlanTagTask
        {
            OrganizationId = org.Id,
            Kind = taskKind,
            ServiceLine = tag.Line,
            Tag = tag.Text,
            ReplacesTag = replaces,
            EnrollmentId = e.Id,
            DedupKey = $"{taskKind}:{tag.Line}:{tag.Text}",
            Detail = Clip($"{detail} ({refused})", PlanTagTask.DetailMaxLength)!,
        });
        Log(db, org, action, e.PlanName, kind == PlanTagKindForWrite.Assign ? replaces : tag.Text, kind == PlanTagKindForWrite.Assign ? tag.Text : null,
            ChangeResult.Requested, ManualTaskCode, Clip(detail, 400)!, correlationId, now, source);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>(b) A plan pending the partner's confirmation, at the catalog's current rate for the tag's plan; null without a catalog plan.</summary>
    private static async Task<ManagedPlanEnrollment?> CreateFromTagAsync(AppDbContext db, Organization org, PlanTag tag, DateTimeOffset now, CancellationToken ct)
    {
        var sku = ManagedServicePlans.Templates.FirstOrDefault(t => t.ServiceLine == tag.Line && t.Name == tag.Level.ToString())?.Sku;
        var item = sku is null ? null : await db.CatalogItems.AsNoTracking()
            .FirstOrDefaultAsync(i => i.Sku == sku && i.ServiceLine == tag.Line && i.PercentOfStatement != null, ct);
        if (item is null)
        {
            return null;
        }
        var e = new ManagedPlanEnrollment
        {
            OrganizationId = org.Id,
            ServiceLine = tag.Line,
            CatalogItemId = item.Id,
            PlanName = item.Name,
            Sku = item.Sku,
            PercentOfStatement = item.PercentOfStatement!.Value,
            PercentBase = item.EffectivePercentBase ?? tag.Line,
            Status = ManagedPlanEnrollmentStatus.PendingConfirmation,
            Origin = ManagedPlanEnrollmentOrigin.PartnerCenterTag,
            StartsAt = ManagedPlanEnrollments.StartOfMonth(now),
            TagSeenAt = now,
        };
        db.ManagedPlanEnrollments.Add(e);
        return e;
    }

    private static void EndUnconfirmed(ManagedPlanEnrollment e, string reason, DateTimeOffset now)
    {
        e.Status = ManagedPlanEnrollmentStatus.Ended;
        e.EndsAt = now;
        e.EndedAt = now;
        e.EndReason = Clip(reason, ManagedPlanEnrollment.EndReasonMaxLength);
    }

    /// <summary>Adds the notice unless one with the same key is already open. Returns 1 when added.</summary>
    private static int Notice(
        AppDbContext db, List<PlanTagTask> open, Guid organizationId, PlanTagTaskKind kind, ManagedServiceLine line, string tag, string key, Guid? enrollmentId,
        string detail, DateTimeOffset now)
    {
        _ = now;
        if (open.Any(t => t.DedupKey == key))
        {
            return 0;
        }
        var task = new PlanTagTask
        {
            OrganizationId = organizationId,
            Kind = kind,
            ServiceLine = line,
            Tag = Clip(tag, PlanTagTask.TagMaxLength)!,
            EnrollmentId = enrollmentId,
            DedupKey = Clip(key, 200)!,
            Detail = Clip(detail, PlanTagTask.DetailMaxLength)!,
        };
        db.PlanTagTasks.Add(task);
        open.Add(task);
        return 1;
    }

    internal static void Complete(PlanTagTask task, Guid? by, DateTimeOffset now)
    {
        task.Status = PlanTagTaskStatus.Done;
        task.CompletedAt = now;
        task.CompletedBy = by;
    }

    private static void Log(
        AppDbContext db, Organization org, ChangeAction action, string? plan, string? before, string? after, ChangeResult result, string code, string detail,
        string correlationId, DateTimeOffset now, ChangeSource source = ChangeSource.PartnerCenterSync) =>
        db.SubscriptionChangeLog.Add(new SubscriptionChangeLogEntry
        {
            OccurredAt = now,
            OccurredAtMs = now.ToUnixTimeMilliseconds(),
            OrganizationId = org.Id,
            OrganizationName = org.Name,
            CustomerTenantId = org.PartnerCenterTenantId,
            ActorRole = ChangeActorRole.System,
            Source = source,
            Action = action,
            ProductName = plan,
            StatusBefore = Clip(before, 32),
            StatusAfter = Clip(after, 32),
            Result = result,
            ResultCode = code,
            Detail = Clip(detail, 400),
            CorrelationId = correlationId,
        });

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    private static string? Clip(string? value, int max) => value is { Length: var l } && l > max ? value[..max] : value;
}
