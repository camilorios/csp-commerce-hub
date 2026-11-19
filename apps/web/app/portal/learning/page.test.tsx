import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { render } from "../../../test/intl";
import { customerUser } from "../../../test/fixtures";
import type { LearnCatalogPage, LearnItem } from "../../../lib/types";

const api = { learningCatalog: vi.fn() };
vi.mock("../../../lib/session", () => ({ useSession: () => ({ api, me: customerUser, organizationId: customerUser.organizations[0].id }) }));
vi.mock("../../../components/Providers", () => ({ usePortalConfig: () => ({ brand: { name: "Tigo Business", supportEmail: null } }) }));

const { default: LearningPage } = await import("./page");

const item = (over: Partial<LearnItem> = {}): LearnItem => ({
  uid: "exam.ms-102", type: "exam", title: "Administrador de Microsoft 365", summary: "Resumen", url: "https://learn.microsoft.com/es-es/credentials/exams/ms-102/",
  durationMinutes: 120, levels: ["intermediate"], roles: ["administrator", "unknown-role"], microsoft365: true, azure: false, lastModified: null, ...over,
});
const page = (over: Partial<LearnCatalogPage> = {}): LearnCatalogPage => ({
  enabled: true, ready: true, updatedAt: "2026-11-18T12:00:00Z", items: [item(), item({ uid: "m1", type: "module", title: "Introducción a Azure", azure: true, microsoft365: false })],
  page: 1, pageSize: 24, totalCount: 2, roles: ["administrator", "solution-architect"], recommended: [item()], ...over,
});

describe("Tigo Learning (LEARN-01)", () => {
  beforeEach(() => api.learningCatalog.mockReset());

  it("shows recommended items, results and safe links to Microsoft Learn", async () => {
    api.learningCatalog.mockResolvedValue(page());
    render(<LearningPage />);

    expect(await screen.findByRole("heading", { level: 1, name: /Tigo Business Learning/ })).toBeInTheDocument();
    const recommended = screen.getByRole("region", { name: "Recomendadas por Tigo Business" });
    expect(within(recommended).getByText("Administrador de Microsoft 365")).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "2 resultados" })).toBeInTheDocument();
    const links = screen.getAllByRole("link", { name: /Abrir «Introducción a Azure» en Microsoft Learn/ });
    expect(links[0]).toHaveAttribute("target", "_blank");
    expect(links[0]).toHaveAttribute("rel", "noopener noreferrer");
    expect(screen.getAllByText(/Administrador, Unknown role/).length).toBeGreaterThan(0);
    expect(screen.getByRole("option", { name: "Arquitecto de soluciones" })).toBeInTheDocument();
  });

  it("applies filters: technology at once, the rest with Aplicar", async () => {
    api.learningCatalog.mockResolvedValue(page());
    render(<LearningPage />);
    await screen.findByRole("heading", { name: "2 resultados" });

    await userEvent.selectOptions(screen.getByLabelText("Tecnología"), "azure");
    expect(api.learningCatalog).toHaveBeenLastCalledWith({ technology: "azure" }, 1);
    await userEvent.selectOptions(screen.getByLabelText("Nivel"), "advanced");
    await userEvent.type(screen.getByLabelText("Buscar"), "seguridad");
    await userEvent.click(screen.getByRole("button", { name: "Aplicar" }));
    expect(api.learningCatalog).toHaveBeenLastCalledWith({ technology: "azure", level: "advanced", q: "seguridad" }, 1);
  });

  it("tells the user while the catalog is being prepared", async () => {
    api.learningCatalog.mockResolvedValue(page({ ready: false, items: [], recommended: [], totalCount: 0 }));
    render(<LearningPage />);
    expect(await screen.findByText(/Estamos preparando el catálogo/)).toBeInTheDocument();
  });
});
