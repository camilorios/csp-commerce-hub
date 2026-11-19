import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { render } from "../../test/intl";
import type { GdapOverview, GdapStatus } from "../../lib/types";
import { GdapCard, gdapTone } from "./GdapCard";
import { GdapConsoleSummary, GdapStateBadge } from "./GdapConsole";

const status = (over: Partial<GdapStatus> = {}): GdapStatus =>
  ({ enabled: true, state: "Active", endsAt: "2027-06-30T00:00:00Z", autoExtends: true, checkedAt: "2026-11-18T12:00:00Z", ...over });

describe("GDAP-01", () => {
  it("maps states to badge tones like portal-soporte", () => {
    expect(["Active", "Expiring", "Pending", "Expired", "None", "Unverified"].map((s) => gdapTone(s as GdapStatus["state"])))
      .toEqual(["ok", "warn", "warn", "bad", "", ""]);
  });

  it("customer card: active with automatic renewal and the brand name", () => {
    render(<GdapCard status={status()} brand="Tigo Business" />);
    expect(screen.getByRole("heading", { name: "Soporte Gestionado Tigo Business" })).toBeInTheDocument();
    expect(screen.getByText("Activo")).toBeInTheDocument();
    expect(screen.getByText(/Se renueva automáticamente\./)).toBeInTheDocument();
  });

  it("customer card: expired tells who to contact; disabled renders nothing", () => {
    const { unmount } = render(<GdapCard status={status({ state: "Expired", autoExtends: false })} brand="Tigo Business" />);
    expect(screen.getByText(/contacta a tu ejecutivo de Tigo Business/)).toBeInTheDocument();
    expect(screen.getByText(/Venció el/)).toBeInTheDocument();
    unmount();
    const { container } = render(<GdapCard status={status({ enabled: false })} brand="Tigo Business" />);
    expect(container).toBeEmptyDOMElement();
  });

  it("console: chip with end date and a summary whose counts filter the list", async () => {
    render(<GdapStateBadge status={status({ state: "Expiring", autoExtends: false })} />);
    expect(screen.getByText("Por vencer")).toBeInTheDocument();
    expect(screen.getByText(/Vence el/)).toBeInTheDocument();

    const summary: GdapOverview = {
      enabled: true, verified: false, lastReadAt: null, lastAttemptAt: "2026-11-18T12:00:00Z", lastAttemptSucceeded: false,
      lastError: "Microsoft Graph denegó el acceso (HTTP 403).",
      customers: [{ state: "Unverified", count: 4 }, { state: "Active", count: 0 }],
    };
    const onPick = vi.fn();
    render(<GdapConsoleSummary summary={summary} onPick={onPick} />);
    expect(screen.getByText(/No se pudo verificar GDAP/)).toBeInTheDocument();
    expect(screen.getByText(/HTTP 403/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /Activo/ })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Sin verificar: 4" }));
    expect(onPick).toHaveBeenCalledWith("Unverified");
  });
});
