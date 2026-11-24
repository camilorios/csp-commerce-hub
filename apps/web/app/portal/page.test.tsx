import { screen, within } from "@testing-library/react";
import { render } from "../../test/intl";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { customerAdmin, customerUser, operator, order, USER } from "../../test/fixtures";
import type { CatalogItem, Me, Subscription } from "../../lib/types";

const api = { orders: vi.fn(), customerStatements: vi.fn(), customerHome: vi.fn(), gdapStatus: vi.fn() };
const session: { me: Me } = { me: customerAdmin };
let subscriptions: Subscription[] | null = [];
let catalog: CatalogItem[] | null = [];

const signOut = vi.fn();
const refreshMe = vi.fn();
const replace = vi.fn();
vi.mock("next/navigation", () => ({ useRouter: () => ({ replace, push: vi.fn(), refresh: vi.fn() }) }));
vi.mock("../../lib/session", () => ({ useSession: () => ({ api, me: session.me, signOut, refreshMe, organizationId: session.me.organizations[0]?.id ?? null }) }));
vi.mock("../../components/Providers", () => ({ usePortalConfig: () => ({ brand: { supportEmail: null, name: "Tigo Business" } }) }));
vi.mock("../../lib/queries", () => ({
  useSubscriptions: () => ({ data: subscriptions, error: null, loading: subscriptions === null, reload: () => {} }),
  useCatalog: () => ({ data: catalog, error: null, loading: catalog === null, reload: () => {} }),
}));

const { default: CustomerHome } = await import("./page");

const e3: Subscription = {
  id: "s1", partnerCenterSubscriptionId: "pc-1", offerId: null, offerName: "Microsoft 365 E3", friendlyName: null, productType: null, quantity: 12,
  status: "active", billingCycle: "monthly", termDuration: "P1Y", autoRenewEnabled: true, isTrial: false,
  commitmentEndDate: new Date(Date.now() + 10 * 24 * 3600 * 1000).toISOString(), cancellationAllowedUntilDate: null,
  lastSyncedAt: "2026-11-01T00:00:00Z", missingFromSourceSince: null, minQuantity: null, maxQuantity: null, unitPriceUsd: 36,
  isTermBased: true, awaitingSubscriptionId: false, supportsQuantityChange: true, cancellationWindowHours: 144,
};
const copilot = {
  id: "c1", sku: "M365-COPILOT", name: "Microsoft 365 Copilot", description: null, categoryId: "cat", kind: "Microsoft365License", termDuration: "P1Y",
  billingCycle: "monthly", minQuantity: 1, maxQuantity: 300, badge: null, bestFor: null, highlights: [], isFeatured: false, isQuoteOnly: false,
  productKey: "copilot", price: { unitPriceUsd: 30 },
} as unknown as CatalogItem;

describe("customer home (UX-10)", () => {
  beforeEach(() => {
    replace.mockReset();
    session.me = customerAdmin;
    subscriptions = [e3];
    catalog = [copilot];
    api.orders.mockResolvedValue([
      order({ id: "o1", number: "ORD-1", status: "PendingCustomerApproval", submittedBy: USER, submittedAt: "2026-11-05T00:00:00Z", totalUsd: 432 }),
      order({ id: "o2", number: "ORD-2", status: "Provisioned", submittedAt: "2026-10-01T00:00:00Z" }),
    ]);
    api.customerStatements.mockResolvedValue([]);
    api.customerHome.mockResolvedValue({
      plans: [{ serviceLine: "Microsoft365", planName: "Enterprise", percentOfStatement: 15, since: null }, { serviceLine: "Azure", planName: null, percentOfStatement: null, since: null }],
      licenses: { totalLicenses: 12, activeSubscriptions: 1, hasAzure: false, top: [{ name: "Microsoft 365 E3", quantity: 12 }] },
      cases: { open: 0, recent: [] },
      serviceStatus: { checkedAt: null, services: [], events: [] },
    });
    api.gdapStatus.mockResolvedValue({ enabled: false, state: "Unverified", endsAt: null, autoExtends: false, checkedAt: null });
  });

  it("sends «¿Qué licencia necesito?» and «Comprar» to the Marketplace (SUPPORT-03)", async () => {
    render(<CustomerHome />);

    expect(screen.getByRole("link", { name: "¿Qué licencia necesito?" })).toHaveAttribute("href", "/portal/catalog");
    expect(screen.getByRole("link", { name: "Comprar" })).toHaveAttribute("href", "/portal/catalog");
    await screen.findByRole("region", { name: "Para revisar" });
  });

  it("shows the monthly estimate, renewals, my approvals, recent orders and a recommendation", async () => {
    render(<CustomerHome />);

    const summary = screen.getByRole("region", { name: "Resumen" });
    expect(within(summary).getByText("Licencias activas").parentElement).toHaveTextContent("12");
    expect(within(summary).getByText("Licencias activas").parentElement).toHaveTextContent(/estimado .*432\.00\/mes/);
    expect(within(summary).getByText("Renovaciones en 30 días").parentElement).toHaveTextContent("1");
    expect(await within(summary).findByText("Casos abiertos")).toBeInTheDocument();

    // CSPHUB-UI-12: «Para revisar» joins my approvals and the renewals, each with its state in words.
    const review = await screen.findByRole("region", { name: "Para revisar" });
    expect(within(review).getByRole("link", { name: "Revisar y aprobar el pedido ORD-1" })).toHaveAttribute("href", "/portal/orders/o1");
    expect(within(review).getByText("Espera tu aprobación")).toBeInTheDocument();
    expect(within(review).getByText("Microsoft 365 E3")).toBeInTheDocument();
    expect(within(review).getByText(/En 1[01] días/)).toBeInTheDocument();

    const recent = screen.getByRole("region", { name: "Pedidos recientes" });
    expect(within(recent).getAllByRole("listitem")).toHaveLength(2);

    const recs = screen.getByRole("region", { name: "Recomendado para ti" });
    expect(within(recs).getByText(/Tienes 12 licencias de Microsoft 365 E3/)).toBeInTheDocument();
    expect(within(recs).getByRole("link", { name: /Microsoft 365 Copilot/ })).toHaveAttribute("href", "/portal/catalog/M365-COPILOT");
    expect(screen.getByText("Aún no hay estados de cuenta")).toBeInTheDocument();
  });

  it("shows skeletons while loading and empty states when there is nothing yet", async () => {
    subscriptions = null;
    api.orders.mockReturnValue(new Promise(() => {}));
    const { unmount } = render(<CustomerHome />);
    expect(screen.getAllByRole("status", { name: "Cargando" }).length).toBeGreaterThan(0);
    unmount();

    subscriptions = [];
    api.orders.mockResolvedValue([]);
    render(<CustomerHome />);
    expect(await screen.findByRole("heading", { name: "Aún no hay pedidos" })).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Nada por revisar" })).toBeInTheDocument();
    expect(screen.queryByRole("region", { name: "Recomendado para ti" })).not.toBeInTheDocument();
  });

  it("hides approvals from users who cannot approve", async () => {
    session.me = customerUser;
    render(<CustomerHome />);
    expect(await screen.findByRole("region", { name: "Pedidos recientes" })).toBeInTheDocument();
    expect(screen.queryByText("Espera tu aprobación")).not.toBeInTheDocument();
  });

  it("CSPHUB-UI-12: a failed provisioning leads to the retry on the order page (PROV-RETRY-01)", async () => {
    api.orders.mockResolvedValue([order({ id: "o9", number: "ORD-9", status: "ProvisioningFailed", submittedAt: "2026-11-04T12:00:00Z" })]);
    render(<CustomerHome />);
    const review = await screen.findByRole("region", { name: "Para revisar" });
    expect(await within(review).findByText("Aprovisionamiento fallido")).toBeInTheDocument();
    expect(within(review).getByRole("link", { name: "Reintentar el aprovisionamiento del pedido ORD-9" })).toHaveAttribute("href", "/portal/orders/o9#provisioning");
  });

  it("ACCESS-AUTO-01: explains the denial to a customer user who is not a Global Administrator (no request form)", () => {
    session.me = {
      ...customerUser, organizations: [], tenantId: "c0ffee00-0000-4000-8000-00000000c001",
      access: { granted: false, reason: "NotGlobalAdmin", message: "x" },
    };
    render(<CustomerHome />);
    expect(screen.getByRole("heading", { name: "No puedes entrar al portal" })).toBeInTheDocument();
    expect(screen.getByRole("alert")).toHaveTextContent("Solo los Administradores globales de tu organización pueden entrar. Si usas PIM, activa el rol antes de iniciar sesión.");
    expect(screen.queryByRole("heading", { name: "Solicitar acceso" })).not.toBeInTheDocument();
    screen.getByRole("button", { name: "Cerrar sesión" }).click();
    expect(signOut).toHaveBeenCalled();
  });

  it("ACCESS-AUTO-02: sends partner staff without a customer organization to the console", () => {
    session.me = operator;
    render(<CustomerHome />);
    expect(replace).toHaveBeenCalledWith("/portal/admin");
    expect(screen.queryByRole("heading", { name: "No puedes entrar al portal" })).not.toBeInTheDocument();
  });

  it("ACCESS-AUTO-02: keeps a customer Global Administrator in the portal", async () => {
    render(<CustomerHome />);
    await screen.findByRole("region", { name: "Para revisar" });
    expect(replace).not.toHaveBeenCalled();
  });

  it("ACCESS-AUTO-02: a partner-tenant account without a console role is told what to ask for, and can retry", () => {
    session.me = { ...operator, isPartnerStaff: false, partnerRoles: [] };
    render(<CustomerHome />);
    expect(replace).not.toHaveBeenCalled();
    expect(screen.getByRole("alert")).toHaveTextContent("PlatformAdmin, PartnerOperator o FinanceAnalyst");
    screen.getByRole("button", { name: "Volver a intentar" }).click();
    expect(refreshMe).toHaveBeenCalled();
  });

  it("GDAP-01: shows the managed support card with its state when the partner turned the read on", async () => {
    api.gdapStatus.mockResolvedValue({ enabled: true, state: "Pending", endsAt: null, autoExtends: false, checkedAt: "2026-11-18T12:00:00Z" });
    render(<CustomerHome />);

    const card = (await screen.findByRole("heading", { name: "Soporte Gestionado Tigo Business" })).closest("article")!;
    // Integrated into «Tu servicio con nosotros» (HOME-01).
    expect(within(screen.getByRole("region", { name: "Tu servicio con nosotros" })).getByRole("heading", { name: "Soporte Gestionado Tigo Business" })).toBe(within(card).getByRole("heading"));
    expect(within(card).getByText("Pendiente de aprobación")).toBeInTheDocument();
    expect(within(card).getByText(/administrador global/)).toBeInTheDocument();
  });

  it("GDAP-01: hides the card while the read is off", async () => {
    render(<CustomerHome />);
    await screen.findByRole("heading", { level: 1 });
    expect(api.gdapStatus).toHaveBeenCalled();
    expect(screen.queryByRole("heading", { name: /Soporte Gestionado/ })).not.toBeInTheDocument();
  });
});
