import { ServerError } from "@azure/msal-browser";
import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { render } from "../test/intl";
import { ConsentGranted, SignInError, type SignInErrorProps } from "./SignInError";

vi.mock("next/navigation", () => ({ useRouter: () => ({ refresh: vi.fn(), replace: vi.fn(), push: vi.fn() }) }));

const PORTAL = "ed6c0188-0a1a-4053-b307-788e5452229c";
const TENANT = "9e3d6e01-5b2a-4c3d-9e8f-0a1b2c3d4e5f";
const brand = { name: "CSP Commerce Hub", primaryColor: "#00377B", onPrimaryColor: "#FFFFFF", logoPath: null, supportEmail: "soporte@example.com" };
const consentError = new ServerError("invalid_client", "msal",
  `AADSTS650052: The app is trying to access a service '260de6b2-077a-4abb-8605-e4c4fd0f8e98'(csp-commerce-hub-api-dev) that your organization '${TENANT}' lacks a service principal for.\r\nTrace ID: trace-1234 Correlation ID: corr-5678 Timestamp: 2026-11-08 20:01:02Z`);

// 65001: the organization has not consented yet (the message names no tenant: the link uses "organizations").
const notConsented = new ServerError("invalid_grant", "msal",
  `AADSTS65001: The user or administrator has not consented to use the application with ID '${PORTAL}' named 'csp-commerce-hub-portal-dev'.\r\nTrace ID: trace-1234 Correlation ID: corr-5678 Timestamp: 2026-11-08 20:01:02Z`);

function show(props: Partial<SignInErrorProps> = {}, language: "es" | "en" = "es") {
  const onRetry = vi.fn();
  render(
    <SignInError brand={brand} clientId={PORTAL} reason="redirectFailed" detail={consentError} occurredAt="2026-11-08T20:01:03.000Z" onRetry={onRetry} {...props} />,
    { language },
  );
  return { onRetry };
}

describe("SignInError (AUTH-01)", () => {
  it("AADSTS65001: explains the missing authorization and links the customer's admin consent", () => {
    show({ detail: notConsented });
    expect(screen.getByRole("heading", { level: 1, name: "Tu organización aún no ha autorizado CSP Commerce Hub" })).toBeVisible();
    expect(screen.getByRole("alert")).toHaveTextContent("Pide a tu administrador de Microsoft 365 (Administrador global) que autorice CSP Commerce Hub");
    // ACCESS-AUTO-02: Entra sends the administrator back to this portal, not to the app's first reply URL (localhost).
    // ACCESS-AUTO-03: one app, so the link consents to the portal itself (its single service principal).
    expect(screen.getByRole("link", { name: "Autorizar como administrador" })).toHaveAttribute("href",
      `https://login.microsoftonline.com/organizations/adminconsent?client_id=${PORTAL}&redirect_uri=${encodeURIComponent(`${window.location.origin}/`)}`);
    expect(screen.getByText(/puede tardar unos minutos en aplicarlo.*cierra sesión, espera unos minutos y vuelve a entrar/)).toBeVisible();
    expect(screen.getByRole("button", { name: "Copiar enlace" })).toBeVisible();
    // Entra's raw English text is never shown.
    expect(screen.queryByText(/lacks a service principal/)).not.toBeInTheDocument();
  });

  it("keeps the technical details folded for support", async () => {
    show();
    const details = screen.getByText("Detalles técnicos para soporte").closest("details")!;
    expect(details).not.toHaveAttribute("open");
    await userEvent.click(screen.getByText("Detalles técnicos para soporte"));
    expect(details).toHaveAttribute("open");
    const scope = within(details);
    expect(scope.getByText("AADSTS650052 (invalid_client)")).toBeVisible();
    expect(scope.getByText("trace-1234")).toBeVisible();
    expect(scope.getByText("corr-5678")).toBeVisible();
    expect(scope.getByText("2026-11-08 20:01:02Z")).toBeVisible();
    expect(scope.getByText(TENANT)).toBeVisible();
    expect(scope.getByRole("link", { name: "soporte@example.com" })).toHaveAttribute("href", "mailto:soporte@example.com");
  });

  it("retries on demand", async () => {
    const { onRetry } = show();
    await userEvent.click(screen.getByRole("button", { name: "Volver a intentar" }));
    expect(onRetry).toHaveBeenCalledOnce();
  });

  it("ACCESS-AUTO-03: AADSTS650052 has its own message and no consent link (consenting again does not fix it)", () => {
    show();
    expect(screen.getByRole("heading", { level: 1, name: "Falta autorizar una aplicación del proveedor" })).toBeVisible();
    expect(screen.getByRole("alert")).toHaveTextContent("Volver a autorizar no lo resuelve");
    expect(screen.queryByRole("link", { name: "Autorizar como administrador" })).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Volver a intentar" })).toHaveClass("primary");
    expect(screen.queryByText(/lacks a service principal/)).not.toBeInTheDocument();
  });

  it("ACCESS-AUTO-03: AADSTS650052 in English", () => {
    show({}, "en");
    expect(screen.getByRole("heading", { level: 1, name: "An app of the provider isn't authorized" })).toBeVisible();
    expect(screen.getByRole("alert")).toHaveTextContent("Authorizing again doesn't fix it");
  });

  it("speaks English too", () => {
    show({ detail: notConsented }, "en");
    expect(screen.getByRole("heading", { level: 1, name: "Your organization hasn't authorized CSP Commerce Hub yet" })).toBeVisible();
    expect(screen.getByRole("link", { name: "Authorize as administrator" })).toBeVisible();
  });

  it("other errors: their own message, no consent link, retry as the primary action", () => {
    show({ detail: new ServerError("access_denied", "c", "AADSTS53003: Access has been blocked by Conditional Access policies.") });
    expect(screen.getByRole("heading", { level: 1, name: "Tu organización bloqueó este inicio de sesión" })).toBeVisible();
    expect(screen.queryByRole("link", { name: "Autorizar como administrador" })).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Volver a intentar" })).toHaveClass("primary");
  });

  it("a browser that cannot start MSAL gets the initialization message", () => {
    show({ reason: "initFailed", detail: new Error("crypto_nonexistent"), onRetry: undefined });
    expect(screen.getByRole("heading", { level: 1, name: "No se pudo preparar el inicio de sesión" })).toBeVisible();
    expect(screen.queryByRole("button", { name: "Volver a intentar" })).not.toBeInTheDocument();
    expect(screen.getByText("2026-11-08T20:01:03.000Z", { exact: false })).toBeInTheDocument();
  });

  it("ACCESS-AUTO-02: tells that the consent can take a few minutes, in English too", () => {
    show({ detail: notConsented }, "en");
    expect(screen.getByText(/can take a few minutes to apply it.*sign out, wait a few minutes and sign in again/)).toBeVisible();
  });

  it("ACCESS-AUTO-02: AADSTS90094 (admin approval required) also offers the admin consent link", () => {
    show({ detail: new ServerError("access_denied", "msal", "AADSTS90094: Admin consent is required for the permissions requested by this application.") });
    expect(screen.getByRole("link", { name: "Autorizar como administrador" })).toBeVisible();
  });
});

describe("ConsentGranted (ACCESS-AUTO-02)", () => {
  it("explains the delay after the admin consent and signs in again", async () => {
    const onSignIn = vi.fn();
    render(<ConsentGranted brand={brand} tenant={TENANT} onSignIn={onSignIn} />);

    expect(screen.getByRole("heading", { level: 1, name: "Autorización registrada para CSP Commerce Hub" })).toBeVisible();
    expect(screen.getByRole("status")).toHaveTextContent("Puede tardar unos minutos en aplicarse");
    expect(screen.getByText(/actívalo antes de iniciar sesión/)).toBeVisible();
    expect(screen.getByText(TENANT)).toBeVisible();
    await userEvent.click(screen.getByRole("button", { name: "Iniciar sesión de nuevo" }));
    expect(onSignIn).toHaveBeenCalledOnce();
  });
});
