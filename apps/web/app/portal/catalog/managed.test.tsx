import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { ToastProvider } from "../../../components/ui/Toast";
import type { CatalogItem } from "../../../lib/types";
import { ORG } from "../../../test/fixtures";
import { render } from "../../../test/intl";

vi.mock("next/navigation", () => ({
  useSearchParams: () => new URLSearchParams(),
  useRouter: () => ({ replace: vi.fn() }),
  usePathname: () => "/portal/catalog",
}));
vi.mock("../../../lib/session", () => ({ useSession: () => ({ organizationId: ORG }) }));

const plan = (sku: string, name: string, line: "Microsoft365" | "Azure", percent: number): CatalogItem => ({
  id: sku, sku, name, description: null, categoryId: "svc", kind: "ManagedService", termDuration: null, billingCycle: "monthly",
  minQuantity: 1, maxQuantity: 1, badge: null, bestFor: null, highlights: ["Soporte 8x5"], isFeatured: false, isQuoteOnly: false, productKey: sku,
  price: null, pricingModel: "PercentOfStatement", serviceLine: line, percentOfStatement: percent, percentBase: line,
});
const license: CatalogItem = {
  id: "e3", sku: "E3", name: "Microsoft 365 E3", description: null, categoryId: "biz", kind: "Microsoft365License", termDuration: "P1Y", billingCycle: "monthly",
  minQuantity: 1, maxQuantity: 300, badge: null, bestFor: null, highlights: [], isFeatured: false, isQuoteOnly: false, productKey: "e3",
  price: { unitPriceUsd: 33.75 } as CatalogItem["price"],
};
const catalog = [
  license,
  plan("MS-AZURE-VIP", "VIP", "Azure", 25), plan("MS-M365-ENTERPRISE", "Enterprise", "Microsoft365", 15), plan("MS-M365-BUSINESS", "Business", "Microsoft365", 10),
  plan("MS-AZURE-BUSINESS", "Business", "Azure", 10), plan("MS-M365-VIP", "VIP", "Microsoft365", 25), plan("MS-AZURE-ENTERPRISE", "Enterprise", "Azure", 15),
];
const mutateAsync = vi.fn(async () => ({}));
vi.mock("../../../lib/queries", () => ({
  useCatalog: () => ({ data: catalog, error: null, loading: false, reload: () => {} }),
  useCategories: () => ({
    data: [
      { id: "biz", name: "Business", slug: "business", sortOrder: 0, group: "Plan" },
      { id: "svc", name: "Servicios administrados", slug: "servicios-administrados", sortOrder: 1, group: "Plan" },
    ], error: null, loading: false, reload: () => {},
  }),
  useAddToCart: () => ({ mutateAsync, isPending: false }),
}));

const { default: MarketplacePage } = await import("./page");

describe("managed services in the marketplace (MANAGED-01)", () => {
  it("groups the plans by Microsoft 365 and Microsoft Azure, priced as a percentage of the monthly statement", () => {
    render(<ToastProvider><MarketplacePage /></ToastProvider>);

    const section = screen.getByRole("region", { name: "Servicios administrados" });
    const m365 = within(section).getByRole("group", { name: "Microsoft 365" });
    const azure = within(section).getByRole("group", { name: "Microsoft Azure" });
    expect(within(m365).getAllByRole("heading", { level: 3 }).slice(1).map((h) => h.textContent)).toEqual(["Business", "Enterprise", "VIP"]);
    expect(within(azure).getAllByRole("heading", { level: 3 }).slice(1).map((h) => h.textContent)).toEqual(["Business", "Enterprise", "VIP"]);
    expect(within(m365).getByText("10% de tu estado de cuenta mensual de Microsoft 365")).toBeInTheDocument();
    // BRAND-02: the service-line logo is decorative, so the group keeps its accessible name.
    expect(m365.querySelector("img.service-line-logo")).toHaveAttribute("src", "/brand/logo-m365.png");
    expect(m365.querySelector("img.service-line-logo")).toHaveAttribute("alt", "");
    expect(within(azure).getByText("25% de tu estado de cuenta mensual de Microsoft Azure")).toBeInTheDocument();
    expect(within(section).getAllByText(/Frecuencia de cobro: mensual/)).toHaveLength(6);
    // No fixed price, no quantity and no "Gratis" for a percentage plan; licenses keep their own section.
    expect(within(section).queryByText(/\$/)).not.toBeInTheDocument();
    expect(within(section).queryByText("Gratis")).not.toBeInTheDocument();
    expect(within(section).queryByRole("spinbutton")).not.toBeInTheDocument();
    expect(within(section).queryByText("Microsoft 365 E3")).not.toBeInTheDocument();
    expect(screen.getByText("Microsoft 365 E3")).toBeInTheDocument();
  });

  it("adds a plan once, without a quantity", async () => {
    render(<ToastProvider><MarketplacePage /></ToastProvider>);
    const azure = screen.getByRole("group", { name: "Microsoft Azure" });

    await userEvent.click(within(azure).getAllByRole("button", { name: "Agregar al carrito" })[2]);

    expect(mutateAsync).toHaveBeenCalledWith({ itemId: "MS-AZURE-VIP", quantity: 1 });
    expect(await screen.findByText("Plan VIP de Microsoft Azure agregado al carrito.")).toBeInTheDocument();
  });

  it("speaks English too", () => {
    render(<ToastProvider><MarketplacePage /></ToastProvider>, { language: "en" });
    expect(screen.getAllByText("of your monthly Microsoft 365 statement of account")).toHaveLength(3);
  });
});
