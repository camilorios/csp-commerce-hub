import { screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { render } from "../test/intl";
import { customerUser } from "../test/fixtures";
import { accessViewFromMe, type AccessReason } from "../lib/accessErrors";
import type { CustomerAccessReason, Me } from "../lib/types";
import { AccessDeniedPanel } from "./AccessDeniedPanel";

const TENANT = "c0ffee00-0000-4000-8000-00000000c001";
const denied = (reason: CustomerAccessReason): Me => ({
  ...customerUser, organizations: [], tenantId: TENANT, access: { granted: false, reason, message: "from the API" },
});
const HOW = "Cómo obtener la vista del portal";

describe("AccessDeniedPanel (ACCESS-AUTO-01/02)", () => {
  it("tells a non Global Administrator to activate the role with PIM and sign in again", () => {
    const onSignOut = vi.fn();
    const onRetry = vi.fn();
    render(<AccessDeniedPanel view={accessViewFromMe(denied("NotGlobalAdmin"))} brand="Tigo Business" supportEmail="soporte@partner.test"
      onSignOut={onSignOut} onRetry={onRetry} />);

    expect(screen.getByRole("alert")).toHaveTextContent(
      "Solo los Administradores globales de tu organización pueden entrar. Si usas PIM, activa el rol antes de iniciar sesión.");
    expect(screen.getByRole("heading", { name: "¿Usas Privileged Identity Management (PIM)?" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Escribir a tu proveedor" })).toHaveAttribute("href", expect.stringMatching(/^mailto:soporte@partner\.test\?subject=/));
    expect(screen.getByText(TENANT)).toBeInTheDocument();
    expect(screen.getByText("NotGlobalAdmin")).toBeInTheDocument();
    screen.getByRole("button", { name: "Cerrar sesión" }).click();
    screen.getByRole("button", { name: "Volver a intentar" }).click();
    expect(onSignOut).toHaveBeenCalledOnce();
    expect(onRetry).toHaveBeenCalledOnce();
  });

  it("always says how to ask for access: Global Administrator with PIM, the organization's admin or the account executive", () => {
    render(<AccessDeniedPanel view={{ reason: "TenantNotCustomer" }} brand="Tigo Business" supportEmail={null} />);

    expect(screen.getByRole("heading", { name: HOW })).toBeInTheDocument();
    expect(screen.getByText(/Administrador global de tu organización en Microsoft Entra.*PIM, actívalo antes de iniciar sesión/)).toBeInTheDocument();
    expect(screen.getByText(/pide a un Administrador global de tu organización.*ejecutivo de cuenta de Tigo Business/)).toBeInTheDocument();
    expect(screen.getByText(/cierra sesión y vuelve a entrar.*puede tardar unos minutos/)).toBeInTheDocument();
  });

  it.each([
    ["TenantNotCustomer", "Tu organización de Microsoft no es cliente de este portal, o aún no está sincronizada desde Partner Center."],
    ["OrganizationSuspended", "El acceso de tu organización a este portal está suspendido. Contacta a tu proveedor."],
    ["WidsMissing", "No pudimos comprobar tus roles de Microsoft Entra: tu sesión no incluye los roles de directorio. Avisa a tu proveedor."],
    ["GdapInactive", "Tu organización no tiene una relación de administración delegada (GDAP) activa con tu proveedor. Contáctalo para renovarla."],
  ] as const)("explains %s without the PIM steps", (reason, text) => {
    render(<AccessDeniedPanel view={accessViewFromMe(denied(reason))} brand="Tigo Business" supportEmail={null} />);

    expect(screen.getByRole("alert")).toHaveTextContent(text);
    expect(screen.queryByRole("heading", { name: /PIM/ })).not.toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Escribir a tu proveedor" })).not.toBeInTheDocument();
  });

  it.each<[AccessReason, RegExp]>([
    ["TokenExpired", /Tu sesión expiró/],
    ["SessionInvalid", /No pudimos validar tu sesión/],
    ["PortalMisconfigured", /configuración de la aplicación/],
    ["CustomerTenantsDisabled", /aún no está habilitado para organizaciones cliente/],
    ["ConsentPending", /puede tardar unos minutos en aplicarse: cierra sesión, espera unos minutos y vuelve a entrar/],
    ["SignInIncomplete", /No pudimos completar tu sesión/],
    ["Forbidden", /no tiene permiso para ver el portal/],
    ["PartnerRoleMissing", /PlatformAdmin, PartnerOperator o FinanceAnalyst/],
  ])("ACCESS-AUTO-02: %s has its own message, how to get access and a way out", (reason, text) => {
    render(<AccessDeniedPanel view={{ reason, code: "X1", correlationId: "corr-1" }} brand="Tigo Business" supportEmail={null}
      onSignOut={() => {}} onRetry={() => {}} />);

    expect(screen.getByRole("heading", { name: "No puedes entrar al portal" })).toBeInTheDocument();
    expect(screen.getByRole("alert")).toHaveTextContent(text);
    expect(screen.getByRole("heading", { name: HOW })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Cerrar sesión" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Volver a intentar" })).toBeInTheDocument();
    expect(screen.getByText("X1")).toBeInTheDocument();
    expect(screen.getByText("corr-1")).toBeInTheDocument();
  });

  it.each<[AccessReason, RegExp]>([
    ["ServerError", /no respondió como esperábamos/],
    ["Network", /No pudimos conectar con el portal/],
  ])("ACCESS-AUTO-02: %s offers to try again instead of access steps", (reason, text) => {
    render(<AccessDeniedPanel view={{ reason }} brand="Tigo Business" supportEmail={null} onSignOut={() => {}} onRetry={() => {}} />);

    expect(screen.getByRole("heading", { name: "No pudimos abrir el portal" })).toBeInTheDocument();
    expect(screen.getByRole("alert")).toHaveTextContent(text);
    expect(screen.queryByRole("heading", { name: HOW })).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Volver a intentar" })).toHaveClass("primary");
  });

  it("has a neutral text for an account without organizations nor a reason", () => {
    render(<AccessDeniedPanel view={accessViewFromMe({ ...customerUser, organizations: [], access: null })} brand="Tigo Business" supportEmail={null} />);

    expect(screen.getByRole("alert")).toHaveTextContent("Tu cuenta no está asociada a ninguna organización de este portal.");
  });

  it("speaks English", () => {
    render(<AccessDeniedPanel view={{ reason: "ConsentPending" }} brand="Tigo Business" supportEmail={null} onSignOut={() => {}} />, { language: "en" });

    expect(screen.getByRole("heading", { name: "How to get the portal view" })).toBeInTheDocument();
    expect(screen.getByText(/ask your Tigo Business account executive/)).toBeInTheDocument();
    expect(screen.getByRole("alert")).toHaveTextContent("sign out, wait a few minutes and sign in again");
  });

  it("ACCESS-AUTO-03: Partner Center unavailable is temporary: retry first, no access steps", () => {
    render(<AccessDeniedPanel view={{ reason: "PartnerCenterUnavailable", code: "PartnerCenterUnavailable" }} brand="Tigo Business" supportEmail={null}
      onSignOut={() => {}} onRetry={() => {}} />);

    expect(screen.getByRole("alert")).toHaveTextContent("No pudimos confirmar con Microsoft Partner Center que tu organización es cliente");
    expect(screen.getByRole("heading", { name: /No pudimos abrir el portal/ })).toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: HOW })).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Volver a intentar" })).toHaveClass("primary");
  });

  it("ACCESS-AUTO-03: AADSTS650052 says to tell the provider, without the Global Administrator steps", () => {
    render(<AccessDeniedPanel view={{ reason: "AppNotFullyAuthorized", code: "AADSTS650052" }} brand="Tigo Business" supportEmail={null} />, { language: "en" });

    expect(screen.getByRole("alert")).toHaveTextContent("Authorizing again does not fix it");
    expect(screen.queryByRole("heading", { name: "How to get the portal view" })).not.toBeInTheDocument();
    expect(screen.getByText("AADSTS650052")).toBeInTheDocument();
  });
});
