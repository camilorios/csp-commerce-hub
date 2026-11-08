"use client";

import { useState } from "react";
import { UseCaseEditor } from "../../../../components/use-cases-admin/UseCaseEditor";
import { isPartnerManager } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import type { UseCaseAdmin } from "../../../../lib/types";
import { emptyDraft, toDraft, toRequest, unlinkedCount, type UseCaseDraft } from "../../../../lib/useCases";
import { errorMessage, useLoader } from "../../../../lib/useLoader";

/** Partner console: the use-case recommendations customers see in /portal/solutions (Diagnóstico 4.4). */
export default function UseCasesAdminPage() {
  const { api, me } = useSession();
  const manager = isPartnerManager(me);
  const useCases = useLoader(manager ? () => api.adminUseCases() : null, [api]);
  const catalog = useLoader(manager ? () => api.adminItems() : null, [api]);
  const [editing, setEditing] = useState<UseCaseAdmin | "new" | null>(null);
  const [saving, setSaving] = useState(false);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);

  if (!manager) return <p className="alert" role="alert">Esta sección es solo para operadores del partner.</p>;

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
    return "Caso de uso guardado.";
  });

  const remove = (u: UseCaseAdmin) => {
    if (!window.confirm(`¿Eliminar "${u.title}"? Los clientes dejarán de verlo.`)) return;
    void run(async () => {
      await api.deleteUseCase(u.id);
      return "Caso de uso eliminado.";
    });
  };

  const link = () => run(async () => {
    const r = await api.linkUseCasesByName();
    return r.unresolved.length
      ? `Se vincularon ${r.linked} licencias. Sin coincidencia en el catálogo: ${r.unresolved.join(", ")}.`
      : `Se vincularon ${r.linked} licencias.`;
  });

  return (
    <>
      <div className="page-head">
        <div>
          <h1>Soluciones por caso de uso</h1>
          <p className="muted">Recomendaciones de licencias que tus clientes ven en <strong>Soluciones</strong>. Vincula cada licencia a un ítem del catálogo o a un producto y SKU de Partner Center: así sigue funcionando aunque cambies el nombre del ítem.</p>
        </div>
        <div className="actions">
          <button onClick={link} disabled={saving}>Vincular por nombre</button>
          <button className="primary" onClick={() => setEditing("new")} disabled={editing !== null}>Nuevo caso de uso</button>
        </div>
      </div>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>
      {useCases.error && <p className="alert" role="alert">{useCases.error}</p>}
      {useCases.loading && <p className="muted" role="status">Cargando…</p>}

      {editing !== null && (
        <UseCaseEditor
          key={editing === "new" ? "new" : editing.id}
          initial={editing === "new" ? emptyDraft() : toDraft(editing)}
          catalog={catalog.data ?? []}
          saving={saving}
          onSave={save}
          onCancel={() => setEditing(null)}
        />
      )}

      {useCases.data?.length === 0 && <div className="empty card"><p className="muted">No hay casos de uso.</p></div>}
      <div className="stack">
        {useCases.data?.map((u) => {
          const unlinked = unlinkedCount(u);
          return (
            <article key={u.id} className="card">
              <div className="sub-head">
                <div>
                  <h3>{u.title}</h3>
                  <p className="muted small"><code>/portal/solutions/{u.slug}</code> · {u.tiers.length} {u.tiers.length === 1 ? "rango" : "rangos"}</p>
                </div>
                <div className="actions">
                  {!u.isPublished && <span className="badge">Oculto</span>}
                  <span className={`badge ${unlinked ? "warn" : "ok"}`}>{unlinked ? `${unlinked} sin vincular` : "Todo vinculado"}</span>
                </div>
              </div>
              <div className="actions">
                <button onClick={() => setEditing(u)} disabled={editing !== null}>Editar</button>
                <button onClick={() => remove(u)} disabled={saving}>Eliminar</button>
              </div>
            </article>
          );
        })}
      </div>
    </>
  );
}
