import { screen } from "@testing-library/react";
import { render } from "../test/intl";
import { describe, expect, it, vi } from "vitest";

const count = vi.hoisted(() => ({ value: 0 }));
vi.mock("../lib/queries", () => ({ useCartCount: () => count.value }));
vi.mock("../lib/session", () => ({ useSession: () => ({}) }));
vi.mock("./Providers", () => ({ usePortalConfig: () => ({}) }));
vi.mock("next/navigation", () => ({ usePathname: () => "/portal" }));

import { CartBadge } from "./AppShell";

// Diagnóstico 4.6 (axe label-content-name-mismatch, WCAG 2.5.3): the accessible name starts with the visible text.
describe("CartBadge", () => {
  it.each([
    [0, "Carrito vacío"],
    [1, "Carrito 1 producto"],
    [3, "Carrito 3 productos"],
  ])("with %i lines is named %s", (lines, name) => {
    count.value = lines;
    render(<CartBadge />);
    const link = screen.getByRole("link", { name });
    expect(link).toHaveAttribute("href", "/portal/cart");
    expect(link).not.toHaveAttribute("aria-label");
  });

  it("is named in English with the English catalog (Diagnóstico UX-12)", () => {
    count.value = 2;
    render(<CartBadge />, { language: "en" });
    expect(screen.getByRole("link", { name: "Cart 2 items" })).toBeInTheDocument();
  });
});
