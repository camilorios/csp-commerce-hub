/**
 * Light formatter for support answers (SUPPORT-02). The assistant writes plain text (short paragraphs, numbered steps,
 * dash lists, commands on their own line and "Más información: <URL>" lines); this turns it into a small, typed block
 * structure that the chat renders as React elements. Nothing from the model is ever treated as HTML: every value here
 * is a plain string that React escapes, and only https URLs become links.
 */

export type Inline = { kind: "text"; text: string } | { kind: "link"; href: string } | { kind: "code"; text: string };

export type Block =
  | { kind: "paragraph"; lines: Inline[][] }
  | { kind: "ordered"; start: number; items: Inline[][] }
  | { kind: "bullets"; items: Inline[][] }
  | { kind: "code"; text: string };

export type ParsedMessage = { blocks: Block[]; links: string[] };

/** https only, without trailing punctuation or closing brackets. */
export const URL_PATTERN = /(https:\/\/[^\s<>()"'`]+[^\s<>()"'`.,;:!?»])/g;

const MORE_INFO = /^\s*(?:más información|mas información|más info|more information|learn more)\s*:\s*(.*)$/i;
const ORDERED = /^\s*(\d{1,2})[.)]\s+(.+)$/;
const BULLET = /^\s*[-•*–]\s+(.+)$/;
const FENCE = /^\s*```/;
const WHOLE_CODE = /^\s*`([^`]+)`\s*$/;
/** A PowerShell cmdlet (Verb-Noun), the Azure CLI or a usual admin tool at the start of its own line. */
const COMMAND =
  /^\s*(?:PS>\s*|\$\s+)?(?:(?:Get|Set|New|Remove|Add|Connect|Disconnect|Install|Import|Export|Update|Enable|Disable|Start|Stop|Restart|Grant|Revoke|Invoke|Test|Register|Unregister|Search|Clear|Move|Restore|Resume|Suspend|Uninstall)-[A-Z][A-Za-z0-9]+(?:\s|$)|(?:az|azcopy|azd|winget|dsregcmd|gpupdate|ipconfig|nslookup|Resolve-DnsName|pwsh|m365)(?:\s|$))/;

/** True for a string that is a well-formed https URL (never javascript:, data:, http: or relative). */
export function isSafeUrl(value: string): boolean {
  try {
    return new URL(value).protocol === "https:";
  } catch {
    return false;
  }
}

/** Splits one line into text, https links and `inline code`. */
export function parseInline(line: string): Inline[] {
  const out: Inline[] = [];
  const push = (part: Inline) => {
    const last = out[out.length - 1];
    if (part.kind === "text" && last?.kind === "text") last.text += part.text;
    else if (part.kind !== "text" || part.text) out.push(part);
  };
  line.split(/(`[^`\n]+`)/).forEach((chunk, i) => {
    if (i % 2 === 1) {
      push({ kind: "code", text: chunk.slice(1, -1) });
      return;
    }
    chunk.split(URL_PATTERN).forEach((part, j) => {
      push(j % 2 === 1 && isSafeUrl(part) ? { kind: "link", href: part } : { kind: "text", text: part });
    });
  });
  return out;
}

function linksIn(line: string): string[] {
  return (line.match(URL_PATTERN) ?? []).filter(isSafeUrl);
}

const PUNCTUATION_ONLY = /^[.,;:!?]+$/;
const STARTS_MID_SENTENCE = /^(?:\p{Ll}|[.,;:!?)»%])/u;
/** A line that ends on a comma or a connecting word cannot end a paragraph. */
const ENDS_MID_SENTENCE = /(?:,|(?:^|\s)(?:de|del|la|las|el|los|un|una|unos|unas|en|a|al|con|sin|por|para|y|e|o|u|que|como|entre|of|the|an|to|and|or|in|for|with))$/u;

/**
 * Repairs an answer that reached the chat broken into pieces (SUPPORT-03): with web search the model's text arrived in
 * several blocks, the cited passages in their own, and a sentence could end up split over paragraphs ("tienen un límite
 * de" / "300 usuarios" / ". Puedes…") or leave lines with only a period. Lines with only punctuation join the line
 * before; a line that starts in lowercase or with punctuation, or follows a line that ends mid-sentence, joins the line
 * before unless it starts a list, a command or a source line; repeated blank lines collapse into one, and dash items
 * separated by a blank line stay one list. Fenced code stays
 * as written.
 */
export function normalizeAnswer(text: string): string {
  const out: string[] = [];
  let joinable = -1; // index in `out` of the last text line a fragment may join
  let fence = false;
  for (const raw of text.replace(/\r\n?/g, "\n").split("\n")) {
    const line = raw.replace(/\s+$/, "");
    const trimmed = line.trim();
    if (fence || FENCE.test(line)) {
      if (FENCE.test(line)) fence = !fence;
      out.push(raw);
      joinable = -1;
      continue;
    }
    if (!trimmed) {
      if (out.length > 0 && out[out.length - 1] !== "") out.push("");
      continue;
    }
    if (PUNCTUATION_ONLY.test(trimmed)) {
      if (joinable >= 0) {
        out[joinable] = out[joinable] + trimmed;
        out.length = joinable + 1;
      }
      continue;
    }
    const structural = ORDERED.test(line) || BULLET.test(line) || MORE_INFO.test(line) || WHOLE_CODE.test(line) || COMMAND.test(line) || /^https:\/\//i.test(trimmed);
    if (!structural && joinable >= 0 && (STARTS_MID_SENTENCE.test(trimmed) || ENDS_MID_SENTENCE.test(out[joinable]))) {
      out[joinable] = /^[.,;:!?)»%]/.test(trimmed) ? out[joinable] + trimmed : `${out[joinable]} ${trimmed}`;
      out.length = joinable + 1;
      continue;
    }
    // Dash items separated by a blank line are still one list.
    if (BULLET.test(line) && out[out.length - 1] === "" && BULLET.test(out[out.length - 2] ?? "")) out.pop();
    out.push(line);
    joinable = MORE_INFO.test(line) || WHOLE_CODE.test(line) || COMMAND.test(line) ? -1 : out.length - 1;
  }
  while (out.length > 0 && out[out.length - 1] === "") out.pop();
  return out.join("\n");
}

export function parseMessage(text: string): ParsedMessage {
  const blocks: Block[] = [];
  const links: string[] = [];
  const addLinks = (found: string[]) => found.forEach((l) => { if (!links.includes(l)) links.push(l); });
  let fence: string[] | null = null;
  const last = () => blocks[blocks.length - 1];
  let open = false; // whether the last block may still grow (no blank line since)

  for (const raw of normalizeAnswer(text).split("\n")) {
    const line = raw.replace(/\s+$/, "");
    if (fence) {
      if (FENCE.test(line)) {
        blocks.push({ kind: "code", text: fence.join("\n") });
        fence = null;
        open = false;
      } else {
        fence.push(raw);
      }
      continue;
    }
    if (FENCE.test(line)) {
      fence = [];
      continue;
    }
    if (!line.trim()) {
      open = false;
      continue;
    }
    const more = MORE_INFO.exec(line);
    if (more && linksIn(more[1]).length > 0) {
      // Source lines move to the "official documentation" block at the end of the answer.
      addLinks(linksIn(more[1]));
      open = false;
      continue;
    }
    addLinks(linksIn(line));
    const whole = WHOLE_CODE.exec(line);
    if (whole || COMMAND.test(line)) {
      blocks.push({ kind: "code", text: whole ? whole[1] : line.trim() });
      open = false;
      continue;
    }
    const ordered = ORDERED.exec(line);
    if (ordered) {
      const current = last();
      if (current?.kind === "ordered" && (open || Number(ordered[1]) === current.start + current.items.length)) {
        current.items.push(parseInline(ordered[2]));
      } else {
        blocks.push({ kind: "ordered", start: Number(ordered[1]), items: [parseInline(ordered[2])] });
      }
      open = true;
      continue;
    }
    const bullet = BULLET.exec(line);
    if (bullet) {
      const current = last();
      if (current?.kind === "bullets" && open) current.items.push(parseInline(bullet[1]));
      else blocks.push({ kind: "bullets", items: [parseInline(bullet[1])] });
      open = true;
      continue;
    }
    const current = last();
    if (current?.kind === "paragraph" && open) current.lines.push(parseInline(line.trim()));
    else blocks.push({ kind: "paragraph", lines: [parseInline(line.trim())] });
    open = true;
  }
  if (fence) blocks.push({ kind: "code", text: fence.join("\n") });
  return { blocks, links };
}

/** What a documentation link is called in the list: the page's last path segment in words, and its domain. */
export function linkLabel(href: string): { title: string | null; domain: string } {
  const url = new URL(href);
  const domain = url.hostname.replace(/^www\./, "");
  const segment = url.pathname.split("/").filter(Boolean).pop();
  if (!segment || /^[a-z]{2}-[a-z]{2}$/i.test(segment)) return { title: null, domain };
  let words: string;
  try {
    words = decodeURIComponent(segment);
  } catch {
    words = segment;
  }
  words = words.replace(/\.(aspx|html?|md)$/i, "").replace(/[-_]+/g, " ").trim();
  if (!words) return { title: null, domain };
  const title = words.charAt(0).toUpperCase() + words.slice(1);
  return { title: title.length > 70 ? title.slice(0, 69) + "…" : title, domain };
}
