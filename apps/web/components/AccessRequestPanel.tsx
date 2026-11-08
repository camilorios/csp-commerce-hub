"use client";

import { CheckCircle2, Clock, KeyRound, Mail, XCircle } from "lucide-react";
import { useEffect, useId, useRef, useState, type FormEvent } from "react";
import { ApiError, type Api } from "../lib/api";
import type { Me } from "../lib/types";
import { errorMessage } from "../lib/useLoader";
import { CopyButton } from "./ui/CopyButton";

export const COMPANY_MIN = 2;
export const COMPANY_MAX = 200;
export const MESSAGE_MAX = 1000;

type MyAccessRequest = NonNullable<Me["accessRequest"]>;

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
  const subject = company.trim() ? `Solicitud de acceso: ${company.trim()}` : "Solicitud de acceso";
  return `mailto:${supportEmail}?subject=${encodeURIComponent(subject)}&body=${encodeURIComponent(body)}`;
}

/** Client-side checks mirroring `POST /me/access-request` (the API validates again). */
export function validateAccessRequest(company: string, message: string): { companyName?: string; message?: string } {
  const errors: { companyName?: string; message?: string } = {};
  const name = company.trim();
  if (name.length < COMPANY_MIN) errors.companyName = "Escribe el nombre de tu empresa.";
  else if (name.length > COMPANY_MAX) errors.companyName = `El nombre de la empresa admite hasta ${COMPANY_MAX} caracteres.`;
  if (message.trim().length > MESSAGE_MAX) errors.message = `El mensaje admite hasta ${MESSAGE_MAX} caracteres.`;
  return errors;
}

/** Field errors of a validation ProblemDetails from the API (`errors.companyName`, `errors.message`). */
function fieldErrors(e: unknown): { companyName?: string; message?: string } | null {
  if (!(e instanceof ApiError) || e.status !== 400 || !e.problem?.errors) return null;
  const pick = (key: string) => {
    const entry = Object.entries(e.problem!.errors ?? {}).find(([k]) => k.toLowerCase() === key.toLowerCase());
    return entry?.[1]?.join(" ") || undefined;
  };
  const result = { companyName: pick("companyName"), message: pick("message") };
  return result.companyName || result.message ? result : null;
}

type SendState =
  | { kind: "idle" }
  | { kind: "sending" }
  | { kind: "sent" }
  | { kind: "error"; text: string };

/**
 * What a signed-in user without an organization sees (Diagnóstico UX-11). The form sends the request to the API
 * (`POST /me/access-request`, idempotent per user and tenant), which notifies the provider; the status of the request
 * (pending or rejected) comes from `/me`. A pending request can be corrected and a rejected one sent again (the API
 * reopens it). Writing by mail (or copying the text) stays as a secondary way to reach the provider, and the user ID
 * is always one click away to copy.
 */
export function AccessRequestPanel({ me, api, supportEmail, onSent }: {
  me: Me;
  api: Pick<Api, "requestAccess">;
  supportEmail: string | null;
  /** Called with the request the API returned, e.g. to reload the profile. */
  onSent?: (request: MyAccessRequest) => void;
}) {
  // The request the API just returned wins over the profile until the profile is reloaded with it.
  const [sentRequest, setSentRequest] = useState<MyAccessRequest | null>(null);
  const request = sentRequest ?? me.accessRequest ?? null;
  const [editing, setEditing] = useState(false);
  const [justSent, setJustSent] = useState(false);
  const statusRef = useRef<HTMLHeadingElement>(null);

  useEffect(() => {
    if (justSent) statusRef.current?.focus();
  }, [justSent]);

  const pending = request?.status === "Pending";
  const rejected = request?.status === "Rejected";
  const showForm = !pending || editing;

  function sent(r: MyAccessRequest) {
    setSentRequest(r);
    setEditing(false);
    setJustSent(true);
    onSent?.(r);
  }

  return (
    <div className="access-panel">
      {pending && request && (
        <section className="card" aria-labelledby="access-status">
          <h2 id="access-status" ref={statusRef} tabIndex={-1}>
            {justSent ? <CheckCircle2 size={20} aria-hidden="true" /> : <Clock size={20} aria-hidden="true" />} Solicitud enviada
          </h2>
          {justSent && <p className="notice" role="status">Enviamos tu solicitud a tu proveedor. Te avisará cuando la apruebe.</p>}
          <p>Pediste acceso a <strong>{request.organizationName}</strong>. <span className="badge warn">Pendiente</span></p>
          {request.message && <p className="muted">Tu mensaje: {request.message}</p>}
          <p className="muted">Tu proveedor debe aprobarla. Cuando te avise, vuelve a iniciar sesión para entrar al portal.</p>
          {!editing && (
            <div><button type="button" onClick={() => { setEditing(true); setJustSent(false); }}>Corregir la solicitud</button></div>
          )}
        </section>
      )}
      {rejected && request && (
        <section className="card" aria-labelledby="access-status">
          <h2 id="access-status"><XCircle size={20} aria-hidden="true" /> Solicitud rechazada</h2>
          <p>Tu solicitud de acceso a <strong>{request.organizationName}</strong> fue rechazada. <span className="badge bad">Rechazada</span></p>
          <p className="muted">Si crees que es un error, revisa los datos y vuelve a enviarla con el formulario de abajo.</p>
        </section>
      )}
      {showForm && (
        <RequestForm me={me} api={api} supportEmail={supportEmail} request={request} onSent={sent}
          onCancel={pending ? () => setEditing(false) : undefined} />
      )}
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

function RequestForm({ me, api, supportEmail, request, onSent, onCancel }: {
  me: Me;
  api: Pick<Api, "requestAccess">;
  supportEmail: string | null;
  request: MyAccessRequest | null;
  onSent: (request: MyAccessRequest) => void;
  /** Present while correcting a pending request. */
  onCancel?: () => void;
}) {
  const id = useId();
  const companyId = `${id}-company`;
  const messageId = `${id}-message`;
  const companyErrorId = `${id}-company-error`;
  const messageErrorId = `${id}-message-error`;
  const companyRef = useRef<HTMLInputElement>(null);
  const messageRef = useRef<HTMLTextAreaElement>(null);
  const [company, setCompany] = useState(request?.requestedCompanyName ?? "");
  const [message, setMessage] = useState(request?.message ?? "");
  const [touched, setTouched] = useState(false);
  const [serverErrors, setServerErrors] = useState<{ companyName?: string; message?: string } | null>(null);
  const [state, setState] = useState<SendState>({ kind: "idle" });
  const sending = state.kind === "sending";

  const local = validateAccessRequest(company, message);
  const companyError = (touched ? local.companyName : undefined) ?? serverErrors?.companyName;
  const messageError = (touched ? local.message : undefined) ?? serverErrors?.message;
  const resend = request?.status === "Rejected";
  const correcting = request?.status === "Pending";

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (sending) return;
    setTouched(true);
    setServerErrors(null);
    const errors = validateAccessRequest(company, message);
    if (errors.companyName) { companyRef.current?.focus(); return; }
    if (errors.message) { messageRef.current?.focus(); return; }
    setState({ kind: "sending" });
    try {
      const result = await api.requestAccess(company.trim(), message.trim());
      setState({ kind: "sent" });
      onSent(result);
    } catch (err) {
      const fields = fieldErrors(err);
      if (fields) {
        setServerErrors(fields);
        setState({ kind: "idle" });
        if (fields.companyName) companyRef.current?.focus();
        else messageRef.current?.focus();
        return;
      }
      setState({ kind: "error", text: errorMessage(err) });
    }
  }

  const text = accessRequestText(me, company, message);

  return (
    <section className="card" aria-labelledby="request-access">
      <h2 id="request-access">{correcting ? "Corregir la solicitud" : resend ? "Volver a solicitar acceso" : "Solicitar acceso"}</h2>
      {!correcting && (
        <p className="muted">Tu cuenta aún no está asociada a ninguna empresa de este portal. Indica a qué empresa perteneces y le enviaremos la solicitud a tu proveedor.</p>
      )}
      <form className="quote-form" onSubmit={submit} noValidate aria-busy={sending || undefined}>
        <label htmlFor={companyId}>
          Nombre de la empresa
          <input id={companyId} ref={companyRef} value={company} maxLength={COMPANY_MAX} required aria-required="true"
          aria-invalid={companyError ? true : undefined} aria-describedby={companyError ? companyErrorId : undefined}
          onChange={(e) => { setCompany(e.target.value); setServerErrors((s) => s && { ...s, companyName: undefined }); }}
          autoComplete="organization" readOnly={sending} />
        </label>
        {companyError && <p id={companyErrorId} className="field-error">{companyError}</p>}
        <label htmlFor={messageId}>
          Mensaje (opcional)
          <textarea id={messageId} ref={messageRef} value={message} maxLength={MESSAGE_MAX} rows={3}
          aria-invalid={messageError ? true : undefined} aria-describedby={messageError ? messageErrorId : undefined}
          onChange={(e) => { setMessage(e.target.value); setServerErrors((s) => s && { ...s, message: undefined }); }}
          placeholder="Por ejemplo: soy del área de TI y necesito comprar licencias." readOnly={sending} />
        </label>
        {messageError && <p id={messageErrorId} className="field-error">{messageError}</p>}
        {state.kind === "error" && (
          <p className="alert" role="alert">
            No pudimos enviar tu solicitud. {state.text}
            {supportEmail ? " También puedes escribir a tu proveedor por correo." : ""}
          </p>
        )}
        <div className="actions">
          <button type="submit" className="primary" aria-disabled={sending || undefined}>
            {sending ? "Enviando…" : correcting ? "Guardar cambios" : resend ? "Volver a enviar la solicitud" : "Enviar solicitud"}
          </button>
          {onCancel && <button type="button" onClick={onCancel} disabled={sending}>Cancelar</button>}
        </div>
        <p role="status" className="sr-only">{sending ? "Enviando tu solicitud…" : ""}</p>
      </form>
      <details className="access-alt">
        <summary>¿Prefieres escribirle a tu proveedor?</summary>
        <p className="muted small">La solicitud incluye tu ID de usuario y de tenant, que tu proveedor necesita para darte acceso.</p>
        <pre className="request-text">{text}</pre>
        <div className="copy-row">
          {supportEmail && (
            <a className="button" href={accessRequestMailto(supportEmail, company, text)}>
              <Mail size={16} aria-hidden="true" /> Escribir a {supportEmail}
            </a>
          )}
          <CopyButton value={text} label="Copiar solicitud" />
        </div>
      </details>
    </section>
  );
}
