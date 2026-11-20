import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import type { Api } from "../../lib/api";
import type { CatalogSyncStatus } from "../../lib/types";
import { render } from "../../test/intl";
import { CatalogSyncPanel } from "./CatalogSyncPanel";

const status: CatalogSyncStatus = {
  enabled: true, intervalMinutes: 1440, nextRunAt: "2026-11-21T06:00:00Z", unavailableItems: 2, draftItems: 3,
  lastRun: {
    id: "run-1", kind: "Catalog", status: "CompletedWithErrors", createdAt: "2026-11-20T06:00:00Z", startedAt: "2026-11-20T06:00:01Z",
    completedAt: "2026-11-20T06:01:00Z", itemsRead: 40, itemsCreated: 3, itemsUpdated: 5, itemsFailed: 1, itemsRetired: 2,
    error: "Not read (1): CFQ7TTC0LFLZ: HTTP 500", trigger: "Scheduled", organizationId: null,
  },
};

function api(overrides: Partial<Api> = {}): Api {
  return { catalogSyncStatus: vi.fn().mockResolvedValue(status), ...overrides } as unknown as Api;
}

describe("CatalogSyncPanel (CATALOG-SYNC-01)", () => {
  it("shows the last sync, its results and errors in Spanish", async () => {
    render(<CatalogSyncPanel api={api()} />);

    expect(await screen.findByText("Completada con errores")).toBeInTheDocument();
    expect(screen.getByText("Nuevos (borradores)")).toBeInTheDocument();
    expect(screen.getByText("Retirados")).toBeInTheDocument();
    expect(screen.getByText(/CFQ7TTC0LFLZ: HTTP 500/)).toBeInTheDocument();
    expect(screen.getByText("2 ítems ya no están disponibles en Microsoft")).toBeInTheDocument();
    expect(screen.getByText(/Automática cada 24 horas/)).toBeInTheDocument();
  });

  it("shows it in English and starts a catalog sync", async () => {
    const startSync = vi.fn().mockResolvedValue({ ...status.lastRun, status: "Pending" });
    const onSynced = vi.fn();
    render(<CatalogSyncPanel api={api({ startSync })} onSynced={onSynced} />, { language: "en" });

    expect(await screen.findByText("Completed with errors")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Sync catalog now" }));

    expect(startSync).toHaveBeenCalledWith("Catalog");
    expect(onSynced).toHaveBeenCalled();
    expect(await screen.findByText(/Catalog sync started/)).toBeInTheDocument();
  });

  it("says when the catalog was never synced", async () => {
    render(<CatalogSyncPanel api={api({ catalogSyncStatus: vi.fn().mockResolvedValue({ ...status, lastRun: null, unavailableItems: 0, enabled: false }) })} />);

    expect(await screen.findByText("Aún no se ha sincronizado el catálogo.")).toBeInTheDocument();
    expect(screen.getByText("Sincronización automática desactivada")).toBeInTheDocument();
  });
});
