import { act, screen } from "@testing-library/react";
import { render } from "../../../test/intl";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { ToastProvider } from "../../../components/ui/Toast";
import { ORG } from "../../../test/fixtures";
import type { CatalogItem } from "../../../lib/types";

let search = new URLSearchParams();
const replace = vi.fn((url: string) => {
  search = new URLSearchParams(url.split("?")[1] ?? "");
  window.history.replaceState(null, "", url);
});
vi.mock("next/navigation", () => ({
  useSearchParams: () => search,
  useRouter: () => ({ replace }),
  usePathname: () => "/portal/catalog",
}));
vi.mock("../../../lib/session", () => ({ useSession: () => ({ organizationId: ORG }) }));

const item = (id: string, name: string, price: number): CatalogItem => ({
  id, sku: id.toUpperCase(), name, description: null, categoryId: "cat", kind: "Microsoft365License", termDuration: "P1Y", billingCycle: "monthly",
  minQuantity: 1, maxQuantity: 300, badge: null, bestFor: null, highlights: [], isFeatured: false, isQuoteOnly: false, productKey: id,
  price: { unitPriceUsd: price } as CatalogItem["price"],
});
const catalog = [item("e3", "Microsoft 365 E3 (no Teams)", 33.75), item("teams", "Microsoft Teams Essentials", 4), item("exo", "Exchange Online (Plan 1)", 4)];
vi.mock("../../../lib/queries", () => ({
  useCatalog: () => ({ data: catalog, error: null, loading: false, reload: () => {} }),
  useCategories: () => ({ data: [{ id: "cat", name: "Business", slug: "business", sortOrder: 0, group: "Plan" }], error: null, loading: false, reload: () => {} }),
  useAddToCart: () => ({ mutate: vi.fn(), isPending: false }),
}));

const { default: MarketplacePage } = await import("./page");
const names = () => screen.getAllByRole("heading", { level: 3 }).map((h) => h.textContent);

describe("marketplace search (UX-09)", () => {
  beforeEach(() => {
    search = new URLSearchParams();
    replace.mockClear();
  });

  it("finds products by everyday words and orders a search by relevance", () => {
    search = new URLSearchParams("q=correo");
    render(<ToastProvider><MarketplacePage /></ToastProvider>);
    expect(names()).toEqual(["Exchange Online (Plan 1)"]);
    expect(screen.getByRole("combobox", { name: "Ordenar" })).toHaveValue("relevance");
  });

  it("keeps the search in ?q= after the user stops typing", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    render(<ToastProvider><MarketplacePage /></ToastProvider>);
    expect(screen.getByRole("combobox", { name: "Ordenar" })).toHaveValue("price-asc");
    await userEvent.type(screen.getByRole("searchbox", { name: "Buscar productos" }), "téams");
    await act(async () => { vi.advanceTimersByTime(300); });
    expect(replace).toHaveBeenLastCalledWith("/portal/catalog?q=t%C3%A9ams", { scroll: false });
    expect(names()[0]).toBe("Microsoft Teams Essentials");
    vi.useRealTimers();
  });

  it("filters by NCE term and billing with chips that count products (CSPHUB-UI-13)", async () => {
    render(<ToastProvider><MarketplacePage /></ToastProvider>);
    const term = screen.getByRole("group", { name: "Plazo NCE" });
    expect(screen.getByRole("button", { name: "Anual 3" })).toHaveAttribute("aria-pressed", "false");
    expect(screen.getByRole("button", { name: "Trienal 0" })).toBeInTheDocument();
    expect(term).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Pago anual 0" }));
    expect(replace).toHaveBeenLastCalledWith(expect.stringContaining("billing=annual"), { scroll: false });
  });
});
