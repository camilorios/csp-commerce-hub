"use client";

import { CheckCircle2, Clock, KeyRound, Mail, XCircle } from "lucide-react";
import { createTranslator, useTranslations } from "next-intl";
import { useEffect, useId, useRef, useState, type FormEvent } from "react";
import { ApiError, type Api } from "../lib/api";
import type { Me } from "../lib/types";
import { useErrorMessage } from "../lib/i18n";
import { catalogs } from "../i18n/messages";
import { CopyButton } from "./ui/CopyButton";

export const COMPANY_MIN = 2;
export const COMPANY_MAX = 200;
export const MESSAGE_MAX = 1000;

type MyAccessRequest = NonNullable<Me["accessRequest"]>;

/** Texts of the request and its validation: messages `accessRequest.text.<key>` (the request itself always in Spanish, see `providerRequestText`). */
export type RequestTextKey = "title" | "company" | "name" | "userId" | "tenantId" | "message" | "subject" | "subjectCompany"
  | "companyRequired" | "companyTooLong" | "messageTooLong";
export type RequestText = (key: RequestTextKey, values?: Record<string, string | number>) => string;

/**
 * The request text the user sends or copies to the provider (body and subject of the mail) is always written in
 * Spanish, the provider's working language, whatever language the portal is shown in; the UI around it, including
 * the validation messages, stays in the active language.
 */
const spanishText = createTranslator({ locale: "es", messages: catalogs.es, namespace: "accessRequest.text" });
export const providerRequestText: RequestText = (key, values) => spanishText(key, values);

/** Text the provider needs to give access: who is asking, for which company, and the IDs to add the membership. */
export function accessRequestText(me: Pick<Me, "name" | "objectId" | "tenantId">, company: string, message: string, text: RequestText): string {
  return [
    text("title"),
    text("company", { company: company.trim() }),
    me.name ? text("name", { name: me.name }) : null,
    text("userId", { id: me.objectId ?? "—" }),
    me.tenantId ? text("tenantId", { id: me.tenantId }) : null,
    message.trim() ? text("message", { message: message.trim() }) : null,
  ].filter(Boolean).join("\n");
}

/** Mail link to the provider's support address with the request already written. */
export function accessRequestMailto(supportEmail: string, company: string, body: string, text: RequestText): string {
  const subject = company.trim() ? text("subjectCompany", { company: company.trim() }) : text("subject");
  return `mailto:${supportEmail}?subject=${encodeURIComponent(subject)}&body=${encodeURIComponent(body)}`;
}

/** Client-side checks mirroring `POST /me/access-request` (the API validates again). */
export function validateAccessRequest(company: string, message: string, text: RequestText): { companyName?: string; message?: string } {
  const errors: { companyName?: string; message?: string } = {};
  const name = company.trim();
  if (name.length < COMPANY_MIN) errors.companyName = text("companyRequired");
  else if (name.length > COMPANY_MAX) errors.companyName = text("companyTooLong", { max: COMPANY_MAX });
  if (message.trim().length > MESSAGE_MAX) errors.message = text("messageTooLong", { max: MESSAGE_MAX });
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
  const t = useTranslations("accessRequest");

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
            {justSent ? <CheckCircle2 size={20} aria-hidden="true" /> : <Clock size={20} aria-hidden="true" />} {t("sentTitle")}
          </h2>
          {justSent && <p className="notice" role="status">{t("sentNotice")}</p>}
          <p>{t.rich("pendingText", { organization: request.organizationName, strong: (c) => <strong>{c}</strong> })} <span className="badge warn">{t("pending")}</span></p>
          {request.message && <p className="muted">{t("yourMessage", { message: request.message })}</p>}
          <p className="muted">{t("pendingHelp")}</p>
          {!editing && (
            <div><button type="button" onClick={() => { setEditing(true); setJustSent(false); }}>{t("correct")}</button></div>
          )}
        </section>
      )}
      {rejected && request && (
        <section className="card" aria-labelledby="access-status">
          <h2 id="access-status"><XCircle size={20} aria-hidden="true" /> {t("rejectedTitle")}</h2>
          <p>{t.rich("rejectedText", { organization: request.organizationName, strong: (c) => <strong>{c}</strong> })} <span className="badge bad">{t("rejected")}</span></p>
          <p className="muted">{t("rejectedHelp")}</p>
        </section>
      )}
      {showForm && (
        <RequestForm me={me} api={api} supportEmail={supportEmail} request={request} onSent={sent}
          onCancel={pending ? () => setEditing(false) : undefined} />
      )}
      <section className="card" aria-labelledby="my-id">
        <h2 id="my-id"><KeyRound size={20} aria-hidden="true" /> {t("myId")}</h2>
        <p className="muted">{t("myIdHelp")}</p>
        <div className="copy-row">
          <code>{me.objectId ?? "—"}</code>
          {me.objectId && <CopyButton value={me.objectId} label={t("copyId")} />}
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
  const t = useTranslations("accessRequest");
  const errorMessage = useErrorMessage();
  const requestText: RequestText = (key, values) => t(`text.${key}`, values);

  const local = validateAccessRequest(company, message, requestText);
  const companyError = (touched ? local.companyName : undefined) ?? serverErrors?.companyName;
  const messageError = (touched ? local.message : undefined) ?? serverErrors?.message;
  const resend = request?.status === "Rejected";
  const correcting = request?.status === "Pending";

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (sending) return;
    setTouched(true);
    setServerErrors(null);
    const errors = validateAccessRequest(company, message, requestText);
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

  const text = accessRequestText(me, company, message, providerRequestText);

  return (
    <section className="card" aria-labelledby="request-access">
      <h2 id="request-access">{correcting ? t("correct") : resend ? t("requestAgain") : t("request")}</h2>
      {!correcting && (
        <p className="muted">{t("lead")}</p>
      )}
      <form className="quote-form" onSubmit={submit} noValidate aria-busy={sending || undefined}>
        <label htmlFor={companyId}>
          {t("companyLabel")}
          <input id={companyId} ref={companyRef} value={company} maxLength={COMPANY_MAX} required aria-required="true"
          aria-invalid={companyError ? true : undefined} aria-describedby={companyError ? companyErrorId : undefined}
          onChange={(e) => { setCompany(e.target.value); setServerErrors((s) => s && { ...s, companyName: undefined }); }}
          autoComplete="organization" readOnly={sending} />
        </label>
        {companyError && <p id={companyErrorId} className="field-error">{companyError}</p>}
        <label htmlFor={messageId}>
          {t("messageLabel")}
          <textarea id={messageId} ref={messageRef} value={message} maxLength={MESSAGE_MAX} rows={3}
          aria-invalid={messageError ? true : undefined} aria-describedby={messageError ? messageErrorId : undefined}
          onChange={(e) => { setMessage(e.target.value); setServerErrors((s) => s && { ...s, message: undefined }); }}
          placeholder={t("messagePlaceholder")} readOnly={sending} />
        </label>
        {messageError && <p id={messageErrorId} className="field-error">{messageError}</p>}
        {state.kind === "error" && (
          <p className="alert" role="alert">
            {t("sendFailed", { error: state.text })}
            {supportEmail ? ` ${t("orByMail")}` : ""}
          </p>
        )}
        <div className="actions">
          <button type="submit" className="primary" aria-disabled={sending || undefined}>
            {sending ? t("sending") : correcting ? t("saveChanges") : resend ? t("resend") : t("send")}
          </button>
          {onCancel && <button type="button" onClick={onCancel} disabled={sending}>{t("cancel")}</button>}
        </div>
        <p role="status" className="sr-only">{sending ? t("sendingStatus") : ""}</p>
      </form>
      <details className="access-alt">
        <summary>{t("byMail")}</summary>
        <p className="muted small">{t("byMailHelp")}</p>
        <pre className="request-text" lang="es">{text}</pre>
        <div className="copy-row">
          {supportEmail && (
            <a className="button" href={accessRequestMailto(supportEmail, company, text, providerRequestText)}>
              <Mail size={16} aria-hidden="true" /> {t("writeTo", { email: supportEmail })}
            </a>
          )}
          <CopyButton value={text} label={t("copyRequest")} />
        </div>
      </details>
    </section>
  );
}
