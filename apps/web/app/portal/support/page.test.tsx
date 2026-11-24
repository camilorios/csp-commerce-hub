import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { render } from "../../../test/intl";
import { OPEN_SUPPORT_CHAT_EVENT } from "../../../lib/support";
import type { CustomerSupportCase, CustomerSupportCaseDetail } from "../../../lib/types";

const base: CustomerSupportCase = {
  id: "k1", number: "SUP-261118-AAAAAA", subject: "Buzón ventas@ sin correo", product: "Exchange Online", severity: "High",
  status: "WaitingCustomer", level: "L2", requestedByName: "Ana López", isMine: true,
  createdAt: "2026-11-18T14:00:00Z", lastMessageAt: "2026-11-18T15:00:00Z", resolvedAt: null,
};
const cases: CustomerSupportCase[] = [
  base,
  { ...base, id: "k2", number: "SUP-261117-BBBBBB", subject: "Licencias de Teams", status: "Resolved", level: "L1", isMine: false, requestedByName: "Luis Pérez" },
];
const detail: CustomerSupportCaseDetail = {
  case: base,
  canContinueInChat: true,
  messages: [
    { id: "m1", role: "Customer", body: "El buzón ventas@ no recibe correo.", authorName: "Ana López", isInternal: false, createdAt: "2026-11-18T14:00:00Z" },
    { id: "m2", role: "System", body: "Pasamos tu caso a nuestro equipo especializado (nivel 2).", authorName: null, isInternal: false, createdAt: "2026-11-18T14:10:00Z" },
    { id: "m3", role: "Agent", body: "Ya corregimos la regla, ¿puedes probar?", authorName: "Olga", isInternal: false, createdAt: "2026-11-18T15:00:00Z" },
  ],
};

const api = { customerSupportCases: vi.fn(), customerSupportCase: vi.fn() };
vi.mock("../../../lib/session", () => ({ useSession: () => ({ api, organizationId: "org-1" }) }));
vi.mock("next/navigation", () => ({ useParams: () => ({ id: "k1" }) }));

const { default: MyCasesPage } = await import("./page");
const { default: MyCasePage } = await import("./[id]/page");

beforeEach(() => {
  api.customerSupportCases.mockReset().mockResolvedValue(cases);
  api.customerSupportCase.mockReset().mockResolvedValue(detail);
});

describe("«Mis casos» (SUPPORT-04)", () => {
  it("lists the open cases with state, level and who asked, and all of them on demand", async () => {
    render(<MyCasesPage />);
    const row = await screen.findByRole("row", { name: /SUP-261118-AAAAAA/ });
    expect(within(row).getByText("esperando tu respuesta")).toBeInTheDocument();
    expect(within(row).getByText("L2")).toBeInTheDocument();
    expect(within(row).getByText("Tú")).toBeInTheDocument();
    expect(within(row).getByRole("link", { name: "SUP-261118-AAAAAA" })).toHaveAttribute("href", "/portal/support/k1");
    expect(screen.queryByText("SUP-261117-BBBBBB")).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: /^Todos/ }));
    expect(screen.getByRole("row", { name: /SUP-261117-BBBBBB/ })).toHaveTextContent("Luis Pérez");
  });

  it("has no form to open a case: new requests go to the chat", async () => {
    const opened = vi.fn();
    window.addEventListener(OPEN_SUPPORT_CHAT_EVENT, opened);
    render(<MyCasesPage />);
    await userEvent.click(await screen.findByRole("button", { name: "Pedir ayuda en el chat" }));
    expect(opened).toHaveBeenCalledOnce();
    expect(screen.queryByRole("textbox")).not.toBeInTheDocument();
    window.removeEventListener(OPEN_SUPPORT_CHAT_EVENT, opened);
  });

  it("shows the case history read-only, and lets the requester continue in the chat", async () => {
    const opened = vi.fn();
    window.addEventListener(OPEN_SUPPORT_CHAT_EVENT, opened);
    render(<MyCasePage />);
    expect(await screen.findByRole("heading", { name: "Caso SUP-261118-AAAAAA" })).toBeInTheDocument();
    expect(screen.getByText("L2 · Especialistas")).toBeInTheDocument();
    expect(screen.getByText("Agente de soporte · Olga")).toBeInTheDocument();
    expect(screen.getByText(/Ya corregimos la regla/)).toBeInTheDocument();
    expect(screen.queryByRole("textbox")).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Seguir en el chat" }));
    expect(opened).toHaveBeenCalledOnce();
    window.removeEventListener(OPEN_SUPPORT_CHAT_EVENT, opened);
  });

  it("a colleague's case is followed, not written", async () => {
    api.customerSupportCase.mockResolvedValue({ ...detail, case: { ...base, isMine: false }, canContinueInChat: false });
    render(<MyCasePage />);
    expect(await screen.findByText(/solo quien lo abrió escribe en su chat/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Seguir en el chat" })).not.toBeInTheDocument();
  });
});
