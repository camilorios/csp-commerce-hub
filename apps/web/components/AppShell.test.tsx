import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { customerAdmin, finance, ORG, operator } from "../test/fixtures";
import { render } from "../test/intl";
import type { Me } from "../lib/types";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactNode } from "react";
import { customerNavigation, partnerNavigation, partnerOrder } from "../lib/navigation";

const state = vi.hoisted(() => ({
  me: null as unknown as Me, path: "/portal", logoPath: null as string | null, uiShell: "v1" as "v1" | "v2",
  api: {
    partnerQueue: async () => [{ id: "o1" }, { id: "o2" }, { id: "o3" }],
    syncRuns: async () => [{ id: "r1", kind: "Subscriptions", status: "Succeeded", createdAt: "2026-11-23T10:00:00Z", completedAt: "2026-11-23T10:05:00Z" }],
    organizations: async () => ({ items: [], page: 1, pageSize: 25, totalCount: 0 }),
    openDifferences: vi.fn(async () => ({ invoiceId: "i1", invoiceNumber: "G016907411", unresolvedLines: 7, unresolvedDifferenceUsd: 312 })),
    partnerCenterWriteMode: vi.fn(async () => ({ mode: "Live", integrationEnabled: true, allowlistedTenants: 2, attestationAccepted: true, autoProvision: false, selfServiceDirectExecution: false, allowActiveSelfServicePortals: false, configuredTenants: 2, activePortalTenants: 0 })),
  },
}));
vi.mock("../lib/queries", () => ({ useCartCount: () => 0 }));
// The floating chat has its own tests; here it would only add API calls.
vi.mock("./support/SupportChat", () => ({ SupportChat: () => null }));
vi.mock("../lib/session", () => ({
  useSession: () => ({ me: state.me, api: state.api, organizationId: state.me.organizations[0]?.id ?? null, setOrganizationId: () => {}, signOut: () => {} }),
}));
vi.mock("./Providers", () => ({
  usePortalConfig: () => ({ authMode: "test", uiShell: state.uiShell, brand: { name: "CSP Commerce Hub", logoPath: state.logoPath, primaryColor: "#00377B", onPrimaryColor: "#ffffff", supportEmail: null } }),
}));
vi.mock("next/navigation", () => ({ usePathname: () => state.path, useRouter: () => ({ refresh: () => {}, push: () => {} }) }));

import { AppShell } from "./AppShell";

beforeEach(() => {
  state.logoPath = null;
  state.uiShell = "v1";
});

// Tigo Business brand refresh: text wordmark by default, the partner's logo when configured, and a compact console menu.
describe("AppShell brand", () => {
  it("shows the text wordmark when no logo is configured", () => {
    state.me = customerAdmin;
    state.path = "/portal";
    render(<AppShell><p>contenido</p></AppShell>);
    const banner = screen.getByRole("banner");
    expect(within(banner).getByRole("link", { name: /CSP Commerce Hub/ })).toHaveAttribute("href", "/portal");
    expect(within(banner).queryByRole("img")).toBeNull();
  });

  it("shows the configured logo named after the brand", () => {
    state.me = customerAdmin;
    state.path = "/portal";
    state.logoPath = "/brand/logo.svg";
    render(<AppShell><p>contenido</p></AppShell>);
    expect(screen.getByRole("img", { name: "CSP Commerce Hub" })).toHaveAttribute("src", "/brand/logo.svg");
    // BRAND-02: the logo sits on a white plate so it keeps its contrast on the blue header.
    expect(screen.getByRole("img", { name: "CSP Commerce Hub" }).parentElement).toHaveClass("brand-logo-plate");
  });

  it("keeps the user's name in the menu button's accessible name", () => {
    state.me = { ...customerAdmin, organizations: [{ id: ORG, name: "Contoso", role: "CustomerAdmin" }] };
    state.path = "/portal";
    render(<AppShell><p>contenido</p></AppShell>);
    expect(screen.getByRole("button", { name: /Ana Admin/ })).toHaveAttribute("aria-expanded", "false");
  });
});

describe("AppShell console sections", () => {
  it("names the current section on the compact toggle and opens and closes the list", async () => {
    state.me = finance;
    state.path = "/portal/admin/billing";
    render(<AppShell><p>contenido</p></AppShell>);
    const nav = screen.getByRole("navigation", { name: "Consola del partner" });
    const toggle = within(nav).getByRole("button", { name: "Sección Facturación" });
    expect(toggle).toHaveAttribute("aria-expanded", "false");
    expect(nav).toHaveAttribute("data-open", "false");
    expect(document.getElementById(toggle.getAttribute("aria-controls")!)).toContainElement(within(nav).getByRole("link", { name: /Facturación/ }));

    await userEvent.click(toggle);
    expect(toggle).toHaveAttribute("aria-expanded", "true");
    expect(nav).toHaveAttribute("data-open", "true");

    await userEvent.click(within(nav).getByRole("link", { name: /Resumen/ }));
    expect(toggle).toHaveAttribute("aria-expanded", "false");
  });

  it("uses the closest section for nested console pages", () => {
    state.me = finance;
    state.path = "/portal/admin/billing/2026-10";
    render(<AppShell><p>contenido</p></AppShell>);
    expect(screen.getByRole("button", { name: "Sección Facturación" })).toBeInTheDocument();
  });
});

describe("AppShell area switch (PROV-RETRY-01)", () => {
  // Partner staff who are also members of a customer organization: they have both areas.
  const both: Me = { ...operator, organizations: [{ id: ORG, name: "Contoso", role: "CustomerAdmin" }] };

  it("shows only «Consola partner» in the partner console header", () => {
    state.me = both;
    state.path = "/portal/admin";
    render(<AppShell><p>contenido</p></AppShell>);
    const group = screen.getByRole("group", { name: "Cambiar de área" });
    expect(within(group).getByRole("link", { name: "Consola partner" })).toHaveAttribute("aria-current", "page");
    expect(within(group).queryByRole("link", { name: "Portal cliente" })).not.toBeInTheDocument();
  });

  it("keeps both areas in the customer portal", () => {
    state.me = both;
    state.path = "/portal";
    render(<AppShell><p>contenido</p></AppShell>);
    const group = screen.getByRole("group", { name: "Cambiar de área" });
    expect(within(group).getByRole("link", { name: "Portal cliente" })).toHaveAttribute("aria-current", "page");
    expect(within(group).getByRole("link", { name: "Consola partner" })).toHaveAttribute("href", "/portal/admin");
  });
});

// CSPHUB-UI-05: the console shell behind PORTAL_UI_SHELL=v2.
describe("ConsoleShell (PORTAL_UI_SHELL=v2)", () => {
  const withQuery = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{children}</QueryClientProvider>
  );
  const renderConsole = (me: Me, path = "/portal/admin") => {
    state.me = me;
    state.path = path;
    state.uiShell = "v2";
    return render(<AppShell><p>contenido</p></AppShell>, { wrapper: withQuery });
  };
  const groupNames = (nav: HTMLElement) => within(nav).getAllByRole("list").map((l) => l.getAttribute("aria-labelledby")).map((id) => document.getElementById(id!)!.textContent);

  it("groups a platform admin's sections and keeps every console route reachable", async () => {
    const admin: Me = { ...operator, partnerRoles: ["PlatformAdmin"] };
    renderConsole(admin, "/portal/admin/billing");
    const nav = screen.getByRole("navigation", { name: "Consola del partner" });
    expect(groupNames(nav)).toEqual(["Operación", "Comercial", "Finanzas", "Plataforma"]);
    const hrefs = within(nav).getAllByRole("link").map((a) => a.getAttribute("href"));
    expect(hrefs).toEqual(partnerNavigation(admin).map((i) => i.href).sort((a, b) => partnerOrder.indexOf(a as never) - partnerOrder.indexOf(b as never)));
    expect(within(nav).getByRole("link", { name: "Facturación" })).toHaveAttribute("aria-current", "page");
    // The description moved to the tooltip; items are one line.
    expect(within(nav).getByRole("link", { name: "Facturación" })).toHaveAttribute("title", "Conciliación, rentabilidad y estados de cuenta");
    expect(await within(nav).findByText("3")).toBeInTheDocument();
    expect(await within(nav).findByText(/Completada/)).toBeInTheDocument();
  });

  it("filters the groups by role like the v1 console", () => {
    renderConsole(finance);
    const nav = screen.getByRole("navigation", { name: "Consola del partner" });
    expect(groupNames(nav)).toEqual(["Operación", "Finanzas"]);
    expect(within(nav).queryByRole("link", { name: "Aprobaciones" })).not.toBeInTheDocument();
    renderConsole(operator);
    const operatorNav = screen.getAllByRole("navigation", { name: "Consola del partner" })[1];
    expect(within(operatorNav).queryByRole("link", { name: "Facturación" })).not.toBeInTheDocument();
  });

  // BILLING-COUNT-01
  it("counts the unresolved reconciliation lines next to «Facturación» for finance roles only", async () => {
    state.api.openDifferences.mockClear();
    renderConsole(finance, "/portal/admin/billing");
    const nav = screen.getByRole("navigation", { name: "Consola del partner" });
    const billing = within(nav).getByRole("link", { name: /Facturación/ });
    expect(await within(billing).findByText("7")).toBeInTheDocument();
    expect(billing).toHaveTextContent("7 diferencias sin resolver");
    expect(state.api.openDifferences).toHaveBeenCalledTimes(1);

    state.api.openDifferences.mockClear();
    renderConsole(operator);
    expect(state.api.openDifferences).not.toHaveBeenCalled();
  });

  it("shows no billing counter when nothing is left to resolve", async () => {
    state.api.openDifferences.mockResolvedValueOnce({ invoiceId: null, invoiceNumber: null, unresolvedLines: 0, unresolvedDifferenceUsd: 0 } as never);
    renderConsole(finance, "/portal/admin/billing");
    const billing = within(screen.getByRole("navigation", { name: "Consola del partner" })).getByRole("link", { name: /Facturación/ });
    await vi.waitFor(() => expect(state.api.openDifferences).toHaveBeenCalled());
    expect(billing).not.toHaveTextContent(/sin resolver/);
  });

  it("has a dark top bar with search, environment, language and user, and a menu button for phones", async () => {
    renderConsole({ ...operator, organizations: [{ id: ORG, name: "Contoso", role: "CustomerAdmin" }] });
    const banner = screen.getByRole("banner");
    expect(banner).toHaveAttribute("data-shell", "console");
    expect(within(banner).getByRole("searchbox", { name: "Buscar clientes por nombre" })).toBeInTheDocument();
    expect(within(banner).getByText("DEV")).toBeInTheDocument();
    expect(within(banner).getByRole("group", { name: /idioma/i })).toBeInTheDocument();
    expect(within(banner).getByRole("link", { name: "Portal cliente" })).toHaveAttribute("href", "/portal");
    const toggle = within(banner).getByRole("button", { name: "Menú de la consola" });
    expect(toggle).toHaveAttribute("aria-expanded", "false");
    await userEvent.click(toggle);
    expect(toggle).toHaveAttribute("aria-expanded", "true");
    expect(screen.getByRole("navigation", { name: "Consola del partner" })).toHaveAttribute("data-open", "true");
  });

  // PC-MODE-BADGE-01
  it("shows the Partner Center write mode next to DEV, with the allowlist size and never a tenant ID", async () => {
    renderConsole(operator);
    const badge = await within(screen.getByRole("banner")).findByTestId("pc-write-mode");
    expect(badge).toHaveAttribute("data-mode", "Live");
    expect(badge).toHaveTextContent("Modo de escritura de Partner Center: PCLive· 2 clientes");
    expect(badge.getAttribute("title")).toContain("solo para los 2 clientes de la lista permitida");
    expect(badge.getAttribute("title")).toContain("Atestación de partner de registro: aceptada.");
    expect(badge.getAttribute("title")).toContain("Aprovisionamiento automático al aprobar: desactivado.");
    expect(badge.textContent).not.toMatch(/[0-9a-f]{8}-[0-9a-f]{4}/);
    // Phones: the same mode inside the menu (the bar hides its copy at ≤ 768 px).
    expect(within(screen.getByRole("navigation", { name: "Consola del partner" })).getByTestId("pc-write-mode-menu")).toHaveTextContent("Live· 2 clientes");
  });

  // PROV-AUTO-03
  it("counts the customers an active self-service portal authorizes, without their IDs", async () => {
    state.api.partnerCenterWriteMode.mockResolvedValueOnce({ mode: "Live", integrationEnabled: true, allowlistedTenants: 3, attestationAccepted: true, autoProvision: true, selfServiceDirectExecution: true, allowActiveSelfServicePortals: true, configuredTenants: 1, activePortalTenants: 2 } as never);
    renderConsole(operator);
    const badge = await within(screen.getByRole("banner")).findByTestId("pc-write-mode");
    expect(badge).toHaveTextContent("Live· 3 clientes");
    expect(badge.getAttribute("title")).toContain("Incluye 2 clientes autorizados por tener el portal de autoservicio activo.");
  });

  it("does not mention portals when the flag is off", async () => {
    renderConsole(operator);
    const badge = await within(screen.getByRole("banner")).findByTestId("pc-write-mode");
    expect(badge.getAttribute("title")).not.toContain("portal de autoservicio");
  });

  it("labels simulated and disabled writes in text, not only by color", async () => {
    state.api.partnerCenterWriteMode.mockResolvedValueOnce({ mode: "DryRun", integrationEnabled: true, allowlistedTenants: 0, attestationAccepted: false, autoProvision: false, selfServiceDirectExecution: false, allowActiveSelfServicePortals: false, configuredTenants: 0, activePortalTenants: 0 } as never);
    const { unmount } = renderConsole(finance);
    const dry = await within(screen.getByRole("banner")).findByTestId("pc-write-mode");
    expect(dry).toHaveTextContent("Simulado");
    expect(dry.getAttribute("title")).toMatch(/no se envían a Partner Center/);
    unmount();
    state.api.partnerCenterWriteMode.mockResolvedValueOnce({ mode: "Disabled", integrationEnabled: false, allowlistedTenants: 0, attestationAccepted: false, autoProvision: false, selfServiceDirectExecution: false, allowActiveSelfServicePortals: false, configuredTenants: 0, activePortalTenants: 0 } as never);
    renderConsole(finance);
    const off = await within(screen.getByRole("banner")).findByTestId("pc-write-mode");
    expect(off).toHaveTextContent("Sin escrituras");
    expect(off.getAttribute("title")).toMatch(/integración con Partner Center está desactivada/);
  });

  it("keeps the v1 shell in the console when the flag is off", () => {
    state.uiShell = "v1";
    state.me = finance;
    state.path = "/portal/admin/billing";
    render(<AppShell><p>contenido</p></AppShell>);
    expect(screen.getByRole("banner")).not.toHaveAttribute("data-shell");
    expect(screen.getByRole("button", { name: "Sección Facturación" })).toBeInTheDocument();
  });
});

// CSPHUB-UI-06: the self-service portal's shell behind the same flag.
describe("CustomerShell (PORTAL_UI_SHELL=v2)", () => {
  const renderPortal = (me: Me, path = "/portal") => {
    state.me = me;
    state.path = path;
    state.uiShell = "v2";
    return render(<AppShell><p>contenido</p></AppShell>);
  };
  const twoOrgs: Me = { ...customerAdmin, organizations: [{ id: ORG, name: "Contoso", role: "CustomerAdmin" }, { id: "org-2", name: "Fabrikam", role: "CustomerAdmin" }] };

  it("keeps the nine destinations reachable from the sidebar and groups them", () => {
    renderPortal(customerAdmin, "/portal/statements");
    expect(screen.getByRole("banner")).toHaveAttribute("data-shell", "customer");
    const sidebar = screen.getByRole("navigation", { name: "Portal de autoservicio" });
    expect(within(sidebar).getAllByRole("link").map((a) => a.getAttribute("href")).sort()).toEqual(customerNavigation(customerAdmin).map((i) => i.href).sort());
    expect(within(sidebar).getByRole("link", { name: "Estados de cuenta" })).toHaveAttribute("aria-current", "page");
  });

  it("has a bottom bar of five destinations for phones with the current one marked", () => {
    renderPortal(customerAdmin, "/portal/catalog/compare");
    const bottom = screen.getByRole("navigation", { name: "Destinos principales" });
    const links = within(bottom).getAllByRole("link");
    expect(links.map((a) => a.textContent)).toEqual(["Inicio", "Comprar", "Suscripciones", "Facturas", "Ayuda"]);
    expect(within(bottom).getByRole("link", { name: "Comprar" })).toHaveAttribute("aria-current", "page");
    expect(links.filter((a) => a.getAttribute("aria-current") === "page")).toHaveLength(1);
  });

  it("shows the company selector in the top bar and «Más» in the user menu", async () => {
    renderPortal(twoOrgs);
    const banner = screen.getByRole("banner");
    expect(within(banner).getByRole("combobox", { name: "Empresa" })).toHaveValue(ORG);
    expect(within(banner).getByRole("searchbox", { name: "Buscar en el marketplace" })).toBeInTheDocument();
    await userEvent.click(within(banner).getByRole("button", { name: /Ana Admin/ }));
    const more = within(banner).getByRole("navigation", { name: "Más" });
    expect(within(more).getByRole("link", { name: "Pedidos" })).toHaveAttribute("href", "/portal/orders");
    expect(within(more).getByRole("link", { name: "Qué incluye mi plan" })).toHaveAttribute("href", "/portal/plan");
    expect(within(banner).queryByRole("link", { name: "Ir a la consola del partner" })).not.toBeInTheDocument();
  });

  it("offers the console only to partner staff", async () => {
    renderPortal({ ...operator, organizations: [{ id: ORG, name: "Contoso", role: "CustomerAdmin" }] });
    await userEvent.click(within(screen.getByRole("banner")).getByRole("button", { name: /Olga Operadora/ }));
    expect(screen.getByRole("link", { name: "Ir a la consola del partner" })).toHaveAttribute("href", "/portal/admin");
  });

  it("keeps the v1 header with tabs when the flag is off", () => {
    state.uiShell = "v1";
    state.me = customerAdmin;
    state.path = "/portal";
    render(<AppShell><p>contenido</p></AppShell>);
    expect(screen.getByRole("banner")).not.toHaveAttribute("data-shell");
    expect(screen.getByRole("navigation", { name: "Portal de autoservicio" })).toHaveClass("tabs");
  });
});
