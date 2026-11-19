import { describe, expect, it, vi } from "vitest";
import { ORG, order } from "../test/fixtures";
import { ApiError, apiErrorKey, createApi, ensureDraft } from "./api";

function fakeFetch(responses: Array<{ status: number; body?: unknown; headers?: Record<string, string> }>) {
  const calls: Array<{ url: string; init: RequestInit }> = [];
  const impl = vi.fn(async (url: string | URL | Request, init?: RequestInit) => {
    calls.push({ url: String(url), init: init ?? {} });
    const next = responses.shift() ?? { status: 500 };
    return new Response(next.body === undefined ? null : JSON.stringify(next.body), {
      status: next.status,
      headers: { "Content-Type": "application/json", ...next.headers },
    });
  });
  return { impl: impl as unknown as typeof fetch, calls };
}

describe("api client", () => {
  it("sends the bearer token and builds encoded URLs", async () => {
    const { impl, calls } = fakeFetch([{ status: 200, body: { items: [], page: 1, pageSize: 50, totalCount: 0 } }]);
    const api = createApi("https://api.example.test", async () => "token-123", impl);

    await api.catalog(ORG, { search: "e5 & teams" });

    expect(calls[0].url).toBe(`https://api.example.test/api/v1/marketplace/items?organizationId=${ORG}&page=1&pageSize=50&search=e5+%26+teams`);
    expect((calls[0].init.headers as Record<string, string>).Authorization).toBe("Bearer token-123");
  });

  it("posts workflow actions with the concurrency stamp", async () => {
    const { impl, calls } = fakeFetch([{ status: 200, body: order({ status: "Rejected" }) }]);
    const api = createApi("https://api.example.test", async () => "t", impl);

    await api.reject(order({ status: "PendingCustomerApproval" }), "Sin presupuesto");

    expect(calls[0].url).toBe(`https://api.example.test/api/v1/organizations/${ORG}/orders/order-1/reject`);
    expect(calls[0].init.method).toBe("POST");
    expect(JSON.parse(String(calls[0].init.body))).toEqual({ concurrencyStamp: "stamp-1", reason: "Sin presupuesto" });
  });

  it("keeps the problem details and correlation ID of a failed call", async () => {
    const { impl } = fakeFetch([
      { status: 400, body: { title: "One or more validation errors occurred.", errors: { quantity: ["Quantity must be between 1 and 300."] } } },
      { status: 403, body: { title: "Forbidden" }, headers: { "X-Correlation-ID": "corr-1" } },
    ]);
    const api = createApi("https://api.example.test", async () => "t", impl);

    const validation = (await api.me().catch((e: unknown) => e)) as ApiError;
    const forbidden = (await api.me().catch((e: unknown) => e)) as ApiError;

    expect(validation).toBeInstanceOf(ApiError);
    // Shown in the active language by useErrorMessage (lib/i18n): details as sent, a generic message per status.
    expect(validation.problem?.errors).toEqual({ quantity: ["Quantity must be between 1 and 300."] });
    expect(apiErrorKey(forbidden.status)).toBe("forbidden");
    expect(forbidden.correlationId).toBe("corr-1");
  });

  it("ensureDraft asks the API for the caller's own draft in a single idempotent call", async () => {
    const fetch = fakeFetch([{ status: 200, body: order() }]);

    const draft = await ensureDraft(createApi("https://x.test", async () => "t", fetch.impl), ORG);

    expect(draft.id).toBe("order-1");
    expect(fetch.calls).toHaveLength(1);
    expect(fetch.calls[0].init.method).toBe("POST");
    expect(fetch.calls[0].url).toContain(`/organizations/${ORG}/orders/draft`);
  });
  it("downloads the statement PDF as a blob with the bearer token", async () => {
    const impl = vi.fn(async () => new Response("%PDF-1.7", { status: 200, headers: { "Content-Type": "application/pdf" } }));
    const api = createApi("https://api.example.test", async () => "t", impl as unknown as typeof fetch);

    const blob = await api.statementPdf(ORG, "st-1");

    expect(impl).toHaveBeenCalledWith(`https://api.example.test/api/v1/organizations/${ORG}/statements/st-1/pdf`, expect.objectContaining({ method: "GET" }));
    expect(await blob.text()).toBe("%PDF-1.7");
  });
  it("ACCESS-AUTO-01: lists an organization's members read-only and exposes no way to request or grant access", async () => {
    const { impl, calls } = fakeFetch([{ status: 200, body: [] }]);
    const api = createApi("https://api.example.test", async () => "t", impl);

    await api.members(ORG);

    expect(calls[0].url).toBe(`https://api.example.test/api/v1/organizations/${ORG}/members`);
    expect(calls[0].init.method ?? "GET").toBe("GET");
    expect(Object.keys(api).filter((k) => /access|addMember/i.test(k))).toEqual([]);
  });
});

describe("change log query (SYNC-ONLINE-01)", () => {
  it("sends only the filters that have a value, plus paging", async () => {
    const { changeLogQuery } = await import("./api");
    expect(changeLogQuery({ organizationId: "o1", action: "Increase", user: "  ana@contoso.test ", source: undefined, result: "" }, { page: "2", pageSize: "50" }))
      .toBe("organizationId=o1&action=Increase&user=ana%40contoso.test&page=2&pageSize=50");
    expect(changeLogQuery({})).toBe("");
  });
});
