import { screen } from "@testing-library/react";
import { render } from "../../test/intl";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import type { CatalogItemAdmin } from "../../lib/types";
import { emptyDraft, toRequest } from "../../lib/useCases";
import { UseCaseEditor } from "./UseCaseEditor";

const catalog = [{ id: "c1", name: "Microsoft 365 Business Premium", sku: "BP-Y" }] as CatalogItemAdmin[];

describe("UseCaseEditor", () => {
  it("does not save until the form is valid, then sends catalog links by ID", async () => {
    const onSave = vi.fn();
    render(<UseCaseEditor initial={emptyDraft()} catalog={catalog} saving={false} onSave={onSave} onCancel={() => {}} />);
    const user = userEvent.setup();

    await user.click(screen.getByRole("button", { name: "Guardar" }));
    expect(onSave).not.toHaveBeenCalled();
    expect(screen.getByRole("alert")).toHaveTextContent("Escribe un título.");

    await user.type(screen.getByLabelText("Título"), "Respaldo de datos");
    await user.type(screen.getByLabelText("Identificador (URL)"), "respaldo");
    await user.type(screen.getByLabelText("Resumen"), "Copias de seguridad");
    await user.type(screen.getByLabelText("Servicio profesional"), "Configuración del respaldo");
    await user.type(screen.getByLabelText("Nombre visible"), "Business Premium");
    await user.selectOptions(screen.getByLabelText("Ítem del catálogo"), "c1");
    await user.click(screen.getByRole("button", { name: "+ Complemento" }));
    expect(screen.getAllByLabelText("Nombre visible")).toHaveLength(2);
    await user.type(screen.getAllByLabelText("Nombre visible")[1], "Microsoft 365 Backup");
    await user.click(screen.getByRole("button", { name: "Guardar" }));

    expect(onSave).toHaveBeenCalledTimes(1);
    const request = toRequest(onSave.mock.calls[0][0]);
    expect(request.slug).toBe("respaldo");
    expect(request.tiers![0].items!.map((i) => [i.role, i.licenseName, i.catalogItemId])).toEqual([
      ["Base", "Business Premium", "c1"],
      ["AddOn", "Microsoft 365 Backup", null],
    ]);
  });
});
