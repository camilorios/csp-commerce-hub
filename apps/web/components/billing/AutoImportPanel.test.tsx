import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { expectNoAxeViolations } from "../../test/axe";
import { render } from "../../test/intl";
import type { BillingAutoImportStatus } from "../../lib/types";

const status = (over: Partial<BillingAutoImportStatus> = {}) => ({
  enabled: false, graphEnabled: true, discoverInvoices: true, dayOfMonth: 9, hourUtc: 12, generateDrafts: true, publishStatements: false,
  nextAttemptAt: null, runs: [], enabledSource: "Configuration", dayOfMonthSource: "Configuration", configurationEnabled: false,
  configurationDayOfMonth: 9, settingsConcurrencyStamp: null, settingsUpdatedAt: null, settingsUpdatedBy: null, ...over,
}) as BillingAutoImportStatus;

let current = status();
const billingImportRuns = vi.fn(async () => current);
const updateBillingImportSchedule = vi.fn(async (body: { enabled: boolean | null }) => {
  current = status({ enabled: !!body.enabled, enabledSource: "Console", settingsConcurrencyStamp: "s2", settingsUpdatedAt: "2026-11-27T14:00:00Z" });
  return current;
});
const startBillingImport = vi.fn();
// Stable reference: the panel reloads when `api` changes.
const session = { api: { billingImportRuns, updateBillingImportSchedule, startBillingImport } };
vi.mock("../../lib/session", () => ({ useSession: () => session }));

const { AutoImportPanel } = await import("./AutoImportPanel");

// ADMIN-AUTOIMPORT-01
describe("AutoImportPanel switch", () => {
  beforeEach(() => {
    current = status();
    updateBillingImportSchedule.mockClear();
  });

  it("turns the monthly import on after confirming, sending the current stamp, and says where the value comes from", async () => {
    const { container } = render(<AutoImportPanel onImported={() => {}} />);
    const toggle = await screen.findByRole("switch", { name: "Importación mensual automática" });
    expect(toggle).toHaveAttribute("aria-checked", "false");
    expect(toggle).toBeEnabled();
    expect(screen.getByText(/Valor de la configuración del despliegue \(apagada\)/)).toBeInTheDocument();
    expect(screen.getByText(/Enciéndela con el interruptor/)).toBeInTheDocument();
    expect(screen.queryByText(/Billing:AutoImport:Enabled=false/)).not.toBeInTheDocument();
    await expectNoAxeViolations(container);

    await userEvent.click(toggle);
    const dialog = await screen.findByRole("dialog", { name: "¿Encender la importación mensual automática?" });
    expect(dialog).toHaveTextContent("desde el día 9 a las 12:00 UTC");
    expect(dialog).toHaveTextContent("en borrador para que Finanzas los apruebe");
    expect(updateBillingImportSchedule).not.toHaveBeenCalled();
    await userEvent.click(within(dialog).getByRole("button", { name: "Encender" }));

    expect(updateBillingImportSchedule).toHaveBeenCalledWith({ enabled: true, dayOfMonth: null, concurrencyStamp: null });
    expect(await screen.findByText("Importación mensual automática encendida.")).toBeInTheDocument();
    expect(await screen.findByRole("switch", { name: "Importación mensual automática" })).toHaveAttribute("aria-checked", "true");
    expect(screen.getByText(/Ajustada desde la consola \(/)).toBeInTheDocument();
  });

  it("asks before turning it off and keeps a day saved from the console", async () => {
    current = status({ enabled: true, enabledSource: "Console", dayOfMonth: 15, dayOfMonthSource: "Console", settingsConcurrencyStamp: "s1", settingsUpdatedAt: "2026-11-20T10:00:00Z" });
    render(<AutoImportPanel onImported={() => {}} />);
    await userEvent.click(await screen.findByRole("switch", { name: "Importación mensual automática" }));
    const dialog = await screen.findByRole("dialog", { name: "¿Apagar la importación mensual automática?" });
    await userEvent.click(within(dialog).getByRole("button", { name: "Volver" }));
    expect(updateBillingImportSchedule).not.toHaveBeenCalled();

    await userEvent.click(screen.getByRole("switch", { name: "Importación mensual automática" }));
    await userEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Apagar" }));
    expect(updateBillingImportSchedule).toHaveBeenCalledWith({ enabled: false, dayOfMonth: 15, concurrencyStamp: "s1" });
  });

  it("disables the switch and explains why while Microsoft Graph is not enabled", async () => {
    current = status({ graphEnabled: false });
    render(<AutoImportPanel onImported={() => {}} />);
    const toggle = await screen.findByRole("switch", { name: "Importación mensual automática" });
    expect(toggle).toBeDisabled();
    expect(toggle).toHaveAccessibleDescription(/No se puede encender: requiere Microsoft Graph.*carga el archivo de conciliación/);
  });
});
