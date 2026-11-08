import { screen } from "@testing-library/react";
import { render } from "../../test/intl";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "../../lib/api";
import { StatementPdfButton, statementPdfFileName } from "./StatementPdfButton";

const statement = { id: "st-1", number: "EC-G016907411-1A2B3C4D" };

describe("StatementPdfButton", () => {
  afterEach(() => vi.restoreAllMocks());

  it("downloads the server PDF with the statement's file name", async () => {
    const blob = new Blob(["%PDF-1.7"], { type: "application/pdf" });
    const statementPdf = vi.fn().mockResolvedValue(blob);
    const createObjectURL = vi.fn().mockReturnValue("blob:statement");
    Object.assign(URL, { createObjectURL, revokeObjectURL: vi.fn() });
    const clicked: HTMLAnchorElement[] = [];
    vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(function (this: HTMLAnchorElement) { clicked.push(this); });

    render(<StatementPdfButton api={{ statementPdf }} organizationId="org-1" statement={statement} />);
    await userEvent.click(screen.getByRole("button", { name: "Descargar PDF" }));

    expect(statementPdf).toHaveBeenCalledWith("org-1", "st-1");
    expect(createObjectURL).toHaveBeenCalledWith(blob);
    expect(clicked).toHaveLength(1);
    expect(clicked[0].download).toBe("estado-de-cuenta-EC-G016907411-1A2B3C4D.pdf");
    expect(clicked[0].href).toBe("blob:statement");
    expect(screen.getByRole("button", { name: "Descargar PDF" })).toBeEnabled();
  });

  it("shows the API error in Spanish", async () => {
    const statementPdf = vi.fn().mockRejectedValue(new ApiError(404, null, null));

    render(<StatementPdfButton api={{ statementPdf }} organizationId="org-1" statement={statement} />);
    await userEvent.click(screen.getByRole("button", { name: "Descargar PDF" }));

    expect(await screen.findByRole("alert")).toHaveTextContent("No se pudo descargar el PDF: No se encontró el recurso o no tienes acceso a él.");
  });

  it("builds the same safe file name as the API", () => {
    expect(statementPdfFileName('EC-1/2"\r\nx')).toBe("estado-de-cuenta-EC-1-2---x.pdf");
  });
});
