import { QueryClientProvider } from "@tanstack/react-query";
import { act, waitFor } from "@testing-library/react";
import { renderHook } from "../test/intl";
import type { ReactNode } from "react";
import { describe, expect, it, vi } from "vitest";
import { createQueryClient } from "../components/Providers";
import { ORG, order } from "../test/fixtures";

const api = {
  orders: vi.fn(),
  myDraft: vi.fn(),
  addItem: vi.fn(),
};
vi.mock("./session", () => ({ useSession: () => ({ api, organizationId: ORG }) }));

const { useAddToCart, useCartCount } = await import("./queries");

describe("cart queries", () => {
  it("counts an addition optimistically and then shows the saved cart without a global event", async () => {
    const empty = order({ lines: [] });
    const saved = order();
    let resolveAdd!: (o: typeof saved) => void;
    api.orders.mockResolvedValue([empty]);
    api.myDraft.mockResolvedValue(empty);
    api.addItem.mockReturnValue(new Promise((r) => { resolveAdd = r; }));
    const client = createQueryClient();
    const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={client}>{children}</QueryClientProvider>;
    const { result } = renderHook(() => ({ count: useCartCount(), add: useAddToCart() }), { wrapper });
    await waitFor(() => expect(result.current.count).toBe(0));

    act(() => { result.current.add.mutate({ itemId: "item-1", quantity: 2 }); });
    await waitFor(() => expect(result.current.count).toBe(1)); // pending addition counted right away

    api.orders.mockResolvedValue([saved]);
    await act(async () => { resolveAdd(saved); });
    await waitFor(() => expect(result.current.add.isSuccess).toBe(true));
    expect(result.current.count).toBe(saved.lines.length);
    expect(api.addItem).toHaveBeenCalledWith(empty, "item-1", 2);
  });
});
