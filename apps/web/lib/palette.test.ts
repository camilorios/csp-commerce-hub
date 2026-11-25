import { describe, expect, it } from "vitest";
import { order } from "../test/fixtures";
import { matches, paletteResults, PALETTE_LIMIT, type PaletteInput } from "./palette";

const base: PaletteInput = {
  query: "",
  sections: [
    { href: "/portal", label: "Inicio", console: false },
    { href: "/portal/admin", label: "Resumen", console: true },
    { href: "/portal/admin/approvals", label: "Aprobaciones", console: true },
  ],
  preferConsole: true,
  partnerCustomers: null,
  ownCompanies: [{ id: "c1", name: "Contoso", role: "CustomerAdmin" }],
  orders: [],
  queue: [],
  subscriptions: [],
  labels: { companyHint: "empresa", customerHint: "cliente", queueHint: "por aprobar", sectionConsole: "Consola", sectionPortal: "Portal" },
};

// CSPHUB-UI Fase 2 · Ctrl K results.
describe("palette results", () => {
  it("matches every word, ignoring accents and case", () => {
    expect(matches("Microsoft 365 Básico", "basico 365")).toBe(true);
    expect(matches("Microsoft 365 Básico", "e3")).toBe(false);
  });

  it("shows only sections without a query, console first in the console", () => {
    const groups = paletteResults(base);
    expect(groups.map((g) => g.kind)).toEqual(["navigation"]);
    expect(groups[0].items.map((i) => i.href)).toEqual(["/portal/admin", "/portal/admin/approvals", "/portal"]);
    expect(paletteResults({ ...base, preferConsole: false })[0].items[0].href).toBe("/portal");
  });

  it("needs two characters for records and keeps the group order", () => {
    const input = { ...base, ownCompanies: [{ id: "c1", name: "Contoso", role: "CustomerAdmin" as const }], orders: [order({ number: "ORD-1-CO" })] };
    const kinds = (query: string) => paletteResults({ ...input, query }).map((g) => g.kind).filter((k) => k !== "navigation");
    expect(kinds("c")).toEqual([]);
    expect(kinds("co")).toEqual(["customers", "orders"]);
  });

  it("switches company for the user's own companies and their orders", () => {
    const [customers] = paletteResults({ ...base, query: "conto" });
    expect(customers.items[0]).toMatchObject({ href: "/portal", organizationId: "c1" });
    const orders = paletteResults({ ...base, preferConsole: false, query: "ABCDEF", orders: [order({})] }).find((g) => g.kind === "orders")!;
    expect(orders.items[0]).toMatchObject({ href: "/portal/orders/order-1" });
  });

  it("sends review-queue orders to Approvals in the console, without duplicates, at most five", () => {
    const queue = Array.from({ length: 7 }, (_, i) => order({ id: `q${i}`, number: `ORD-2026-Q${i}` }));
    const groups = paletteResults({ ...base, query: "ORD-2026", queue, orders: [queue[0]] });
    const orders = groups.find((g) => g.kind === "orders")!;
    expect(orders.items).toHaveLength(PALETTE_LIMIT);
    expect(orders.items[0]).toMatchObject({ href: "/portal/admin/approvals", hint: "por aprobar" });
    expect(new Set(orders.items.map((i) => i.key)).size).toBe(PALETTE_LIMIT);
  });

  it("lists only the partner customers that match the query, even if the API answers all of them", () => {
    const all = ["Contoso Demo S.A.", "Fabrikam Ltda.", "Northwind Traders", "Tailspin Toys"].map((name, i) => ({
      id: `o${i}`, name, partnerCenterTenantId: `00000000-0000-4000-8000-00000000000${i}`,
    })) as unknown as NonNullable<PaletteInput["partnerCustomers"]>;
    const customers = (query: string) =>
      paletteResults({ ...base, ownCompanies: [], partnerCustomers: all, query }).find((g) => g.kind === "customers")?.items.map((i) => i.label) ?? [];
    expect(customers("contoso")).toEqual(["Contoso Demo S.A."]);
    expect(customers("CONTÓSO demo")).toEqual(["Contoso Demo S.A."]);
    expect(customers("00000000-0000-4000-8000-000000000002")).toEqual(["Northwind Traders"]);
    expect(customers("zzz")).toEqual([]);
  });
});
