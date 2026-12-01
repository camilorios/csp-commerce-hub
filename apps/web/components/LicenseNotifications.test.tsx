import { screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { render } from "../test/intl";
import type { LicenseActionNotification } from "../lib/types";
import { LicenseNotifications } from "./LicenseNotifications";

const base: LicenseActionNotification = {
  id: "n1", action: "Increase", productName: "Microsoft 365 Business Standard", quantityBefore: 10, quantityAfter: 12,
  status: "Sent", reasonCode: null, lastError: null, recipientCount: 2, attempts: 1,
  occurredAt: "2026-11-30T20:05:00Z", processedAt: "2026-11-30T20:05:20Z",
};

describe("LicenseNotifications (NOTIFY-EMAIL-01)", () => {
  it("renders nothing when the order has no license action emails", () => {
    const { container } = render(<LicenseNotifications items={[]} />);
    expect(container).toBeEmptyDOMElement();
  });

  it("shows each email's status: sent, skipped with its reason, failed and retrying", () => {
    render(<LicenseNotifications items={[
      base,
      { ...base, id: "n2", action: "Cancellation", status: "Skipped", reasonCode: "no-global-admins", recipientCount: 0 },
      { ...base, id: "n3", action: "Decrease", status: "Failed", reasonCode: "send-failed", attempts: 8, lastError: "ACS Email respondió 503." },
      { ...base, id: "n4", action: "Purchase", status: "Pending", attempts: 1, lastError: "ACS Email respondió 429.", processedAt: null },
    ]} />);
    expect(screen.getByRole("heading", { name: "Avisos por correo a los administradores globales" })).toBeInTheDocument();
    expect(screen.getByText("Enviada a 2 administradores globales.")).toBeInTheDocument();
    expect(screen.getByText(/Omitida: el cliente no tiene administradores globales con correo conocido/)).toBeInTheDocument();
    expect(screen.getByText("No se pudo enviar tras 8 intentos: ACS Email respondió 503.")).toBeInTheDocument();
    expect(screen.getByText("Reintentando (intento 1): ACS Email respondió 429.")).toBeInTheDocument();
    expect(screen.getByText("Compra nueva")).toBeInTheDocument();
    expect(screen.getAllByText("Microsoft 365 Business Standard", { exact: false })).toHaveLength(4);
  });
});
