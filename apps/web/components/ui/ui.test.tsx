import { act, fireEvent, screen } from "@testing-library/react";
import { render } from "../../test/intl";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { contrastRatio, readableTextOn } from "../../lib/config";
import { Dialog } from "./Dialog";
import { Menu } from "./Menu";
import { TOAST_TIMEOUT_MS, ToastProvider, useToast } from "./Toast";

describe("Dialog", () => {
  it("asks before discarding unsaved changes on Escape (cancel) and closes when confirmed", () => {
    const onClose = vi.fn();
    const confirm = vi.spyOn(window, "confirm").mockReturnValueOnce(false).mockReturnValueOnce(true);
    render(<Dialog title="Editar producto" open dirty onClose={onClose}><p>contenido</p></Dialog>);
    const dialog = document.querySelector("dialog")!;

    fireEvent(dialog, new Event("cancel", { cancelable: true }));
    expect(onClose).not.toHaveBeenCalled();
    fireEvent(dialog, new Event("cancel", { cancelable: true }));
    expect(onClose).toHaveBeenCalledOnce();
    expect(confirm).toHaveBeenCalledTimes(2);
    expect(screen.getByRole("heading", { name: "Editar producto" })).toBeInTheDocument();
  });

  it("closes without asking when nothing changed", async () => {
    const onClose = vi.fn();
    render(<Dialog title="Detalle" open onClose={onClose}><p>x</p></Dialog>);
    await userEvent.click(screen.getByRole("button", { name: "Cerrar" }));
    expect(onClose).toHaveBeenCalledOnce();
  });
});

describe("Menu", () => {
  it("announces its state and closes with Escape, returning focus to the button", async () => {
    render(<Menu label="Ana"><button>Cerrar sesión</button></Menu>);
    const button = screen.getByRole("button", { name: /Ana/ });

    expect(button).toHaveAttribute("aria-expanded", "false");
    await userEvent.click(button);
    expect(button).toHaveAttribute("aria-expanded", "true");
    expect(screen.getByRole("button", { name: "Cerrar sesión" })).toBeVisible();

    await userEvent.keyboard("{Escape}");
    expect(button).toHaveAttribute("aria-expanded", "false");
    expect(button).toHaveFocus();
  });
});

describe("Toast", () => {
  function Trigger({ ok }: { ok: boolean }) {
    const toast = useToast();
    return <button onClick={() => toast({ ok, text: ok ? "Agregado" : "Falló" })}>mostrar</button>;
  }

  it("closes success toasts by itself after 5 seconds but keeps errors until dismissed", () => {
    vi.useFakeTimers();
    render(<ToastProvider><Trigger ok /><Trigger ok={false} /></ToastProvider>);
    const [ok, bad] = screen.getAllByRole("button", { name: "mostrar" });

    act(() => { ok.click(); bad.click(); });
    expect(screen.getByText("Agregado")).toBeInTheDocument();
    act(() => { vi.advanceTimersByTime(TOAST_TIMEOUT_MS + 10); });
    expect(screen.queryByText("Agregado")).not.toBeInTheDocument();
    expect(screen.getByText("Falló")).toBeInTheDocument();
    vi.useRealTimers();
  });
});

describe("brand contrast", () => {
  it("picks dark text on light brands and white on dark ones, meeting AA", () => {
    expect(readableTextOn("#ffd400")).toBe("#111111");
    expect(readableTextOn("#0f62fe")).toBe("#ffffff");
    expect(contrastRatio("#0f62fe", readableTextOn("#0f62fe"))).toBeGreaterThanOrEqual(4.5);
    expect(contrastRatio("#ffd400", readableTextOn("#ffd400"))).toBeGreaterThanOrEqual(4.5);
  });
});
