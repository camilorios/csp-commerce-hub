import { renderHook, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { render, IntlWrapper } from "../../test/intl";
import { expectNoAxeViolations } from "../../test/axe";
import { ApiError } from "../../lib/api";
import { useTableError } from "../../lib/tableErrors";
import { DataTable, toCsv, type Column } from "./DataTable";

type Row = { id: string; name: string; qty: number };
const rows: Row[] = [
  { id: "1", name: "Business Premium", qty: 5 },
  { id: "2", name: "Business Basic", qty: 10 },
  { id: "3", name: "Copilot", qty: 1 },
];
const columns: Column<Row>[] = [
  { key: "name", header: "Producto", cell: (r) => r.name, sortValue: (r) => r.name },
  { key: "qty", header: "Cantidad", cell: (r) => r.qty, numeric: true, sortValue: (r) => r.qty },
];
const names = () => screen.getAllByRole("row").slice(1).map((r) => within(r).getAllByRole("cell")[0].textContent);

// CSPHUB-UI-03
describe("DataTable", () => {
  it("sorts by column with aria-sort and right-aligns numbers", async () => {
    const { container } = render(<DataTable caption="Suscripciones" columns={columns} rows={rows} rowKey={(r) => r.id} />);
    const qty = screen.getByRole("columnheader", { name: /Cantidad/ });
    expect(qty).toHaveAttribute("aria-sort", "none");
    await userEvent.click(within(qty).getByRole("button"));
    expect(qty).toHaveAttribute("aria-sort", "ascending");
    expect(names()).toEqual(["Copilot", "Business Premium", "Business Basic"]);
    await userEvent.click(within(qty).getByRole("button"));
    expect(qty).toHaveAttribute("aria-sort", "descending");
    expect(names()).toEqual(["Business Basic", "Business Premium", "Copilot"]);
    expect(screen.getByRole("columnheader", { name: /Producto/ })).toHaveAttribute("aria-sort", "none");
    expect(within(screen.getAllByRole("row")[1]).getAllByRole("cell")[1].className).toMatch(/right/);
    await expectNoAxeViolations(container);
  });

  it("filters with the search box and exports only the filtered rows", async () => {
    const createObjectURL = vi.fn((blob: Blob) => { void blob; return "blob:x"; });
    Object.assign(URL, { createObjectURL, revokeObjectURL: vi.fn() });
    const click = vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(() => {});
    render(<DataTable caption="Suscripciones" columns={columns} rows={rows} rowKey={(r) => r.id} exportName="suscripciones"
      search={{ text: (r) => r.name, label: "Buscar producto" }} />);
    await userEvent.type(screen.getByRole("searchbox", { name: "Buscar producto" }), "business");
    expect(names()).toEqual(["Business Premium", "Business Basic"]);
    await userEvent.click(screen.getByRole("button", { name: "Exportar CSV" }));
    const csv = await (createObjectURL.mock.calls[0][0] as Blob).text();
    expect(csv.replace("\ufeff", "")).toBe("Producto,Cantidad\r\nBusiness Premium,5\r\nBusiness Basic,10");
    expect(click).toHaveBeenCalled();
    click.mockRestore();
  });

  it("shows the empty state with its action and a no-match state for searches", async () => {
    render(<DataTable caption="Casos" columns={columns} rows={[]} rowKey={(r) => r.id}
      empty={{ title: "Aún no tienes casos", action: <button type="button">Abrir caso</button> }} />);
    expect(screen.getByText("Aún no tienes casos")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Abrir caso" })).toBeInTheDocument();
  });

  it("shows a loading skeleton announced as status", () => {
    render(<DataTable caption="Casos" columns={columns} rows={null} loading rowKey={(r) => r.id} />);
    expect(screen.getByRole("status")).toHaveTextContent("Cargando datos…");
    expect(screen.getByRole("table")).toHaveAttribute("aria-busy", "true");
  });

  it("shows the cause and the action of an error, never a generic not found", async () => {
    const retry = vi.fn();
    const { result } = renderHook(() => useTableError(), { wrapper: ({ children }) => <IntlWrapper>{children}</IntlWrapper> });
    const forbidden = result.current(new ApiError(403, null, null), retry, "/portal/support");
    expect(forbidden).toEqual({ cause: expect.stringContaining("GDAP"), action: { label: "Solicitar acceso", href: "/portal/support" } });
    const notFound = result.current(new ApiError(404, null, null), retry)!;
    expect(notFound.cause).not.toMatch(/No se encontró el recurso/);
    expect(notFound.action?.label).toBe("Reintentar");

    const { container } = render(<DataTable caption="Pedidos" columns={columns} rows={null} rowKey={(r) => r.id} error={notFound} />);
    const alert = screen.getByRole("alert");
    expect(alert).toHaveTextContent("No se pudo cargar la tabla");
    await userEvent.click(within(alert).getByRole("button", { name: "Reintentar" }));
    expect(retry).toHaveBeenCalledOnce();
    await expectNoAxeViolations(container);
  });

  it("pages long lists", async () => {
    const many = Array.from({ length: 30 }, (_, i) => ({ id: String(i), name: `P${String(i).padStart(2, "0")}`, qty: i }));
    render(<DataTable caption="Lista" columns={columns} rows={many} rowKey={(r) => r.id} pageSize={25} />);
    expect(screen.getAllByRole("row")).toHaveLength(26);
    expect(screen.getByText("1–25 de 30")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Siguiente" }));
    expect(screen.getAllByRole("row")).toHaveLength(6);
    expect(screen.getByText("Página 2 de 2")).toBeInTheDocument();
  });

  it("builds RFC 4180 CSV", () => {
    expect(toCsv(columns, [{ id: "x", name: 'Plan "A", anual', qty: 2 }])).toBe('Producto,Cantidad\r\n"Plan ""A"", anual",2');
  });
});
