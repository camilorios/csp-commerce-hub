"use client";

import { useTranslations } from "next-intl";
import { useState } from "react";
import { UseCaseEditor } from "../../../../components/use-cases-admin/UseCaseEditor";
import { isPartnerManager } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import type { UseCaseAdmin } from "../../../../lib/types";
import { emptyDraft, toDraft, toRequest, unlinkedCount, type UseCaseDraft } from "../../../../lib/useCases";
import { useErrorMessage } from "../../../../lib/i18n";
import { useLoader } from "../../../../lib/useLoader";

/** Partner console: the use-case recommendations customers see in /portal/solutions (Diagnóstico 4.4). */
export default function UseCasesAdminPage() {
  const { api, me } = useSession();
  const manager = isPartnerManager(me);
  const useCases = useLoader(manager ? () => api.adminUseCases() : null, [api]);
  const catalog = useLoader(manager ? () => api.adminItems() : null, [api]);
  const [editing, setEditing] = useState<UseCaseAdmin | "new" | null>(null);
  const [saving, setSaving] = useState(false);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const t = useTranslations("useCasesAdmin");
  const editorText = useTranslations("useCaseEditor");
  const common = useTranslations("common");
  const errorMessage = useErrorMessage();

  if (!manager) return <p className="alert" role="alert">{common("partnerOnly")}</p>;

  async function run(action: () => Promise<string>) {
    setMessage(null);
    setSaving(true);
    try {
      setMessage({ ok: true, text: await action() });
      useCases.reload();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setSaving(false);
    }
  }

  const save = (draft: UseCaseDraft) => run(async () => {
    if (editing === "new") await api.createUseCase(toRequest(draft));
    else if (editing) await api.updateUseCase(editing.id, toRequest(draft, editing.concurrencyStamp));
    setEditing(null);
    return t("saved");
  });

  const remove = (u: UseCaseAdmin) => {
    if (!window.confirm(t("confirmDelete", { title: u.title }))) return;
    void run(async () => {
      await api.deleteUseCase(u.id);
      return t("deleted");
    });
  };

  const link = () => run(async () => {
    const r = await api.linkUseCasesByName();
    return r.unresolved.length
      ? t("linkedWithMissing", { linked: r.linked, missing: r.unresolved.join(", ") })
      : t("linked", { linked: r.linked });
  });

  return (
    <>
      <div className="page-head">
        <div>
          <h1>{t("title")}</h1>
          <p className="muted">{t.rich("lead", { strong: (chunks) => <strong>{chunks}</strong> })}</p>
        </div>
        <div className="actions">
          <button onClick={link} disabled={saving}>{t("linkByName")}</button>
          <button className="primary" onClick={() => setEditing("new")} disabled={editing !== null}>{t("new")}</button>
        </div>
      </div>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>
      {useCases.error && <p className="alert" role="alert">{useCases.error}</p>}
      {useCases.loading && <p className="muted" role="status">{common("loading")}</p>}

      {editing !== null && (
        <UseCaseEditor
          key={editing === "new" ? "new" : editing.id}
          initial={editing === "new" ? emptyDraft(editorText("anySize")) : toDraft(editing)}
          catalog={catalog.data ?? []}
          saving={saving}
          onSave={save}
          onCancel={() => setEditing(null)}
        />
      )}

      {useCases.data?.length === 0 && <div className="empty card"><p className="muted">{t("empty")}</p></div>}
      <div className="stack">
        {useCases.data?.map((u) => {
          const unlinked = unlinkedCount(u);
          return (
            <article key={u.id} className="card">
              <div className="sub-head">
                <div>
                  <h3>{u.title}</h3>
                  <p className="muted small"><code>/portal/solutions/{u.slug}</code> · {t("tiers", { count: u.tiers.length })}</p>
                </div>
                <div className="actions">
                  {!u.isPublished && <span className="badge">{t("hidden")}</span>}
                  <span className={`badge ${unlinked ? "warn" : "ok"}`}>{unlinked ? t("unlinked", { count: unlinked }) : t("allLinked")}</span>
                </div>
              </div>
              <div className="actions">
                <button onClick={() => setEditing(u)} disabled={editing !== null}>{t("edit")}</button>
                <button onClick={() => remove(u)} disabled={saving}>{t("delete")}</button>
              </div>
            </article>
          );
        })}
      </div>
    </>
  );
}
