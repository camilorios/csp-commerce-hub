import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { render } from "../test/intl";
import { AuthTestProvider, type PortalAuth } from "./auth";
import { SessionProvider, useSession } from "./session";

vi.mock("../components/Providers", () => ({
  usePortalConfig: () => ({ apiBaseUrl: "https://api.test", brand: { name: "Tigo Business", supportEmail: null } }),
}));

const TENANT = "9e3d6e01-5b2a-4c3d-9e8f-0a1b2c3d4e5f";
const OID = "aaaaaaaa-0000-0000-0000-00000000000a";
const signOut = vi.fn();
const auth: PortalAuth = {
  simulated: false, signedIn: true, inProgress: false, userLabel: null, signIn: () => {}, signOut,
  getToken: async () => "token", identity: { tenantId: TENANT, objectId: OID },
};

function Hello() {
  const { me } = useSession();
  return <p>hola {me.name}</p>;
}

function show(getToken = auth.getToken) {
  render(
    <AuthTestProvider value={{ ...auth, getToken }}>
      <SessionProvider fallback={<p>cargando</p>}><Hello /></SessionProvider>
    </AuthTestProvider>,
  );
}

const json = (status: number, body: unknown, headers: Record<string, string> = {}) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json", ...headers } });

describe("SessionProvider (ACCESS-AUTO-02): a profile that cannot load shows the access screen with the reason", () => {
  const fetchMock = vi.fn<typeof fetch>();
  beforeEach(() => {
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
    vi.spyOn(console, "error").mockImplementation(() => {});
  });
  afterEach(() => vi.unstubAllGlobals());

  it("the reported case: a customer tenant the API does not know (401 TenantNotCustomer) is explained, not «No se pudo cargar tu perfil»", async () => {
    fetchMock.mockResolvedValue(json(401, { title: "x", code: "TenantNotCustomer", tenantId: TENANT }, { "X-Correlation-ID": "corr-42" }));
    show();

    expect(await screen.findByRole("alert")).toHaveTextContent("Tu organización de Microsoft no es cliente de este portal, o aún no está sincronizada desde Partner Center.");
    expect(screen.queryByText(/No se pudo cargar tu perfil/)).not.toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Cómo obtener la vista del portal" })).toBeInTheDocument();
    expect(screen.getByText("TenantNotCustomer")).toBeInTheDocument();
    expect(screen.getByText(TENANT)).toBeInTheDocument();
    expect(screen.getByText(OID)).toBeInTheDocument();
    expect(screen.getByText("corr-42")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Cerrar sesión" }));
    expect(signOut).toHaveBeenCalled();
  });

  it("«Volver a intentar» loads the profile again", async () => {
    fetchMock.mockResolvedValueOnce(json(500, { title: "boom" }))
      .mockResolvedValueOnce(json(200, { objectId: OID, name: "Ada", tenantId: TENANT, isHomeTenant: false, isPartnerStaff: false, partnerRoles: [], organizations: [], access: null }));
    show();

    expect(await screen.findByRole("alert")).toHaveTextContent("El portal no respondió como esperábamos");
    await userEvent.click(screen.getByRole("button", { name: "Volver a intentar" }));
    expect(await screen.findByText("hola Ada")).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledTimes(2);
  });

  it("a network failure says so", async () => {
    fetchMock.mockRejectedValue(new TypeError("Failed to fetch"));
    show();
    expect(await screen.findByRole("alert")).toHaveTextContent("No pudimos conectar con el portal");
  });

  it("a token that cannot be obtained because the consent is still propagating says to wait and sign in again", async () => {
    show(async () => { throw Object.assign(new Error("AADSTS65001: The user or administrator has not consented"), { errorCode: "consent_required" }); });
    expect(await screen.findByRole("alert")).toHaveTextContent("puede tardar unos minutos en aplicarse: cierra sesión, espera unos minutos y vuelve a entrar");
    expect(fetchMock).not.toHaveBeenCalled();
  });
});
