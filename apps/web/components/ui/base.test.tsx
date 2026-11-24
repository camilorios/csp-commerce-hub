import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { useState } from "react";
import { render } from "../../test/intl";
import { expectNoAxeViolations } from "../../test/axe";
import { Callout } from "./Callout";
import { FilterChips } from "./FilterChips";
import { KpiCard, KpiGrid } from "./KpiCard";
import { PageHeader } from "./PageHeader";
import { StatusBadge, statusTones } from "./StatusBadge";
import { Stepper, stepStates } from "./Stepper";

// CSPHUB-UI-02: base components of the console v2.
describe("PageHeader", () => {
  it("shows breadcrumbs, one h1, the context line and the actions", async () => {
    const { container } = render(
      <PageHeader title="Facturación" crumbs={[{ label: "Consola", href: "/portal/admin" }, { label: "Facturación" }]}
        context={<p>Octubre 2026</p>} actions={<button>Exportar</button>} />,
    );
    const nav = screen.getByRole("navigation", { name: "Ruta de navegación" });
    expect(within(nav).getByRole("link", { name: "Consola" })).toHaveAttribute("href", "/portal/admin");
    expect(within(nav).getByText("Facturación")).toHaveAttribute("aria-current", "page");
    expect(screen.getByRole("heading", { level: 1, name: "Facturación" })).toBeInTheDocument();
    expect(screen.getByText("Octubre 2026")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Exportar" })).toBeInTheDocument();
    await expectNoAxeViolations(container);
  });
});

describe("KpiCard", () => {
  it("labels the period, keeps the definition in the tooltip and says the delta in text", async () => {
    const { container } = render(
      <KpiGrid label="Indicadores">
        <KpiCard label="Pedidos por aprobar" period="hoy" value="3" delta="+1 desde ayer" definition="Pedidos en revisión del partner" href="/portal/admin/approvals" />
        <KpiCard label="Diferencia" period="octubre" value="USD 12.00" tone="err" />
      </KpiGrid>,
    );
    const link = screen.getByRole("link", { name: /Pedidos por aprobar\s?· hoy 3 \+1 desde ayer/ });
    expect(link).toHaveAttribute("title", "Pedidos en revisión del partner");
    expect(screen.getByText("USD 12.00")).toBeInTheDocument();
    await expectNoAxeViolations(container);
  });
});

describe("StatusBadge", () => {
  it("keeps the order API and maps every domain to one of five tones", async () => {
    const { container } = render(
      <p>
        <StatusBadge status="ProvisioningFailed" />
        <StatusBadge kind="subscription" status="suspended" />
        <StatusBadge kind="provisioning" status="Succeeded" />
        <StatusBadge kind="reconciliation" status="quantityDiff" />
      </p>,
    );
    expect(screen.getByText("Aprovisionamiento con errores").closest("[data-tone]")).toHaveAttribute("data-tone", "err");
    expect(screen.getByText("Suspendida").closest("[data-tone]")).toHaveAttribute("data-tone", "err");
    expect(screen.getByText("Completado").closest("[data-tone]")).toHaveAttribute("data-tone", "ok");
    expect(screen.getByText("Diferencia de cantidad").closest("[data-tone]")).toHaveAttribute("data-tone", "warn");
    const tones = new Set(Object.values(statusTones).flatMap((m) => Object.values(m)));
    expect([...tones].every((t) => ["ok", "warn", "err", "info", "neutral"].includes(t))).toBe(true);
    await expectNoAxeViolations(container);
  });
});

describe("FilterChips", () => {
  function Chips({ onChange }: { onChange: (k: string) => void }) {
    const [value, setValue] = useState("all");
    return (
      <FilterChips label="Filtrar suscripciones" value={value} onChange={(k) => { setValue(k); onChange(k); }}
        chips={[{ key: "all", label: "Todas", count: 5 }, { key: "renewing", label: "Por renovar", count: 2 }, { key: "suspended", label: "Suspendidas", count: 3 }]} />
    );
  }

  it("is a group of mutually exclusive toggles with counts", async () => {
    const onChange = vi.fn();
    const { container } = render(<Chips onChange={onChange} />);
    const group = screen.getByRole("group", { name: "Filtrar suscripciones" });
    expect(within(group).getByRole("button", { name: "Todas 5" })).toHaveAttribute("aria-pressed", "true");
    await userEvent.click(within(group).getByRole("button", { name: "Por renovar 2" }));
    expect(onChange).toHaveBeenCalledWith("renewing");
    expect(within(group).getByRole("button", { name: "Por renovar 2" })).toHaveAttribute("aria-pressed", "true");
    expect(within(group).getByRole("button", { name: "Todas 5" })).toHaveAttribute("aria-pressed", "false");
    expect(within(group).getAllByRole("button", { pressed: true })).toHaveLength(1);
    await expectNoAxeViolations(container);
  });
});

describe("Callout", () => {
  it("pairs each tone with an icon and announces errors", async () => {
    const { container } = render(
      <>
        <Callout tone="warn" title="Diferencia sin resolver">Bloquea el siguiente paso.</Callout>
        <Callout tone="err" title="Sin permiso GDAP" action={<button>Solicitar acceso</button>} />
        <Callout tone="info">Dato informativo</Callout>
      </>,
    );
    expect(screen.getByRole("alert")).toHaveTextContent("Sin permiso GDAP");
    expect(screen.getAllByRole("note")).toHaveLength(2);
    expect(container.querySelectorAll("svg[aria-hidden='true']")).toHaveLength(3);
    await expectNoAxeViolations(container);
  });
});

describe("Stepper", () => {
  it("marks done, current (aria-current=step) and pending steps in text", async () => {
    const states = stepStates(["import", "reconcile", "review"] as const, (k) => k === "import");
    expect(states).toEqual({ import: "done", reconcile: "current", review: "pending" });
    const { container } = render(
      <Stepper label="Ciclo de facturación" steps={[
        { key: "import", label: "Importar", state: states.import },
        { key: "reconcile", label: "Conciliar", state: states.reconcile },
        { key: "review", label: "Revisar márgenes", state: states.review },
      ]} />,
    );
    const list = screen.getByRole("list", { name: "Ciclo de facturación" });
    const current = within(list).getAllByRole("listitem").find((li) => li.getAttribute("aria-current") === "step")!;
    expect(current).toHaveTextContent("Conciliar");
    expect(current).toHaveTextContent("Paso actual");
    expect(within(list).getAllByText("Completado")).toHaveLength(1);
    await expectNoAxeViolations(container);
  });

  it("never marks a step done after an unfinished one", () => {
    expect(stepStates(["a", "b", "c"] as const, (k) => k !== "b")).toEqual({ a: "done", b: "current", c: "pending" });
  });
});
