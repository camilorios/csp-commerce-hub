import { screen } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { render } from "../../../test/intl";
import { customerAdmin, finance, operator } from "../../../test/fixtures";
import type { Me } from "../../../lib/types";

const session: { me: Me } = { me: operator };
const replace = vi.fn();
vi.mock("next/navigation", () => ({ useRouter: () => ({ replace, push: vi.fn(), refresh: vi.fn() }) }));
vi.mock("../../../lib/session", () => ({ useSession: () => ({ me: session.me }) }));

const { default: ConsoleLayout } = await import("./layout");

describe("partner console guard (ACCESS-AUTO-02)", () => {
  beforeEach(() => replace.mockReset());

  it.each([["PartnerOperator", operator], ["FinanceAnalyst", finance]] as const)("lets partner staff (%s) in", (_role, me) => {
    session.me = me;
    render(<ConsoleLayout><p>consola</p></ConsoleLayout>);
    expect(screen.getByText("consola")).toBeInTheDocument();
    expect(replace).not.toHaveBeenCalled();
  });

  it("sends a customer user (even a Global Administrator) back to the self-service portal", () => {
    session.me = customerAdmin;
    render(<ConsoleLayout><p>consola</p></ConsoleLayout>);
    expect(screen.queryByText("consola")).not.toBeInTheDocument();
    expect(screen.getByRole("alert")).toHaveTextContent("Esta consola es solo para el equipo del partner.");
    expect(screen.getByRole("link", { name: "Ir al portal de autoservicio" })).toHaveAttribute("href", "/portal");
    expect(replace).toHaveBeenCalledWith("/portal");
  });
});
