import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { customerAdmin, finance, ORG, operator } from "../test/fixtures";
import { render } from "../test/intl";
import type { Me } from "../lib/types";

const state = vi.hoisted(() => ({ me: null as unknown as Me, path: "/portal", logoPath: null as string | null }));
vi.mock("../lib/queries", () => ({ useCartCount: () => 0 }));
// The floating chat has its own tests; here it would only add API calls.
vi.mock("./support/SupportChat", () => ({ SupportChat: () => null }));
vi.mock("../lib/session", () => ({
  useSession: () => ({ me: state.me, organizationId: state.me.organizations[0]?.id ?? null, setOrganizationId: () => {}, signOut: () => {} }),
}));
vi.mock("./Providers", () => ({
  usePortalConfig: () => ({ brand: { name: "CSP Commerce Hub", logoPath: state.logoPath, primaryColor: "#00377B", onPrimaryColor: "#ffffff", supportEmail: null } }),
}));
vi.mock("next/navigation", () => ({ usePathname: () => state.path, useRouter: () => ({ refresh: () => {} }) }));

import { AppShell } from "./AppShell";

beforeEach(() => {
  state.logoPath = null;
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
