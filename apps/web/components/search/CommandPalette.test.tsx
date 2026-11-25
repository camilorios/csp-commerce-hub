import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { expectNoAxeViolations } from "../../test/axe";
import { customerAdmin, operator, order, ORG } from "../../test/fixtures";
import { render } from "../../test/intl";
import type { Me } from "../../lib/types";

const state = vi.hoisted(() => ({ me: null as unknown as Me, path: "/portal/admin", push: vi.fn(), setOrg: vi.fn() }));
const api = {
  organizations: vi.fn(async (search: string) => ({ items: [{ id: "o-1", name: `Contoso ${search}` }], page: 1, pageSize: 25, totalCount: 1 })),
  partnerQueue: vi.fn(async () => [order({ id: "q-1", number: "ORD-20261124-QUEUE001", status: "PendingPartnerReview" })]),
  orders: vi.fn(async () => [order({ id: "o-9", number: "ORD-20261120-MINE0001", status: "Provisioned" })]),
  subscriptions: vi.fn(async () => [{ id: "s-1", friendlyName: null, offerName: "Microsoft 365 Business Premium", offerId: "CFQ:0002", quantity: 12, status: "active" }]),
};
vi.mock("../../lib/session", () => ({
  useSession: () => ({ api, me: state.me, organizationId: state.me.organizations[0]?.id ?? null, setOrganizationId: state.setOrg }),
}));
vi.mock("next/navigation", () => ({ usePathname: () => state.path, useRouter: () => ({ push: state.push }) }));

const { CommandPalette, isPaletteShortcut } = await import("./CommandPalette");
const { PaletteTrigger } = await import("./PaletteTrigger");

const withQuery = ({ children }: { children: ReactNode }) => (
  <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{children}</QueryClientProvider>
);

function setup(me: Me, path = "/portal/admin") {
  state.me = me;
  state.path = path;
  return render(<><PaletteTrigger /><CommandPalette /></>, { wrapper: withQuery });
}

beforeEach(() => {
  state.push.mockClear();
  state.setOrg.mockClear();
  vi.clearAllMocks();
});

// CSPHUB-UI Fase 2: global search with Ctrl K / Cmd K.
describe("CommandPalette", () => {
  it("recognises Ctrl K and Cmd K only", () => {
    expect(isPaletteShortcut({ key: "k", ctrlKey: true, metaKey: false, altKey: false, shiftKey: false })).toBe(true);
    expect(isPaletteShortcut({ key: "K", ctrlKey: false, metaKey: true, altKey: false, shiftKey: false })).toBe(true);
    expect(isPaletteShortcut({ key: "k", ctrlKey: false, metaKey: false, altKey: false, shiftKey: false })).toBe(false);
    expect(isPaletteShortcut({ key: "k", ctrlKey: true, metaKey: false, altKey: false, shiftKey: true })).toBe(false);
  });

  it("opens with Ctrl K as a modal dialog with a combobox, lists the sections and passes axe", async () => {
    const { container } = setup({ ...operator, partnerRoles: ["PlatformAdmin"] });
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
    await userEvent.keyboard("{Control>}k{/Control}");
    const dialog = screen.getByRole("dialog", { name: "Búsqueda global" });
    expect(dialog).toHaveAttribute("aria-modal", "true");
    const input = within(dialog).getByRole("combobox", { name: /Buscar clientes, pedidos/ });
    expect(input).toHaveFocus();
    const listbox = within(dialog).getByRole("listbox", { name: "Resultados" });
    expect(within(listbox).getByRole("group", { name: "Ir a" })).toBeInTheDocument();
    expect(within(listbox).getAllByRole("option")[0]).toHaveTextContent("Resumen");
    expect(input).toHaveAttribute("aria-activedescendant", within(listbox).getAllByRole("option")[0].id);
    await expectNoAxeViolations(container);
  });

  it("moves with the arrows (aria-activedescendant) and Enter opens the section", async () => {
    setup({ ...operator, partnerRoles: ["PlatformAdmin"] });
    await userEvent.click(screen.getByRole("button", { name: /Búsqueda global/ }));
    const input = screen.getByRole("combobox");
    const options = screen.getAllByRole("option");
    await userEvent.keyboard("{ArrowDown}");
    expect(input).toHaveAttribute("aria-activedescendant", options[1].id);
    expect(options[1]).toHaveAttribute("aria-selected", "true");
    await userEvent.keyboard("{ArrowUp}{ArrowUp}");
    expect(input).toHaveAttribute("aria-activedescendant", options[options.length - 1].id);
    await userEvent.keyboard("{ArrowDown}{Enter}");
    expect(state.push).toHaveBeenCalledWith("/portal/admin");
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
  });

  it("searches customers with the organizations API and the review queue for a partner manager", async () => {
    setup(operator);
    await userEvent.keyboard("{Meta>}k{/Meta}");
    await userEvent.type(screen.getByRole("combobox"), "ORD-20261124");
    const orders = await screen.findByRole("group", { name: "Pedidos" });
    expect(within(orders).getByRole("option", { name: /ORD-20261124-QUEUE001/ })).toBeInTheDocument();
    await userEvent.clear(screen.getByRole("combobox"));
    await userEvent.type(screen.getByRole("combobox"), "north");
    expect(await screen.findByRole("option", { name: /Contoso north/ })).toBeInTheDocument();
    const customers = screen.getByRole("group", { name: "Clientes" });
    expect(api.organizations).toHaveBeenCalledWith("north");
    await userEvent.click(within(customers).getByRole("option", { name: /Contoso north/ }));
    expect(state.push).toHaveBeenCalledWith("/portal/admin/organizations?q=Contoso%20north");
  });

  it("searches the company's orders and subscriptions for a customer, never the partner APIs", async () => {
    setup(customerAdmin, "/portal");
    await userEvent.keyboard("{Control>}k{/Control}");
    await userEvent.type(screen.getByRole("combobox"), "premium");
    const subs = await screen.findByRole("group", { name: "Suscripciones" });
    expect(within(subs).getByRole("option", { name: /Microsoft 365 Business Premium/ })).toBeInTheDocument();
    expect(api.subscriptions).toHaveBeenCalledWith(ORG);
    expect(api.organizations).not.toHaveBeenCalled();
    expect(api.partnerQueue).not.toHaveBeenCalled();
    await userEvent.clear(screen.getByRole("combobox"));
    await userEvent.type(screen.getByRole("combobox"), "MINE0001");
    await userEvent.click(within(await screen.findByRole("group", { name: "Pedidos" })).getByRole("option"));
    expect(state.push).toHaveBeenCalledWith("/portal/orders/o-9");
  });

  it("says when nothing matches", async () => {
    setup(customerAdmin, "/portal");
    await userEvent.keyboard("{Control>}k{/Control}");
    await userEvent.type(screen.getByRole("combobox"), "zzzz");
    await waitFor(() => expect(screen.getByRole("status")).toHaveTextContent("Sin resultados para «zzzz»."));
  });

  it("traps the focus, closes with Esc and returns the focus to the trigger", async () => {
    setup(operator);
    const trigger = screen.getByRole("button", { name: /Búsqueda global/ });
    expect(trigger).toHaveAttribute("aria-keyshortcuts", "Control+K Meta+K");
    await userEvent.click(trigger);
    const input = screen.getByRole("combobox");
    const close = screen.getByRole("button", { name: /Cerrar/ });
    await userEvent.tab();
    expect(close).toHaveFocus();
    await userEvent.tab();
    expect(input).toHaveFocus();
    await userEvent.tab({ shift: true });
    expect(close).toHaveFocus();
    await userEvent.keyboard("{Escape}");
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
    await act(async () => { await new Promise((r) => setTimeout(r, 5)); });
    expect(trigger).toHaveFocus();
  });

  it("filters the customers by the query and highlights the first result", async () => {
    api.organizations.mockImplementationOnce(async () => ({
      items: ["Contoso Demo S.A.", "Fabrikam Ltda.", "Northwind Traders", "Tailspin Toys"].map((name, i) => ({ id: `o-${i}`, name })),
      page: 1, pageSize: 25, totalCount: 4,
    }));
    setup(operator);
    await userEvent.keyboard("{Control>}k{/Control}");
    await userEvent.type(screen.getByRole("combobox"), "contoso");
    const customers = await screen.findByRole("group", { name: "Clientes" });
    const options = within(customers).getAllByRole("option");
    expect(options.map((o) => o.textContent)).toEqual([expect.stringContaining("Contoso Demo S.A.")]);
    const first = screen.getAllByRole("option")[0];
    expect(first).toHaveTextContent("Contoso Demo S.A.");
    expect(first).toHaveAttribute("aria-selected", "true");
    expect(screen.getByRole("combobox")).toHaveAttribute("aria-activedescendant", first.id);
  });
});
