import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { expectNoAxeViolations } from "../../test/axe";
import { operator, order, ORG } from "../../test/fixtures";
import { render } from "../../test/intl";
import type { CatalogItem, Me, Order } from "../../lib/types";
import { blockedReason, cyclesOf, emptySelection, lineEstimate, sellableGroups, termsOf } from "../../lib/newSale";

const item = (over: Partial<CatalogItem>): CatalogItem => ({
  id: "bp-y-m", sku: "BP-P1Y-M", name: "Microsoft 365 Business Premium", description: null, categoryId: "cat", kind: "Microsoft365License",
  termDuration: "P1Y", billingCycle: "monthly", minQuantity: 1, maxQuantity: 300,
  price: { unitPriceUsd: 22, localCurrency: null, unitPriceLocal: null, exchangeRate: null, exchangeRateDate: null },
  badge: null, bestFor: null, highlights: [], isFeatured: false, isQuoteOnly: false, productKey: "CFQ7TTC0LCHC:0002", ...over,
});
const catalog = [
  item({}),
  item({ id: "bp-y-a", sku: "BP-P1Y-A", billingCycle: "annual", price: { unitPriceUsd: 264, localCurrency: null, unitPriceLocal: null, exchangeRate: null, exchangeRateDate: null } }),
  item({ id: "bp-m-m", sku: "BP-P1M-M", termDuration: "P1M", price: { unitPriceUsd: 26.4, localCurrency: null, unitPriceLocal: null, exchangeRate: null, exchangeRateDate: null } }),
  item({ id: "ex", sku: "EX-P1", name: "Exchange Online (Plan 1)", productKey: "CFQ7TTC0LH16:0001", price: { unitPriceUsd: 4.8, localCurrency: null, unitPriceLocal: null, exchangeRate: null, exchangeRateDate: null } }),
  item({ id: "pro", sku: "PRO-SVC", name: "Migración asistida", productKey: "SVC:1", isQuoteOnly: true }),
];

const member: Me = { ...operator, organizations: [{ id: ORG, name: "Contoso", role: "CustomerAdmin" }] };
const state = vi.hoisted(() => ({ me: null as unknown as Me }));
const draft = order({ id: "d1", status: "Draft", lines: [], totalsByCycle: [], estimatedMonthlyUsd: 0 });
const withLine: Order = order({
  id: "d1", status: "Draft",
  lines: [{ id: "new-line", kind: "NewSubscription", catalogItemId: "bp-y-m", targetSubscriptionId: null, quantity: 5, previousQuantity: null, unitPriceUsd: 22, lineTotalUsd: 110,
    itemName: "Microsoft 365 Business Premium", sku: "BP-P1Y-M", termDuration: "P1Y", billingCycle: "monthly" }],
  totalsByCycle: [{ billingCycle: "monthly", totalUsd: 110 }], estimatedMonthlyUsd: 110,
});
const api = {
  allCatalog: vi.fn(async () => catalog),
  myDraft: vi.fn(async () => draft),
  addItem: vi.fn(async () => withLine),
  removeLine: vi.fn(async () => draft),
  updateLineQuantity: vi.fn(async () => draft),
  submit: vi.fn(async (o: Order) => ({ ...o, status: "PendingPartnerReview" as const })),
};
vi.mock("../../lib/session", () => ({ useSession: () => ({ api, me: state.me, organizationId: null }) }));

const { NewSaleWizard } = await import("./NewSaleWizard");

const withQuery = ({ children }: { children: ReactNode }) => (
  <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{children}</QueryClientProvider>
);
const setup = (me: Me) => { state.me = me; return render(<NewSaleWizard />, { wrapper: withQuery }); };
const next = () => screen.getByRole("button", { name: /^(Continuar|Agregar y revisar)$/ });

beforeEach(() => vi.clearAllMocks());

// CSPHUB-UI Fase 2 · Nueva venta.
describe("NewSaleWizard", () => {
  it("walks customer → product and plan → quantity and billing frequency → review, with the summary and the step marked", async () => {
    const { container } = setup(member);
    const stepper = screen.getByRole("list", { name: "Pasos de la venta" });
    expect(within(stepper).getByText("Cliente").closest("li")).toHaveAttribute("aria-current", "step");
    // «Continuar» is disabled and says why.
    expect(next()).toBeDisabled();
    expect(next()).toHaveAccessibleDescription("Elige un cliente para continuar.");
    await expectNoAxeViolations(container);

    await userEvent.click(screen.getByRole("radio", { name: /Contoso/ }));
    await userEvent.click(next());
    expect(screen.getByRole("heading", { level: 2, name: /Paso 2 de 4 · Producto y plan/ })).toHaveFocus();
    // Quote-only services are not sold here.
    expect(await screen.findByRole("radio", { name: /Microsoft 365 Business Premium/ })).toBeInTheDocument();
    expect(screen.queryByRole("radio", { name: /Migración asistida/ })).not.toBeInTheDocument();
    expect(screen.getByRole("note")).toHaveTextContent(/Disponibilidad/);
    await userEvent.click(screen.getByRole("radio", { name: /Microsoft 365 Business Premium/ }));
    const plan = screen.getByRole("group", { name: /Plan/ });
    expect(within(plan).getByRole("radio", { name: "Anual" })).toBeChecked();
    expect(within(plan).getByRole("radio", { name: "Mensual" })).toBeInTheDocument();
    await expectNoAxeViolations(container);
    await userEvent.click(next());

    const frequency = screen.getByRole("group", { name: "Frecuencia de cobro" });
    expect(within(frequency).getByRole("radio", { name: /^Mensual/ })).toBeChecked();
    expect(within(frequency).getByRole("radio", { name: /Pago total por adelantado/ })).toBeInTheDocument();
    const quantity = screen.getByRole("textbox", { name: "Cantidad de licencias" });
    await userEvent.clear(quantity);
    await userEvent.type(quantity, "5");
    const summary = screen.getByRole("complementary", { name: "Resumen de la venta" });
    expect(within(summary).getByText("Contoso")).toBeInTheDocument();
    expect(within(summary).getByText(/110\.00/)).toBeInTheDocument();
    await expectNoAxeViolations(container);
    await userEvent.click(next());

    expect(api.myDraft).toHaveBeenCalledWith(ORG);
    expect(api.addItem).toHaveBeenCalledWith(draft, "bp-y-m", 5);
    expect(await screen.findByRole("heading", { level: 2, name: /Revisión y confirmación/ })).toHaveFocus();
    expect(screen.getByRole("table", { name: "Líneas del pedido" })).toHaveTextContent(/esta venta/);
    expect(screen.getByText("Período de gracia de 6 días para cancelar")).toBeInTheDocument();
    expect(screen.getByText(/Otra persona del partner debe aprobarlo/)).toBeInTheDocument();
    const send = screen.getByRole("button", { name: "Enviar pedido" });
    expect(send).toBeDisabled();
    expect(send).toHaveAccessibleDescription("Marca la casilla de confirmación para enviar el pedido.");
    await expectNoAxeViolations(container);
    await userEvent.click(screen.getByLabelText(/Confirmo la compra y acepto las condiciones de cobro/));
    await userEvent.click(send);
    expect(api.submit).toHaveBeenCalledWith(withLine, true);
    expect(await screen.findByRole("heading", { name: /Pedido ORD-20261019-ABCDEF12 enviado/ })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Ir a Aprobaciones" })).toHaveAttribute("href", "/portal/admin/approvals");
  });

  it("going back from the review removes the line it added to the customer's cart", async () => {
    setup(member);
    await userEvent.click(screen.getByRole("radio", { name: /Contoso/ }));
    await userEvent.click(next());
    await userEvent.click(await screen.findByRole("radio", { name: /Exchange Online/ }));
    await userEvent.click(next());
    await userEvent.click(next());
    await screen.findByRole("heading", { level: 2, name: /Revisión/ });
    await userEvent.click(screen.getByRole("button", { name: "Atrás" }));
    expect(api.removeLine).toHaveBeenCalledWith(withLine, "new-line");
    expect(await screen.findByRole("heading", { level: 2, name: /Cantidad y frecuencia de cobro/ })).toBeInTheDocument();
  });

  it("shows the API error in a callout and stays on the step", async () => {
    api.addItem.mockRejectedValueOnce(new Error("El producto ya no está disponible."));
    setup(member);
    await userEvent.click(screen.getByRole("radio", { name: /Contoso/ }));
    await userEvent.click(next());
    await userEvent.click(await screen.findByRole("radio", { name: /Exchange Online/ }));
    await userEvent.click(next());
    await userEvent.click(next());
    expect(await screen.findByRole("alert")).toHaveTextContent("El producto ya no está disponible.");
    expect(screen.getByRole("heading", { level: 2, name: /Cantidad y frecuencia de cobro/ })).toBeInTheDocument();
  });

  it("explains why there is no customer to choose when the user is not a member of any", async () => {
    const { container } = setup(operator);
    expect(screen.getByText("Tu usuario no es miembro de ningún cliente")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Ir a Clientes y accesos" })).toHaveAttribute("href", "/portal/admin/organizations");
    expect(next()).toBeDisabled();
    await expectNoAxeViolations(container);
  });

  it("offers a retry when the catalog fails to load", async () => {
    api.allCatalog.mockRejectedValueOnce(new Error("Sin conexión"));
    setup(member);
    await userEvent.click(screen.getByRole("radio", { name: /Contoso/ }));
    await userEvent.click(next());
    expect(await screen.findByRole("alert")).toHaveTextContent("No se pudo cargar el catálogo del cliente");
    await userEvent.click(screen.getByRole("button", { name: "Reintentar" }));
    await waitFor(() => expect(api.allCatalog).toHaveBeenCalledTimes(2));
  });
});

describe("new sale rules", () => {
  const groups = sellableGroups(catalog);
  const bp = groups.find((g) => g.key === "CFQ7TTC0LCHC:0002")!;
  it("groups the variants, leaves quote-only services out and orders plans and billing frequencies", () => {
    expect(groups.map((g) => g.key)).toEqual(["CFQ7TTC0LCHC:0002", "CFQ7TTC0LH16:0001"]);
    expect(termsOf(bp)).toEqual(["P1M", "P1Y"]);
    expect(cyclesOf(bp, "P1Y").map((v) => v.billingCycle)).toEqual(["monthly", "annual"]);
  });
  it("says why a step cannot continue", () => {
    expect(blockedReason("customer", emptySelection, null)).toBe("customer");
    expect(blockedReason("product", { ...emptySelection, organizationId: ORG }, null)).toBe("product");
    expect(blockedReason("quantity", { ...emptySelection, quantity: 0 }, catalog[0])).toBe("quantityRange");
    expect(blockedReason("quantity", { ...emptySelection, quantity: 3 }, catalog[0])).toBeNull();
    expect(lineEstimate(catalog[0], 5)).toBe(110);
    expect(lineEstimate(null, 5)).toBeNull();
  });
});
