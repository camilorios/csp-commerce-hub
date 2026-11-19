"use client";

import { Headset, MessageCircle, Minus, RotateCcw, Send } from "lucide-react";
import { useTranslations } from "next-intl";
import { useEffect, useId, useRef, useState, type FormEvent, type KeyboardEvent, type ReactNode } from "react";
import Link from "next/link";
import { useErrorMessage } from "../../lib/i18n";
import { MY_CASES_PATH } from "../../lib/navigation";
import { OPEN_SUPPORT_CHAT_EVENT } from "../../lib/support";
import { useSession } from "../../lib/session";
import { serviceLines, type ServiceLine } from "../../lib/managedServices";
import type { SupportChat as Chat, SupportMessage } from "../../lib/types";
import { MessageBody } from "./MessageBody";
import { URL_PATTERN } from "./messageFormat";

export const MESSAGE_MAX_LENGTH = 4000;
/** How often the chat looks for an agent's answer while a case is open. */
export const AGENT_POLL_MS = 20_000;

/** Suggested questions by technology (SUPPORT-05; keys in `supportChat.suggestions`). */
export const suggestionsByTechnology = {
  Microsoft365: ["licensing", "mailbox", "mfa", "resetPassword"],
  Azure: ["azure", "costs", "vmCreate", "backup"],
} as const satisfies Record<ServiceLine, readonly string[]>;

/** Message text as written, with https links made clickable (the assistant cites Microsoft Learn pages). */
export function linkify(text: string): ReactNode[] {
  return text.split(URL_PATTERN).map((part, i) =>
    i % 2 === 1 ? <a key={i} href={part} target="_blank" rel="noopener noreferrer">{part}</a> : part);
}

/**
 * Floating support chat of the self-service portal (SUPPORT-01). The assistant answers licensing, Microsoft 365
 * administration and Azure questions; what it cannot solve becomes a case and the partner's agents answer in the
 * same thread.
 */
export function SupportChat() {
  const { organizationId } = useSession();
  // Another organization is another conversation: the key starts the chat from scratch.
  return organizationId ? <ChatWidget key={organizationId} organizationId={organizationId} /> : null;
}

function ChatWidget({ organizationId }: { organizationId: string }) {
  const { api, me } = useSession();
  const t = useTranslations("supportChat");
  const errorMessage = useErrorMessage();
  const [open, setOpen] = useState(false);
  const [chat, setChat] = useState<Chat | null>(null);
  const [draft, setDraft] = useState("");
  const [pending, setPending] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [seen, setSeen] = useState(0);
  // SUPPORT-05: the technology picked at the start; the conversation keeps it on the server.
  const [picked, setPicked] = useState<ServiceLine | null>(null);
  const panelId = useId();
  const log = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLTextAreaElement>(null);

  const escalated = chat?.status === "Escalated";
  const technology: ServiceLine | null = picked ?? chat?.technology ?? null;
  const usage = chat?.usage ?? null;
  const limitReached = !escalated && Boolean(usage?.limitReached);
  const messageCount = chat?.messages.length ?? 0;
  const unread = !open && messageCount > seen && chat?.messages[messageCount - 1]?.role === "Agent";

  // Loads the conversation, and with a case open keeps looking for the agent's answer, also while minimized.
  useEffect(() => {
    let cancelled = false;
    // The chat is an aid on every page: a failed background refresh stays silent and the next one retries.
    const load = () => api.supportChat(organizationId).then((loaded) => { if (!cancelled) setChat(loaded); }, () => {});
    void load();
    const timer = escalated ? setInterval(load, AGENT_POLL_MS) : null;
    return () => {
      cancelled = true;
      if (timer) clearInterval(timer);
    };
  }, [api, organizationId, escalated]);

  useEffect(() => {
    if (!open) return;
    const el = log.current;
    if (el) el.scrollTop = el.scrollHeight;
  }, [open, messageCount, pending]);

  useEffect(() => {
    if (open) input.current?.focus();
  }, [open]);

  // SUPPORT-04: «Mis casos» opens the chat to keep writing on a case (or to start a new request).
  useEffect(() => {
    const show = () => setOpen(true);
    window.addEventListener(OPEN_SUPPORT_CHAT_EVENT, show);
    return () => window.removeEventListener(OPEN_SUPPORT_CHAT_EVENT, show);
  }, []);

  /** Minimizing marks what is on screen as read; a later answer from the agent lights the button. */
  function toggle() {
    if (open) setSeen(messageCount);
    setOpen(!open);
  }

  async function run(action: () => Promise<Chat>) {
    setBusy(true);
    setError(null);
    try {
      setChat(await action());
      return true;
    } catch (e) {
      setError(errorMessage(e));
      return false;
    } finally {
      setBusy(false);
      setPending(null);
    }
  }

  async function send(text: string) {
    const message = text.trim();
    if (!message || busy) return;
    if (message.length > MESSAGE_MAX_LENGTH) {
      setError(t("tooLong", { max: MESSAGE_MAX_LENGTH }));
      return;
    }
    setPending(message);
    setDraft("");
    if (!(await run(() => api.sendSupportMessage(organizationId, message, technology)))) setDraft(message);
  }

  function onSubmit(e: FormEvent) {
    e.preventDefault();
    void send(draft);
  }

  function onKeyDown(e: KeyboardEvent<HTMLTextAreaElement>) {
    if (e.key === "Enter" && !e.shiftKey && !e.nativeEvent.isComposing) {
      e.preventDefault();
      void send(draft);
    }
  }

  function startOver() {
    if (!window.confirm(t("confirmNew"))) return;
    void run(() => api.closeSupportChat(organizationId));
  }

  const name = me.name ? t("namePart", { name: me.name.split(" ")[0] }) : "";
  const assistantOn = chat?.assistantAvailable ?? true;

  return (
    <div className="support-chat">
      {open && (
        <section className="support-panel" id={panelId} role="dialog" aria-label={t("title")}>
          <header className="support-head">
            <span className="support-avatar" aria-hidden="true">{escalated ? <Headset size={18} /> : <MessageCircle size={18} />}</span>
            <div className="support-title">
              <strong>{t("title")}</strong>
              <span>
                {chat?.case
                  ? t("subtitleAgentLevel", { number: chat.case.number, status: t(`caseStatus.${chat.case.status}`), level: chat.case.level })
                  : t("subtitleAssistant")}
              </span>
            </div>
            {chat?.conversationId && (
              <button type="button" className="icon-button" onClick={startOver} disabled={busy} aria-label={t("newConversation")} title={t("newConversation")}>
                <RotateCcw size={16} aria-hidden="true" />
              </button>
            )}
            <button type="button" className="icon-button" onClick={toggle} aria-label={t("minimize")} title={t("minimize")}>
              <Minus size={18} aria-hidden="true" />
            </button>
          </header>

          <div className="support-log" ref={log} role="log" aria-live="polite" aria-label={t("messages")}>
            <p className="support-bubble from-assistant">{t(assistantOn ? "welcome" : "welcomeNoAssistant", { name })}</p>
            {messageCount === 0 && !pending && assistantOn && !technology && (
              <div className="support-technology">
                <p className="support-bubble from-assistant">{t("pickTechnology")}</p>
                <div className="support-technology-options" role="group" aria-label={t("technologyLabel")}>
                  {serviceLines.map((line) => (
                    <button key={line} type="button" onClick={() => setPicked(line)}>{t(`technology.${line}`)}</button>
                  ))}
                </div>
              </div>
            )}
            {messageCount === 0 && !pending && assistantOn && technology && (
              <>
                <p className="support-technology-chosen">
                  {t("technologyChosen", { technology: t(`technology.${technology}`) })}{" "}
                  <button type="button" className="link" onClick={() => setPicked(null)}>{t("changeTechnology")}</button>
                </p>
                <ul className="support-suggestions" aria-label={t("suggestionsLabel")}>
                  {suggestionsByTechnology[technology].map((key) => (
                    <li key={key}><button type="button" disabled={busy} onClick={() => void send(t(`suggestions.${key}`))}>{t(`suggestions.${key}`)}</button></li>
                  ))}
                </ul>
              </>
            )}
            {chat?.messages.map((m) => <Bubble key={m.id} message={m} author={t(`author.${m.role}`)} />)}
            {pending && <p className="support-bubble from-customer pending">{pending}</p>}
            {pending && <p className="support-typing" role="status">{escalated || !assistantOn ? t("sending") : t("thinking")}</p>}
            {limitReached && usage?.limitReached && (
              <div className="support-limit" role="status">
                <p className="mt-0">{t(`limit.${usage.limitReached}`)}</p>
                <button type="button" className="primary" disabled={busy} onClick={() => void run(() => api.escalateSupportChat(organizationId, null))}>
                  <Headset size={16} aria-hidden="true" /> {t("talkToAgent")}
                </button>
              </div>
            )}
          </div>

          {error && <p className="alert small support-error" role="alert">{error}</p>}
          <form className="support-form" onSubmit={onSubmit}>
            <label className="sr-only" htmlFor={`${panelId}-input`}>{t("inputLabel")}</label>
            <textarea
              id={`${panelId}-input`} ref={input} rows={2} value={draft} maxLength={MESSAGE_MAX_LENGTH} disabled={busy || limitReached}
              placeholder={escalated ? t("placeholderAgent") : limitReached ? t("placeholderLimit") : t("placeholder")}
              onChange={(e) => setDraft(e.target.value)} onKeyDown={onKeyDown}
            />
            <button type="submit" className="primary icon-button" disabled={busy || limitReached || !draft.trim()} aria-label={t("send")} title={t("send")}>
              <Send size={18} aria-hidden="true" />
            </button>
          </form>
          <footer className="support-foot">
            {escalated ? (
              <>
                <span>{t("agentNotice")}</span>
                {/* SUPPORT-04: the case, its state and its history in «Mis casos». */}
                {chat?.case && <Link href={`${MY_CASES_PATH}/${chat.case.id}`}>{t("seeCase")}</Link>}
              </>
            ) : (
              <>
                {chat?.conversationId && assistantOn && (
                  <button type="button" className="link" disabled={busy} title={t("talkToAgentHint")}
                    onClick={() => void run(() => api.escalateSupportChat(organizationId, null))}>
                    <Headset size={14} aria-hidden="true" /> {t("talkToAgent")}
                  </button>
                )}
                {assistantOn && usage?.remaining != null && !limitReached && (
                  <span className="support-remaining">{t("remaining", { count: usage.remaining })}</span>
                )}
                {assistantOn && <span>{t("disclaimer")}</span>}
              </>
            )}
          </footer>
        </section>
      )}
      <button type="button" className="support-fab" aria-expanded={open} aria-controls={open ? panelId : undefined}
        aria-label={unread ? t("openUnread") : t("open")} onClick={toggle}>
        <MessageCircle size={22} aria-hidden="true" />
        <span className="support-fab-text">{t("open")}</span>
        {unread && <span className="support-dot" aria-hidden="true" />}
      </button>
    </div>
  );
}

function Bubble({ message, author }: { message: SupportMessage; author: string }) {
  if (message.role === "System") return <p className="support-system">{message.body}</p>;
  const mine = message.role === "Customer";
  return (
    <div className={`support-bubble ${mine ? "from-customer" : message.role === "Agent" ? "from-agent" : "from-assistant"}`}>
      {!mine && <span className="support-author">{message.role === "Agent" && message.authorName ? `${author} · ${message.authorName}` : author}</span>}
      {mine ? <span className="support-text">{linkify(message.body)}</span> : <MessageBody text={message.body} />}
    </div>
  );
}
