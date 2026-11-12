import { screen, within } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { render } from "../../test/intl";
import { MessageBody } from "./MessageBody";
import { isSafeUrl, linkLabel, normalizeAnswer, parseInline, parseMessage } from "./messageFormat";

const answer = [
  "Puedes convertirlo desde el Centro de administración de Exchange.",
  "",
  "1. Entra a Destinatarios > Buzones.",
  "2. Elige «Convertir en buzón compartido».",
  "",
  "3. Asigna los permisos.",
  "",
  "Por PowerShell:",
  "Set-Mailbox -Identity ventas@contoso.com -Type Shared",
  "",
  "- El buzón debe pesar menos de 50 GB.",
  "- Con retención por litigio necesita licencia.",
  "",
  "Más información: https://learn.microsoft.com/es-es/microsoft-365/admin/email/convert-user-mailbox-to-shared-mailbox",
].join("\n");

describe("support answer format (SUPPORT-02)", () => {
  it("splits paragraphs, numbered and dash lists, and commands on their own line", () => {
    const { blocks, links } = parseMessage(answer);

    expect(blocks.map((b) => b.kind)).toEqual(["paragraph", "ordered", "paragraph", "code", "bullets"]);
    // Numbering that goes on after a blank line is still one list.
    expect(blocks[1]).toMatchObject({ kind: "ordered", start: 1 });
    expect(blocks[1].kind === "ordered" && blocks[1].items).toHaveLength(3);
    expect(blocks[3]).toEqual({ kind: "code", text: "Set-Mailbox -Identity ventas@contoso.com -Type Shared" });
    expect(blocks[4].kind === "bullets" && blocks[4].items).toHaveLength(2);
    // The source line leaves the body and becomes the documentation link.
    expect(links).toEqual(["https://learn.microsoft.com/es-es/microsoft-365/admin/email/convert-user-mailbox-to-shared-mailbox"]);
  });

  it("recognizes Azure CLI, backticked lines, fenced blocks and inline code", () => {
    const { blocks } = parseMessage("az vm list -o table\n`Get-MgUser -All`\n```\nConnect-ExchangeOnline\nGet-Mailbox\n```\nUsa `-WhatIf` antes.");

    expect(blocks).toEqual([
      { kind: "code", text: "az vm list -o table" },
      { kind: "code", text: "Get-MgUser -All" },
      { kind: "code", text: "Connect-ExchangeOnline\nGet-Mailbox" },
      { kind: "paragraph", lines: [[{ kind: "text", text: "Usa " }, { kind: "code", text: "-WhatIf" }, { kind: "text", text: " antes." }]] },
    ]);
  });

  it("links only https URLs, without the trailing punctuation, and collects them once", () => {
    const parts = parseInline("Ver https://learn.microsoft.com/azure/. o (https://portal.azure.com) y http://inseguro.test");
    const { links } = parseMessage("Ver https://learn.microsoft.com/a\nOtra vez https://learn.microsoft.com/a\nMás información: https://learn.microsoft.com/a");

    expect(parts.filter((p) => p.kind === "link").map((p) => p.kind === "link" && p.href)).toEqual(["https://learn.microsoft.com/azure/", "https://portal.azure.com"]);
    expect(parts[parts.length - 1]).toEqual({ kind: "text", text: ") y http://inseguro.test" });
    expect(links).toEqual(["https://learn.microsoft.com/a"]);
    expect(["https://a.test", "http://a.test", "javascript:alert(1)", "data:text/html,x", "//a.test"].map(isSafeUrl)).toEqual([true, false, false, false, false]);
  });

  it("names documentation links by their page and domain", () => {
    expect(linkLabel("https://learn.microsoft.com/es-es/entra/identity/authentication/howto-mfa-getstarted"))
      .toEqual({ title: "Howto mfa getstarted", domain: "learn.microsoft.com" });
    expect(linkLabel("https://admin.microsoft.com/")).toEqual({ title: null, domain: "admin.microsoft.com" });
    expect(linkLabel("https://www.microsoft.com/es-es")).toEqual({ title: null, domain: "microsoft.com" });
  });

  it("renders lists, copyable commands and an official documentation block as React elements", () => {
    render(<MessageBody text={answer} />);

    expect(screen.getAllByRole("list")).toHaveLength(3);
    expect(screen.getAllByRole("listitem").length).toBeGreaterThanOrEqual(6);
    expect(screen.getByText("Set-Mailbox -Identity ventas@contoso.com -Type Shared").closest("pre")).not.toBeNull();
    expect(screen.getByRole("button", { name: "Copiar comando" })).toBeInTheDocument();
    const docs = screen.getByRole("navigation", { name: "Documentación oficial" });
    const link = within(docs).getByRole("link", { name: /Convert user mailbox to shared mailbox/ });
    expect(link).toHaveAttribute("href", "https://learn.microsoft.com/es-es/microsoft-365/admin/email/convert-user-mailbox-to-shared-mailbox");
    expect(link).toHaveAttribute("target", "_blank");
    expect(link).toHaveAttribute("rel", "noopener noreferrer");
    expect(screen.queryByText(/Más información/)).not.toBeInTheDocument();
  });

  it("shows markup and dangerous links from the model as text", () => {
    const { container } = render(
      <MessageBody text={'<script>alert("x")</script>\n<img src=x onerror=alert(1)>\n[clic](javascript:alert(1))\nMás información: javascript:alert(1)'} />,
    );

    expect(container.querySelector("script, img")).toBeNull();
    expect(container.textContent).toContain('<script>alert("x")</script>');
    expect(container.textContent).toContain("<img src=x onerror=alert(1)>");
    expect(container.textContent).toContain("[clic](javascript:alert(1))");
    expect(container.textContent).toContain("Más información: javascript:alert(1)");
    expect(screen.queryByRole("link")).not.toBeInTheDocument();
    expect(screen.queryByRole("navigation")).not.toBeInTheDocument();
  });
});

/** The broken answer of the screenshot: cited passages split into paragraphs and lines with only a period. */
const fragmented = [
  "Business Premium incluye:",
  "",
  "- Microsoft Defender for Office 365 Plan 1",
  "",
  ".",
  "",
  "- Protección de la información, como",
  "",
  "etiquetas de confidencialidad, prevención de pérdida de datos (DLP) y cifrado de mensajes",
  "",
  ".",
  "",
  "",
  "Los dos planes tienen un límite de",
  "",
  "300 usuarios",
  "",
  ". Puedes ver los precios en «Marketplace».",
  "",
  "Más información: https://learn.microsoft.com/microsoft-365/business/microsoft-365-business-faqs",
].join("\n");

describe("fragmented answers (SUPPORT-03)", () => {
  it("joins lone punctuation, lowercase continuations and sentences cut after a connecting word", () => {
    expect(normalizeAnswer(fragmented)).toBe([
      "Business Premium incluye:",
      "",
      "- Microsoft Defender for Office 365 Plan 1.",
      "- Protección de la información, como etiquetas de confidencialidad, prevención de pérdida de datos (DLP) y cifrado de mensajes.",
      "",
      "Los dos planes tienen un límite de 300 usuarios. Puedes ver los precios en «Marketplace».",
      "",
      "Más información: https://learn.microsoft.com/microsoft-365/business/microsoft-365-business-faqs",
    ].join("\n"));
  });

  it("parses the repaired answer into one list and one paragraph and keeps the documentation link", () => {
    const { blocks, links } = parseMessage(fragmented);
    expect(blocks.map((b) => b.kind)).toEqual(["paragraph", "bullets", "paragraph"]);
    expect(blocks[1].kind === "bullets" && blocks[1].items).toHaveLength(2);
    expect(links).toEqual(["https://learn.microsoft.com/microsoft-365/business/microsoft-365-business-faqs"]);
  });

  it("leaves new sentences, lists, commands, fenced code and source lines alone", () => {
    const text = [
      "Revisa la licencia.",
      "",
      "Después asígnala:",
      "1. Entra al centro de administración.",
      "2. Elige el usuario.",
      "Get-MgUser -All",
      "```",
      "  .",
      "foo",
      "```",
      "Más información: https://learn.microsoft.com/a",
    ].join("\n");
    expect(normalizeAnswer(text)).toBe(text);
  });

  it("collapses repeated blank lines and drops a period with nothing before it", () => {
    expect(normalizeAnswer(".\n\nHola.\n\n\n\nAdiós.\n\n")).toBe("Hola.\n\nAdiós.");
  });

  it("renders the screenshot answer without loose periods or split sentences", () => {
    const { container } = render(<MessageBody text={fragmented} />);
    const paragraphs = [...container.querySelectorAll("p")].map((p) => p.textContent);
    expect(paragraphs).toContain("Los dos planes tienen un límite de 300 usuarios. Puedes ver los precios en «Marketplace».");
    expect(paragraphs.some((p) => p?.trim() === ".")).toBe(false);
    expect(screen.getByRole("link", { name: /Microsoft 365 business faqs/i })).toHaveAttribute("href", "https://learn.microsoft.com/microsoft-365/business/microsoft-365-business-faqs");
  });
});
