import { act, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { customerUser } from "../../test/fixtures";
import { render } from "../../test/intl";
import { finished, inView, openSupportChat } from "../../lib/support";
import type { SupportChat as Chat, SupportMessage } from "../../lib/types";

const api = { supportChat: vi.fn(), sendSupportMessage: vi.fn(), escalateSupportChat: vi.fn(), closeSupportChat: vi.fn() };
const ORG = customerUser.organizations[0].id;

vi.mock("../../lib/session", () => ({ useSession: () => ({ api, me: customerUser, organizationId: ORG }) }));

const { SupportChat, linkify } = await import("./SupportChat");

const empty: Chat = { conversationId: null, status: null, assistantAvailable: true, case: null, messages: [] };
const message = (role: SupportMessage["role"], body: string, extra: Partial<SupportMessage> = {}): SupportMessage =>
  ({ id: `${role}-${body}`, role, body, authorName: null, isInternal: false, createdAt: "2026-11-11T15:00:00Z", ...extra });
const answered: Chat = {
  ...empty, conversationId: "c1", status: "Open",
  messages: [message("Customer", "¿Qué incluye Business Premium?"), message("Assistant", "Incluye Intune. Detalle: https://learn.microsoft.com/microsoft-365/business")],
};
const escalated: Chat = {
  ...answered, status: "Escalated", case: { id: "k1", number: "SUP-261111-AB12CD", subject: "Buzón", status: "New", level: "L1" },
  messages: [...answered.messages, message("System", "Abrimos el caso SUP-261111-AB12CD.")],
};

describe("support chat (SUPPORT-01)", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    api.supportChat.mockResolvedValue(empty);
  });

  it("stays out of the way until opened, then sends the question and shows the answer with its source link", async () => {
    api.sendSupportMessage.mockResolvedValue(answered);
    render(<SupportChat />);

    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Soporte" }));
    await userEvent.type(screen.getByLabelText("Mensaje"), "¿Qué incluye Business Premium?{Enter}");

    // Typing without picking a technology is allowed: the server applies the customer's higher plan.
    expect(api.sendSupportMessage).toHaveBeenCalledWith(ORG, "¿Qué incluye Business Premium?", null);
    expect(await screen.findByText(/Incluye Intune/)).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "https://learn.microsoft.com/microsoft-365/business" })).toHaveAttribute("rel", "noopener noreferrer");
    expect(screen.getByLabelText("Mensaje")).toHaveValue("");
  });

  it("asks to check the steps and not share passwords in the footer, without the AI notice (SUPPORT-03)", async () => {
    render(<SupportChat />);
    await userEvent.click(screen.getByRole("button", { name: "Soporte" }));

    expect(await screen.findByText("Verifica los pasos antes de aplicar cambios y no compartas contraseñas.")).toBeInTheDocument();
    expect(screen.queryByText(/genera una IA/)).not.toBeInTheDocument();
  });

  it("asks for the technology first, then offers its suggested questions and sends the chosen one with it (SUPPORT-05)", async () => {
    api.sendSupportMessage.mockResolvedValue(answered);
    render(<SupportChat />);
    await userEvent.click(screen.getByRole("button", { name: "Soporte" }));

    expect(await screen.findByText("¿Sobre qué tecnología es tu consulta?")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /buzón compartido/ })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Microsoft Azure" }));
    expect(screen.getByRole("button", { name: /máquina virtual/ })).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Cambiar" }));
    await userEvent.click(screen.getByRole("button", { name: "Microsoft 365" }));
    await userEvent.click(screen.getByRole("button", { name: /buzón compartido/ }));

    expect(api.sendSupportMessage).toHaveBeenCalledWith(ORG, "¿Cómo convierto un buzón de usuario en buzón compartido?", "Microsoft365");
  });

  it("counts the assistant's answers left, and at the plan's limit offers an agent instead of the input (SUPPORT-05)", async () => {
    const usage = { technology: "Microsoft365", plan: "Business", sessionLimit: 5, sessionUsed: 4, remaining: 1, limitReached: null } as const;
    api.supportChat.mockResolvedValue({ ...answered, technology: "Microsoft365", usage });
    const { unmount } = render(<SupportChat />);
    await userEvent.click(screen.getByRole("button", { name: "Soporte" }));
    expect(await screen.findByText("Te queda 1 respuesta del asistente")).toBeInTheDocument();
    unmount();

    api.supportChat.mockResolvedValue({ ...answered, technology: "Microsoft365", usage: { ...usage, sessionUsed: 5, remaining: 0, limitReached: "Session" } });
    api.escalateSupportChat.mockResolvedValue(escalated);
    render(<SupportChat />);
    await userEvent.click(screen.getByRole("button", { name: "Soporte" }));
    expect(await screen.findByText(/Usaste las respuestas del asistente que incluye tu plan/)).toBeInTheDocument();
    expect(screen.getByLabelText("Mensaje")).toBeDisabled();
    const limit = screen.getByText(/Usaste las respuestas/).closest(".support-limit") as HTMLElement;
    await userEvent.click(within(limit).getByRole("button", { name: "Hablar con un agente" }));
    expect(api.escalateSupportChat).toHaveBeenCalledWith(ORG, null);
  });

  it("hands the conversation to an agent and shows the case", async () => {
    api.supportChat.mockResolvedValue(answered);
    // Once escalated the chat starts polling, and the server keeps returning the escalated conversation.
    api.escalateSupportChat.mockImplementation(async () => {
      api.supportChat.mockResolvedValue(escalated);
      return escalated;
    });
    render(<SupportChat />);
    await userEvent.click(screen.getByRole("button", { name: "Soporte" }));

    await userEvent.click(await screen.findByRole("button", { name: "Hablar con un agente" }));

    expect(api.escalateSupportChat).toHaveBeenCalledWith(ORG, null);
    // SUPPORT-04: the case's state and level, and a link to it in «Mis casos».
    expect(await screen.findByText("Caso SUP-261111-AB12CD · recibido · L1")).toBeInTheDocument();
    expect(screen.getByText(/Un agente de soporte Humano de TIGO atiende este caso/)).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Ver el caso en «Mis casos»" })).toHaveAttribute("href", "/portal/support/k1");
    expect(screen.queryByRole("button", { name: "Hablar con un agente" })).not.toBeInTheDocument();
  });

  it("opens when «Mis casos» asks for it (SUPPORT-04)", async () => {
    render(<SupportChat />);
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
    act(() => openSupportChat());
    expect(await screen.findByRole("dialog", { name: "Soporte" })).toBeInTheDocument();
  });

  it("keeps the message and explains when sending fails", async () => {
    api.sendSupportMessage.mockRejectedValue(new Error("boom"));
    render(<SupportChat />);
    await userEvent.click(screen.getByRole("button", { name: "Soporte" }));

    await userEvent.type(screen.getByLabelText("Mensaje"), "Hola{Enter}");

    expect(await screen.findByRole("alert")).toBeInTheDocument();
    await waitFor(() => expect(screen.getByLabelText("Mensaje")).toHaveValue("Hola"));
  });

  it("flags an agent's answer that arrived while the chat was minimized", async () => {
    api.supportChat.mockResolvedValue({ ...escalated, messages: [...escalated.messages, message("Agent", "Ya lo revisamos.", { authorName: "Ana" })] });
    render(<SupportChat />);

    expect(await screen.findByRole("button", { name: "Soporte, tienes una respuesta nueva" })).toBeInTheDocument();
  });
});

describe("support helpers", () => {
  it("only turns https links into anchors", () => {
    const parts = linkify("Mira https://learn.microsoft.com/a. y http://inseguro.test");
    expect(parts).toHaveLength(3);
    expect(parts[2]).toBe(". y http://inseguro.test");
  });

  it("sorts cases into the desk views", () => {
    const l1 = { status: "New", level: "L1" } as const;
    const l2 = { status: "InProgress", level: "L2" } as const;
    const done = { status: "Resolved", level: "L2" } as const;
    expect([l1, l2, done].map((c) => inView(c, "open"))).toEqual([true, true, false]);
    expect([l1, l2, done].map((c) => inView(c, "l1"))).toEqual([true, false, false]);
    expect([l1, l2, done].map((c) => inView(c, "escalated"))).toEqual([false, true, false]);
    expect([l1, l2, done].map((c) => inView(c, "done"))).toEqual([false, false, true]);
    expect(finished({ status: "Closed" })).toBe(true);
  });
});
