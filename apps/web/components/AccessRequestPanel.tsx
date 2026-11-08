"use client";

import { Clock, KeyRound, XCircle } from "lucide-react";
import { useState, type FormEvent } from "react";
import type { Me } from "../lib/types";
import { CopyButton } from "./ui/CopyButton";

export const COMPANY_MAX = 200;
export const MESSAGE_MAX = 1000;

/** Text the provider needs to give access: who is asking, for which company, and the IDs to add the membership. */
export function accessRequestText(me: Pick<Me, "name" | "objectId" | "tenantId">, company: string, message: string): string {
  return [
    `Solicitud de acceso al portal de autoservicio`,
    `Empresa: ${company.trim()}`,
    me.name ? `Nombre: ${me.name}` : null,
    `ID de usuario: ${me.objectId ?? "—"}`,
    me.tenantId ? `ID de tenant de Microsoft: ${me.tenantId}` : null,
    message.trim() ? `Mensaje: ${message.trim()}` : null,
  ].filter(Boolean).join("\n");
}

/** Mail link to the provider's support address with the request already written. */
export function accessRequestMailto(supportEmail: string, company: string, body: string): string {
  return `mailto:${supportEmail}?subject=${encodeURIComponent(`Solicitud de acceso: ${company.trim()}`)}&body=${encodeURIComponent(body)}`;
}

/**
 * What a signed-in user without an organization sees (Diagnóstico UX-11). When their Microsoft tenant belongs to a
 * customer of the portal, the API has already opened an access request (AccessRequest) and this shows its status.
 * Otherwise there is no organization to attach a request to, so the form writes it for the provider (by mail when a
 * support address is configured, or to copy) with the IDs they need. The user ID is always one click away to copy.
 */
export function AccessRequestPanel({ me, supportEmail, onOpenMail = (url) => window.location.assign(url) }: {
  me: Me;
  supportEmail: string | null;
  /** Opens the mail client; replaceable in tests. */
  onOpenMail?: (url: string) => void;
}) {
  const request = me.accessRequest;
  const pending = request?.status === "Pending";
  const rejected = request?.status === "Rejected";

  return (
    <div className="access-panel">
      {pending && (
        <section className="card" aria-labelledby="access-status">
          <h2 id="access-status"><Clock size={20} aria-hidden="true" /> Solicitud enviada</h2>
          <p>Pediste acceso a <strong>{request.organizationName}</strong>. <span className="badge warn">Pendiente</span></p>
          <p className="muted">Tu proveedor debe aprobarla. Cuando te avise, vuelve a iniciar sesión para entrar al portal.</p>
        </section>
      )}
      {rejected && (
        <section className="card" aria-labelledby="access-status">
          <h2 id="access-status"><XCircle size={20} aria-hidden="true" /> Solicitud rechazada</h2>
          <p>Tu solicitud de acceso a <strong>{request.organizationName}</strong> fue rechazada. <span className="badge bad">Rechazada</span></p>
          <p className="muted">Si crees que es un error, escribe a tu proveedor con el formulario de abajo.</p>
        </section>
      )}
      {!pending && <RequestForm me={me} supportEmail={supportEmail} onOpenMail={onOpenMail} />}
      <section className="card" aria-labelledby="my-id">
        <h2 id="my-id"><KeyRound size={20} aria-hidden="true" /> Tu ID de usuario</h2>
        <p className="muted">Tu proveedor lo usa para darte acceso a tu empresa.</p>
        <div className="copy-row">
          <code>{me.objectId ?? "—"}</code>
          {me.objectId && <CopyButton value={me.objectId} label="Copiar ID" />}
        </div>
      </section>
    </div>
  );
}

function RequestForm({ me, supportEmail, onOpenMail }: { me: Me; supportEmail: string | null; onOpenMail: (url: string) => void }) {
  const [company, setCompany] = useState("");
  const [message, setMessage] = useState("");
  const [touched, setTouched] = useState(false);
  const [written, setWritten] = useState<string | null>(null);
  const companyError = !company.trim() ? "Escribe el nombre de tu empresa." : null;

  function submit(e: FormEvent) {
    e.preventDefault();
    setTouched(true);
    if (companyError) return;
    const text = accessRequestText(me, company, message);
    setWritten(text);
    if (supportEmail) onOpenMail(accessRequestMailto(supportEmail, company, text));
  }

  return (
    <section className="card" aria-labelledby="request-access">
      <h2 id="request-access">Solicitar acceso</h2>
      <p className="muted">Tu cuenta aún no está asociada a ninguna empresa de este portal. Cuéntale a tu proveedor a qué empresa perteneces.</p>
      <form className="quote-form" onSubmit={submit} noValidate>
        <label>
          Nombre de la empresa
          <input value={company} maxLength={COMPANY_MAX} required aria-invalid={touched && !!companyError}
            aria-describedby={touched && companyError ? "company-error" : undefined}
            onChange={(e) => setCompany(e.target.value)} autoComplete="organization" />
        </label>
        {touched && companyError && <p id="company-error" className="field-error">{companyError}</p>}
        <label>
          Mensaje (opcional)
          <textarea value={message} maxLength={MESSAGE_MAX} rows={3} onChange={(e) => setMessage(e.target.value)}
            placeholder="Por ejemplo: soy del área de TI y necesito comprar licencias." />
        </label>
        <div><button type="submit" className="primary">{supportEmail ? "Enviar solicitud por correo" : "Preparar solicitud"}</button></div>
      </form>
      {written && (
        <div className="notice" role="status">
          <p>{supportEmail
            ? <>Abrimos tu correo con la solicitud para <strong>{supportEmail}</strong>. Si no se abrió, cópiala y envíala tú.</>
            : "Copia la solicitud y envíala a tu proveedor."}</p>
          <pre className="request-text">{written}</pre>
          <CopyButton value={written} label="Copiar solicitud" />
        </div>
      )}
    </section>
  );
}
