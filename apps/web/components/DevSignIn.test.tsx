import { screen, waitFor } from "@testing-library/react";
import { render } from "../test/intl";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { DEV_USER_KEY, usePortalAuth } from "../lib/auth";
import { readConfigFromEnv } from "../lib/config";
import { DevSignIn } from "./DevSignIn";
import { Providers } from "./Providers";

const push = vi.fn();
vi.mock("next/navigation", () => ({ useRouter: () => ({ push, replace: vi.fn() }) }));

const users = [
  { key: "partner-admin", name: "Ana Admin (partner)", email: "ana@partner.dev.test", description: "Partner · PlatformAdmin", isPartner: true },
  { key: "customer-user", name: "Bruno Comprador", email: "bruno@contoso.dev.test", description: "Contoso · usuario", isPartner: false },
];

function Probe() {
  const auth = usePortalAuth();
  return (
    <>
      <p>{auth.signedIn ? `dentro: ${auth.userLabel}` : "fuera"}</p>
      <button onClick={() => void auth.getToken().then((t) => (document.title = t))}>token</button>
      {!auth.signedIn && <DevSignIn />}
    </>
  );
}

describe("simulated sign-in (PORTAL_AUTH_MODE=dev)", () => {
  beforeEach(() => {
    sessionStorage.clear();
    vi.stubGlobal("fetch", vi.fn(async () => new Response(JSON.stringify(users), { status: 200 })));
  });
  afterEach(() => vi.unstubAllGlobals());

  it("skips MSAL, shows the warning banner and signs in as the chosen test user", async () => {
    const config = readConfigFromEnv({ PORTAL_AUTH_MODE: "dev", NODE_ENV: "development", PORTAL_API_BASE_URL: "http://localhost:5080" });
    render(<Providers config={config}><Probe /></Providers>);

    expect(await screen.findByText(/Modo de desarrollo: inicio de sesión simulado/)).toBeInTheDocument();
    expect(screen.getByText("fuera")).toBeInTheDocument();
    const select = await screen.findByLabelText("Usuario de prueba");
    await waitFor(() => expect(select).toBeEnabled());
    expect(fetch).toHaveBeenCalledWith("http://localhost:5080/api/v1/dev/users");

    await userEvent.selectOptions(select, "customer-user");
    await userEvent.click(screen.getByRole("button", { name: "Entrar" }));

    expect(await screen.findByText("dentro: Bruno Comprador")).toBeInTheDocument();
    expect(JSON.parse(sessionStorage.getItem(DEV_USER_KEY)!)).toEqual({ key: "customer-user", name: "Bruno Comprador" });
    expect(push).toHaveBeenCalledWith("/portal");
    await userEvent.click(screen.getByRole("button", { name: "token" }));
    await waitFor(() => expect(document.title).toBe("dev.customer-user"));
  });
});
