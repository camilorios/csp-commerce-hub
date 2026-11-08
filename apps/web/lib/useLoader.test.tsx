import { act, waitFor } from "@testing-library/react";
import { renderHook } from "../test/intl";
import { describe, expect, it } from "vitest";
import { useLoader } from "./useLoader";

describe("useLoader", () => {
  it("never returns data loaded for previous dependencies", async () => {
    const pending: Record<string, (v: string) => void> = {};
    const load = (org: string) => () => new Promise<string>((resolve) => { pending[org] = resolve; });
    const { result, rerender } = renderHook(({ org }) => useLoader(load(org), [org]), { initialProps: { org: "A" } });

    await act(async () => pending.A("cart of A"));
    expect(result.current.data).toBe("cart of A");

    // Switching organization: A's data must disappear immediately, even before B answers.
    rerender({ org: "B" });
    expect(result.current.data).toBeNull();
    expect(result.current.loading).toBe(true);

    await act(async () => pending.B("cart of B"));
    expect(result.current.data).toBe("cart of B");
  });

  it("keeps showing current data during a plain reload", async () => {
    let n = 0;
    const { result } = renderHook(() => useLoader(() => Promise.resolve(++n), ["same"]));
    await waitFor(() => expect(result.current.data).toBe(1));
    act(() => result.current.reload());
    expect(result.current.data).toBe(1);
    await waitFor(() => expect(result.current.data).toBe(2));
  });
});

describe("errorMessage", () => {
  it("keeps the portal's own validation messages but hides unexpected errors", async () => {
    const { errorMessage } = await import("./useLoader");
    expect(errorMessage(new Error("Sin categoría"))).toBe("Sin categoría");
    expect(errorMessage(new TypeError("x is undefined"))).toBe("Ocurrió un error inesperado. Inténtalo de nuevo.");
    expect(errorMessage("boom")).toBe("Ocurrió un error inesperado. Inténtalo de nuevo.");
  });
});
