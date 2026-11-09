import { screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { OrderTimeline, orderTimeline } from "../components/OrderTimeline";
import { order } from "../test/fixtures";
import { render, renderHook } from "../test/intl";
import { ApiError, createApi, provisioningErrorKey } from "./api";
import { useErrorMessage } from "./i18n";
import type { ProvisioningReadiness } from "./types";

/** PROV-AUTO-01: the provisioning call, its error messages and the "pending provisioning" step of the timeline. */
describe("provisioning (PROV-AUTO-01)", () => {
  it("treats an empty 202 as success instead of an unexpected error (the original bug)", async () => {
    const impl = vi.fn(async () => new Response(null, { status: 202 })) as unknown as typeof fetch;
    const api = createApi("https://api.example.test", async () => "t", impl);

    await expect(api.provision(order({ status: "Approved" }), false, "ORD-1")).resolves.toBeUndefined();
  });

  it("maps each refusal code to a clear Spanish message with the support reference", () => {
    const { result } = renderHook(() => useErrorMessage());
    const problem = (code: string, status = 409) =>
      new ApiError(status, { title: "Live provisioning is not enabled (writes are DryRun).", code, correlationId: "c0ffee12abcd" }, "c0ffee12abcd");

    expect(result.current(problem("provisioning-write-disabled", 503))).toBe(
      "No se pudo aprovisionar: el modo de escritura de Partner Center está deshabilitado (PARTNER_CENTER_WRITE_MODE=Disabled). (ref. c0ffee12abcd)");
    expect(result.current(problem("provisioning-tenant-not-allowed"))).toContain("lista permitida de escritura");
    expect(result.current(problem("provisioning-attestation-missing"))).toContain("atestación");
    expect(result.current(problem("provisioning-partner-center-error"))).toContain("Partner Center rechazó");
    // Any other server error still carries the reference for support.
    expect(result.current(new ApiError(500, { correlationId: "abc12345" }, null))).toBe("Ocurrió un error inesperado. Inténtalo de nuevo. (ref. abc12345)");
    expect(provisioningErrorKey("something-else")).toBeNull();
  });

  const readiness = (over: Partial<ProvisioningReadiness>): ProvisioningReadiness => ({
    writeMode: "Live", autoProvision: true, liveAllowed: true, automatic: true, blockedCode: null, ...over,
  });

  it("shows an approved order held for provisioning, with the reason for the partner only", () => {
    const approved = order({ status: "Approved", submittedAt: "2026-11-09T10:00:00Z", customerApprovedAt: "2026-11-09T10:00:00Z", partnerReviewedAt: "2026-11-09T11:00:00Z" });
    const held = readiness({ automatic: false, liveAllowed: false, blockedCode: "provisioning-tenant-not-allowed" });
    const steps = orderTimeline(approved, held);
    expect(steps[3]).toMatchObject({ label: "pendingProvisioning", state: "current", detail: { kind: "pendingProvisioning", code: "provisioning-tenant-not-allowed" } });

    const { unmount } = render(<OrderTimeline order={approved} readiness={held} partner />);
    expect(screen.getByText("Aprobado, pendiente de aprovisionamiento")).toBeInTheDocument();
    expect(screen.getByText(/No se aprovisiona automáticamente: .*lista permitida/)).toBeInTheDocument();
    unmount();

    render(<OrderTimeline order={approved} readiness={held} />);
    expect(screen.getByText("Tu proveedor completará el aprovisionamiento en Microsoft.")).toBeInTheDocument();
    expect(screen.queryByText(/lista permitida/)).toBeNull();
  });

  it("explains why an old or pre-activation order was not provisioned automatically (PROV-AUTO-02)", () => {
    const approved = order({ status: "Approved", submittedAt: "Mon 2026-11-09 5:00 AM (UTC-05:00)", customerApprovedAt: "Mon 2026-11-09 5:00 AM (UTC-05:00)", partnerReviewedAt: "Mon 2026-11-09 6:00 AM (UTC-05:00)" });
    expect(provisioningErrorKey("provisioning-auto-order-too-old")).toBe("autoOrderTooOld");
    expect(provisioningErrorKey("provisioning-auto-order-predates-activation")).toBe("autoOrderPredatesActivation");

    const { unmount } = render(<OrderTimeline order={approved} readiness={readiness({ automatic: false, blockedCode: "provisioning-auto-order-too-old" })} partner />);
    expect(screen.getByText(/No se aprovisiona automáticamente: .*ventana de aprovisionamiento automático/)).toBeInTheDocument();
    unmount();
    render(<OrderTimeline order={approved} readiness={readiness({ automatic: false, blockedCode: "provisioning-auto-order-predates-activation" })} partner />);
    expect(screen.getByText(/No se aprovisiona automáticamente: .*antes de activar el aprovisionamiento automático/)).toBeInTheDocument();

    const { result } = renderHook(() => useErrorMessage());
    expect(result.current(new ApiError(409, { code: "provisioning-auto-order-too-old" }, null))).toContain("ventana de aprovisionamiento automático");
  });

  it("shows automatic provisioning in progress, then done or failed with retry", () => {
    const base = { submittedAt: "2026-11-09T10:00:00Z", customerApprovedAt: "2026-11-09T10:00:00Z", partnerReviewedAt: "2026-11-09T11:00:00Z" };
    expect(orderTimeline(order({ status: "Provisioning", ...base }), readiness({}))[3])
      .toMatchObject({ label: "provisioning", state: "current", detail: { kind: "provisioningAuto" } });
    expect(orderTimeline(order({ status: "Provisioned", ...base }), readiness({})).map((s) => s.state)).toEqual(["done", "done", "done", "done", "done"]);

    render(<OrderTimeline order={order({ status: "ProvisioningFailed", ...base })} readiness={readiness({})} partner />);
    expect(screen.getByText(/Reintentar aprovisionamiento/)).toBeInTheDocument();
  });
});
