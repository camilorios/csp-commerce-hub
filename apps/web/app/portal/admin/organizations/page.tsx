"use client";

import { useState } from "react";
import { isGuid } from "../../../../lib/catalogAdmin";
import { roleLabel } from "../../../../lib/format";
import { isPartnerManager } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import type { OrganizationRole, OrganizationSummary } from "../../../../lib/types";
import { errorMessage, useLoader } from "../../../../lib/useLoader";

export default function OrganizationsAdminPage() {
  const { api, me, refreshMe, setOrganizationId } = useSession();
  const [search, setSearch] = useState("");
  const [query, setQuery] = useState("");
  const [page, setPage] = useState(1);
  const [selected, setSelected] = useState<OrganizationSummary | null>(null);
  const manager = isPartnerManager(me);

  const orgs = useLoader(manager ? () => api.organizations(query, page) : null, [api, query, page]);

  if (!manager) return <p className="alert" role="alert">Esta sección es solo para operadores del partner.</p>;

  const totalPages = orgs.data ? Math.max(1, Math.ceil(orgs.data.totalCount / orgs.data.pageSize)) : 1;

  return (
    <>
      <h1>Organizaciones</h1>
      <p className="muted">Clientes sincronizados desde Partner Center. Asigna usuarios para que puedan comprar y aprobar en el portal.</p>
      <AccessRequestsPanel onApproved={refreshMe} />
      <form className="toolbar" role="search" onSubmit={(e) => { e.preventDefault(); setPage(1); setQuery(search.trim()); setSelected(null); }}>
        <label>
          Buscar por nombre o tenant ID
          <input type="search" value={search} onChange={(e) => setSearch(e.target.value)} style={{ minWidth: "20rem" }} />
        </label>
        <button type="submit">Buscar</button>
      </form>
      {orgs.error && <p className="alert" role="alert">{orgs.error}</p>}
      {orgs.loading && <p className="muted" role="status">Cargando…</p>}
      {orgs.data && (
        <>
          <div className="table-wrap">
            <table>
              <caption className="muted" style={{ textAlign: "left", padding: "0.5rem 0.75rem" }}>{orgs.data.totalCount} organizaciones</caption>
              <thead>
                <tr><th scope="col">Nombre</th><th scope="col">País</th><th scope="col">Tenant de Microsoft</th><th scope="col"><span className="sr-only">Acción</span></th></tr>
              </thead>
              <tbody>
                {orgs.data.items.map((o) => (
                  <tr key={o.id} aria-selected={selected?.id === o.id}>
                    <td><strong>{o.name}</strong></td>
                    <td>{o.countryCode}</td>
                    <td><code>{o.partnerCenterTenantId ?? "—"}</code></td>
                    <td><button onClick={() => setSelected(o)}>Miembros</button></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <div className="actions" style={{ marginTop: "0.75rem" }}>
            <button disabled={page <= 1} onClick={() => setPage(page - 1)}>Anterior</button>
            <span className="muted">Página {page} de {totalPages}</span>
            <button disabled={page >= totalPages} onClick={() => setPage(page + 1)}>Siguiente</button>
          </div>
        </>
      )}
      {selected && (
        <MembersPanel
          key={selected.id}
          organization={selected}
          myObjectId={me.objectId}
          onSelfAdded={() => { refreshMe(); setOrganizationId(selected.id); }}
        />
      )}
    </>
  );
}

/** Self-service access requests from users of customers' own Entra tenants. */
function AccessRequestsPanel({ onApproved }: { onApproved: () => void }) {
  const { api } = useSession();
  const requests = useLoader(() => api.accessRequests(), [api]);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);

  async function decide(fn: () => Promise<void>, text: string) {
    setMessage(null);
    try {
      await fn();
      setMessage({ ok: true, text });
      requests.reload();
      onApproved();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    }
  }

  if (!requests.data || requests.data.length === 0) return null;
  return (
    <section className="card" style={{ marginBottom: "1.5rem" }} aria-labelledby="requests-title">
      <h2 id="requests-title" style={{ marginTop: 0 }}>Solicitudes de acceso pendientes ({requests.data.length})</h2>
      <div className="table-wrap">
        <table>
          <thead><tr><th scope="col">Usuario</th><th scope="col">Organización</th><th scope="col">Fecha</th><th scope="col"><span className="sr-only">Acciones</span></th></tr></thead>
          <tbody>
            {requests.data.map((r) => (
              <tr key={r.id}>
                <td><strong>{r.displayName ?? "—"}</strong><div className="muted">{r.userPrincipalName}</div></td>
                <td>{r.organizationName}</td>
                <td>{new Date(r.createdAt).toLocaleDateString("es-GT")}</td>
                <td className="actions">
                  <button className="primary" onClick={() => decide(() => api.approveAccess(r.id, "CustomerAdmin"), "Acceso aprobado como administrador.")}>Aprobar (Admin)</button>
                  <button onClick={() => decide(() => api.approveAccess(r.id, "CustomerUser"), "Acceso aprobado como usuario.")}>Aprobar (Usuario)</button>
                  <button className="danger" onClick={() => decide(() => api.rejectAccess(r.id), "Solicitud rechazada.")}>Rechazar</button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>
    </section>
  );
}

function MembersPanel({ organization, myObjectId, onSelfAdded }: {
  organization: OrganizationSummary;
  myObjectId: string | null;
  onSelfAdded: () => void;
}) {
  const { api } = useSession();
  const members = useLoader(() => api.members(organization.id), [api, organization.id]);
  const [objectId, setObjectId] = useState("");
  const [role, setRole] = useState<OrganizationRole>("CustomerAdmin");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);

  async function add() {
    setBusy(true);
    setMessage(null);
    try {
      const id = objectId.trim();
      await api.addMember(organization.id, id, role);
      setMessage({ ok: true, text: "Miembro añadido." });
      setObjectId("");
      members.reload();
      if (id.toLowerCase() === myObjectId?.toLowerCase()) onSelfAdded();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card" style={{ marginTop: "1.5rem" }} aria-labelledby="members-title">
      <h2 id="members-title" style={{ marginTop: 0 }}>Miembros de {organization.name}</h2>
      {members.error && <p className="alert" role="alert">{members.error}</p>}
      {members.data?.length === 0 && <p className="muted">Sin miembros.</p>}
      {members.data && members.data.length > 0 && (
        <ul>
          {members.data.map((m) => (
            <li key={m.id}><code>{m.userObjectId}</code> · {roleLabel[m.role]}{m.userObjectId === myObjectId && " (tú)"}</li>
          ))}
        </ul>
      )}
      <form className="actions" onSubmit={(e) => { e.preventDefault(); void add(); }}>
        <label>
          Object ID del usuario (Entra ID)
          <input value={objectId} onChange={(e) => setObjectId(e.target.value)} placeholder="00000000-0000-0000-0000-000000000000" style={{ minWidth: "22rem" }} />
        </label>
        {myObjectId && <button type="button" onClick={() => setObjectId(myObjectId)}>Usar mi ID</button>}
        <label>
          Rol
          <select value={role} onChange={(e) => setRole(e.target.value as OrganizationRole)}>
            <option value="CustomerAdmin">Administrador</option>
            <option value="CustomerUser">Usuario</option>
          </select>
        </label>
        <button type="submit" className="primary" disabled={busy || !isGuid(objectId)}>Añadir</button>
      </form>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>
    </section>
  );
}
