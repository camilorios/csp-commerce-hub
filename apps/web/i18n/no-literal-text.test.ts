import { readdirSync, readFileSync, statSync } from "node:fs";
import { join, relative } from "node:path";
import ts from "typescript";
import { describe, expect, it } from "vitest";

/**
 * Guard against new hard-coded UI text (Diagnóstico UX-12): every visible string in JSX (text, user-facing attributes
 * and string branches of expressions like `{ok ? "Sí" : "No"}`) must come from messages/*.json. Strings without letters
 * (symbols such as "—", "·", "→") and technical attributes (className, href, type…) are allowed.
 */
const ROOT = join(__dirname, "..");
const SCANNED = ["app", "components"];

/** Attributes whose value is never shown to people. */
const TECHNICAL = new Set([
  "className", "id", "href", "type", "role", "variant", "inputMode", "autoComplete", "rel", "target", "name", "htmlFor",
  "key", "method", "lang", "accept", "pattern", "src", "encType", "dateTime", "tone", "size", "kind", "align",
  "aria-live", "aria-current", "aria-hidden", "aria-controls", "aria-describedby", "aria-labelledby", "aria-haspopup",
  "aria-sort", "aria-autocomplete", "aria-expanded", "aria-pressed", "aria-invalid", "scope", "status", "action",
  // Values sent to code, not shown: <option value>, section group and URL parameter names, quote source tags.
  "value", "group", "param", "source",
]);

const LETTER = /\p{L}/u;
/** Paths, URLs and code identifiers (PORTAL_API_BASE_URL) are not prose. */
const NOT_PROSE = /^(\/\S*|\S+:\/\/\S*|[A-Z][A-Z0-9_]+|mailto:\S*|[A-Z0-9][A-Z0-9_.:-]*…?)$/;
/** Elements whose text is code, shown as-is in every language. */
const CODE_ELEMENTS = new Set(["code", "kbd", "samp"]);

export interface Finding { file: string; line: number; text: string }

function files(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) return files(path);
    return /\.tsx$/.test(name) && !/\.test\.tsx$/.test(name) ? [path] : [];
  });
}

/** String literals an expression can evaluate to directly (through ?:, &&, ||, ??, parentheses and templates). */
function shownStrings(node: ts.Expression, out: ts.Node[] = []): ts.Node[] {
  if (ts.isStringLiteral(node) || ts.isNoSubstitutionTemplateLiteral(node)) out.push(node);
  else if (ts.isTemplateExpression(node)) out.push(node.head, ...node.templateSpans.map((s) => s.literal));
  else if (ts.isParenthesizedExpression(node)) shownStrings(node.expression, out);
  else if (ts.isConditionalExpression(node)) { shownStrings(node.whenTrue, out); shownStrings(node.whenFalse, out); }
  else if (ts.isBinaryExpression(node) && [ts.SyntaxKind.AmpersandAmpersandToken, ts.SyntaxKind.BarBarToken, ts.SyntaxKind.QuestionQuestionToken].includes(node.operatorToken.kind)) {
    if (node.operatorToken.kind !== ts.SyntaxKind.AmpersandAmpersandToken) shownStrings(node.left, out);
    shownStrings(node.right, out);
  }
  return out;
}

const textOf = (node: ts.Node) => (ts.isJsxText(node) ? node.text : (node as ts.LiteralLikeNode).text).trim();

export function scan(path: string, source = readFileSync(path, "utf8")): Finding[] {
  const sf = ts.createSourceFile(path, source, ts.ScriptTarget.Latest, true, ts.ScriptKind.TSX);
  const findings: Finding[] = [];
  const report = (node: ts.Node) => {
    const text = textOf(node);
    if (!LETTER.test(text) || NOT_PROSE.test(text)) return;
    if (ts.isJsxText(node) && ts.isJsxElement(node.parent) && CODE_ELEMENTS.has(node.parent.openingElement.tagName.getText(sf))) return;
    findings.push({ file: relative(ROOT, path), line: sf.getLineAndCharacterOfPosition(node.getStart(sf)).line + 1, text });
  };
  const visit = (node: ts.Node) => {
    if (ts.isJsxText(node)) report(node);
    else if (ts.isJsxAttribute(node) && node.initializer) {
      const name = node.name.getText(sf);
      if (!TECHNICAL.has(name) && !name.startsWith("data-")) {
        const init = node.initializer;
        if (ts.isStringLiteral(init)) report(init);
        else if (ts.isJsxExpression(init) && init.expression) shownStrings(init.expression).forEach(report);
      }
    } else if (ts.isJsxExpression(node) && node.expression && !ts.isJsxAttribute(node.parent)) {
      shownStrings(node.expression).forEach(report);
    }
    ts.forEachChild(node, visit);
  };
  visit(sf);
  return findings;
}

/** Screens still being moved to the catalogs (stacked PR "i18n: screens"); this list only shrinks. */
const PENDING = new Set<string>([
  "app/portal/admin/approvals/page.tsx",
  "app/portal/admin/billing/page.tsx",
  "app/portal/admin/catalog/page.tsx",
  "app/portal/admin/organizations/page.tsx",
  "app/portal/admin/page.tsx",
  "app/portal/admin/quotes/page.tsx",
  "app/portal/admin/sync/page.tsx",
  "app/portal/admin/use-cases/page.tsx",
  "app/portal/cart/page.tsx",
  "app/portal/catalog/[sku]/page.tsx",
  "app/portal/catalog/compare/page.tsx",
  "app/portal/catalog/page.tsx",
  "app/portal/orders/[id]/page.tsx",
  "app/portal/orders/page.tsx",
  "app/portal/page.tsx",
  "app/portal/solutions/[useCaseId]/page.tsx",
  "app/portal/solutions/page.tsx",
  "app/portal/statements/page.tsx",
  "app/portal/subscriptions/page.tsx",
  "components/AccessRequestPanel.tsx",
  "components/BelowCostApproval.tsx",
  "components/BulkImport.tsx",
  "components/CartSummary.tsx",
  "components/OrderActions.tsx",
  "components/OrderTimeline.tsx",
  "components/PlanCard.tsx",
  "components/PriceListBuilder.tsx",
  "components/ProvisioningPanel.tsx",
  "components/QuoteButton.tsx",
  "components/access-requests/AccessRequestsPanel.tsx",
  "components/catalog-admin/BelowCostPanel.tsx",
  "components/catalog-admin/Categories.tsx",
  "components/catalog-admin/ItemEditor.tsx",
  "components/catalog-admin/NewItemWizard.tsx",
  "components/marketplace/ProductCard.tsx",
  "components/solutions/UseCaseDetail.tsx",
  "components/statements/StatementPdfButton.tsx",
  "components/use-cases-admin/UseCaseEditor.tsx",
]);

describe("no hard-coded UI text in JSX (Diagnóstico UX-12)", () => {
  const all = SCANNED.flatMap((d) => files(join(ROOT, d)));

  it("finds literal text, user-facing attributes and string branches", () => {
    const sample = `export const A = ({ ok }: { ok: boolean }) => (
      <p title="Hola" className="x y" aria-label={ok ? "Sí" : "No"}>Texto {ok && "visible"} {"—"} {t("key")} {\`\${n} días\`} <code>PORTAL_X</code> <Link href="/portal" next={ok ? "/a" : "/b"} /></p>
    );`;
    expect(scan("sample.tsx", sample).map((f) => f.text)).toEqual(["Hola", "Sí", "No", "Texto", "visible", "días"]);
  });

  it("every visible string in app/ and components/ comes from the message catalogs", () => {
    const findings = all.flatMap((f) => scan(f)).filter((f) => !PENDING.has(f.file));
    expect(findings.map((f) => `${f.file}:${f.line} ${JSON.stringify(f.text)}`)).toEqual([]);
  });

  it("the pending list only names files that still have literal text", () => {
    const withText = new Set(all.flatMap((f) => scan(f)).map((f) => f.file));
    expect([...PENDING].filter((f) => !withText.has(f))).toEqual([]);
  });
});
