import { act, waitFor } from "@testing-library/react";
import { renderHook } from "../test/intl";
import { describe, expect, it } from "vitest";
import { ApiError } from "./api";
import { useErrorMessage } from "./i18n";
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

describe("useErrorMessage", () => {
  it("keeps the portal's own validation messages but hides unexpected errors, in the active language", () => {
    const es = renderHook(() => useErrorMessage()).result.current;
    expect(es(new Error("Sin categoría"))).toBe("Sin categoría");
    expect(es(new TypeError("x is undefined"))).toBe("Ocurrió un error inesperado. Inténtalo de nuevo.");
    expect(es("boom")).toBe("Ocurrió un error inesperado. Inténtalo de nuevo.");
    const en = renderHook(() => useErrorMessage(), { language: "en" }).result.current;
    expect(en("boom")).not.toBe(es("boom"));
  });

  it("shows API validation details and conflict titles as sent, and a generic message otherwise", () => {
    const es = renderHook(() => useErrorMessage()).result.current;
    expect(es(new ApiError(400, { title: "x", errors: { quantity: ["Quantity must be between 1 and 300."] } }, null))).toBe("Quantity must be between 1 and 300.");
    expect(es(new ApiError(409, { title: "El pedido cambió." }, null))).toBe("El pedido cambió.");
    expect(es(new ApiError(403, { title: "Forbidden" }, null))).toBe("No tienes permiso para realizar esta acción.");
    const en = renderHook(() => useErrorMessage(), { language: "en" }).result.current;
    expect(en(new ApiError(403, { title: "Forbidden" }, null))).not.toBe("No tienes permiso para realizar esta acción.");
  });
});
