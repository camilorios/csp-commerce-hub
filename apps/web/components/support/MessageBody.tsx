"use client";

import { Check, Copy, ExternalLink } from "lucide-react";
import { useTranslations } from "next-intl";
import { useState, type ReactNode } from "react";
import { linkLabel, parseMessage, type Inline } from "./messageFormat";

function ExternalAnchor({ href, children }: { href: string; children: ReactNode }) {
  return <a href={href} target="_blank" rel="noopener noreferrer">{children}</a>;
}

function InlineText({ parts }: { parts: Inline[] }) {
  return (
    <>
      {parts.map((p, i) =>
        p.kind === "link" ? <ExternalAnchor key={i} href={p.href}>{p.href}</ExternalAnchor>
          : p.kind === "code" ? <code key={i}>{p.text}</code>
          : p.text)}
    </>
  );
}

function CodeLine({ text }: { text: string }) {
  const t = useTranslations("supportChat");
  const [copied, setCopied] = useState(false);
  async function copy() {
    try {
      await navigator.clipboard.writeText(text);
      setCopied(true);
      setTimeout(() => setCopied(false), 2000);
    } catch {
      // No clipboard (permissions, insecure context): the command stays selectable.
    }
  }
  return (
    <div className="support-code">
      <pre><code>{text}</code></pre>
      <button type="button" className="icon-button" onClick={() => void copy()} aria-label={copied ? t("copied") : t("copyCommand")} title={copied ? t("copied") : t("copyCommand")}>
        {copied ? <Check size={14} aria-hidden="true" /> : <Copy size={14} aria-hidden="true" />}
      </button>
    </div>
  );
}

/**
 * An answer of the assistant or an agent, organized: paragraphs, real numbered and bulleted lists, commands as copyable
 * code and https links; the sources go to an "Official documentation" block at the end (SUPPORT-02).
 */
export function MessageBody({ text }: { text: string }) {
  const t = useTranslations("supportChat");
  const { blocks, links } = parseMessage(text);
  return (
    <div className="support-rich">
      {blocks.map((block, i) => {
        switch (block.kind) {
          case "paragraph":
            return (
              <p key={i}>
                {block.lines.map((line, j) => <span key={j}>{j > 0 && <br />}<InlineText parts={line} /></span>)}
              </p>
            );
          case "ordered":
            return <ol key={i} start={block.start}>{block.items.map((item, j) => <li key={j}><InlineText parts={item} /></li>)}</ol>;
          case "bullets":
            return <ul key={i}>{block.items.map((item, j) => <li key={j}><InlineText parts={item} /></li>)}</ul>;
          default:
            return <CodeLine key={i} text={block.text} />;
        }
      })}
      {links.length > 0 && (
        <nav className="support-docs" aria-label={t("docs")}>
          <span className="support-docs-title">{t("docs")}</span>
          <ul>
            {links.map((href) => {
              const { title, domain } = linkLabel(href);
              return (
                <li key={href}>
                  <ExternalAnchor href={href}>
                    <ExternalLink size={13} aria-hidden="true" />
                    <span>{title ?? domain}</span>
                    {title && <span className="support-docs-domain">{domain}</span>}
                  </ExternalAnchor>
                </li>
              );
            })}
          </ul>
        </nav>
      )}
    </div>
  );
}
