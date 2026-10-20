"use client";

import { useState } from "react";
import { ensureDraft } from "../../../lib/api";
import { formatLocal, formatUsd, termLabel } from "../../../lib/format";
import { useSession } from "../../../lib/session";
import type { CatalogItem } from "../../../lib/types";
import { errorMessage, useLoader } from "../../../lib/useLoader";

export default function CatalogPage() {
  const { api, organizationId } = useSession();
  const [search, setSearch] = useState("");
  const [query, setQuery] = useState("");
  const [categoryId, setCategoryId] = useState("");
  const [quantities, setQuantities] = useState<Record<string, number>>({});
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const [busy, setBusy] = useState<string | null>(null);

  const categories = useLoader(() => api.categories(), [api]);
  const items = useLoader(
    organizationId ? () => api.catalog(organizationId, { search: query, categoryId: categoryId || undefined }) : null,
    [api, organizationId, query, categoryId],
  );

  if (!organizationId) return <p className="alert" role="alert">Selecciona una organización para ver el catálogo.</p>;
  // A local-currency column only appears when the platform is configured with one; Guatemala is USD only.
  const localCurrency = items.data?.items.find((i) => i.price?.localCurrency)?.price?.localCurrency ?? null;

  async function add(item: CatalogItem) {
    const quantity = quantities[item.id] ?? item.minQuantity;
    setBusy(item.id);
    setMessage(null);
    try {
      const draft = await ensureDraft(api, organizationId!);
      await api.addItem(draft, item.id, quantity);
      setMessage({ ok: true, text: `${quantity} × ${item.name} añadido al pedido ${draft.number}.` });
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(null);
    }
  }

  return (
    <>
      <h1>Catálogo</h1>
      <form className="toolbar" role="search" onSubmit={(e) => { e.preventDefault(); setQuery(search.trim()); }}>
        <label>
          Buscar
          <input type="search" value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Nombre o SKU" />
        </label>
        <label>
          Categoría
          <select value={categoryId} onChange={(e) => setCategoryId(e.target.value)}>
            <option value="">Todas</option>
            {categories.data?.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
          </select>
        </label>
        <button type="submit">Buscar</button>
      </form>

      <div aria-live="polite">
        {message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}
        {items.error && <p className="alert">{items.error}</p>}
      </div>

      {items.loading && <p className="muted" role="status">Cargando productos…</p>}
      {items.data && items.data.items.length === 0 && <p className="muted">No hay productos que coincidan.</p>}
      {items.data && items.data.items.length > 0 && (
        <div className="table-wrap">
          <table>
            <caption className="muted" style={{ textAlign: "left", padding: "0.5rem 0.75rem" }}>
              {items.data.totalCount} productos · Precios por unidad y periodo de facturación
              {localCurrency && items.data.items[0]?.price?.exchangeRateDate && ` · Tipo de cambio ${items.data.items[0].price.exchangeRate} (${items.data.items[0].price.exchangeRateDate})`}
            </caption>
            <thead>
              <tr>
                <th scope="col">Producto</th>
                <th scope="col">Plazo</th>
                <th scope="col" className="num">Precio USD</th>
                {localCurrency && <th scope="col" className="num">Precio {localCurrency}</th>}
                <th scope="col">Cantidad</th>
                <th scope="col"><span className="sr-only">Acción</span></th>
              </tr>
            </thead>
            <tbody>
              {items.data.items.map((item) => (
                <tr key={item.id}>
                  <td><strong>{item.name}</strong><div className="muted">{item.sku}</div></td>
                  <td>{termLabel(item.termDuration, item.billingCycle)}</td>
                  <td className="num">{item.price ? formatUsd(item.price.unitPriceUsd) : "—"}</td>
                  {localCurrency && <td className="num">{formatLocal(item.price?.unitPriceLocal, localCurrency)}</td>}
                  <td>
                    <input
                      type="number" aria-label={`Cantidad de ${item.name}`} style={{ width: "6rem" }}
                      min={item.minQuantity} max={item.maxQuantity}
                      value={quantities[item.id] ?? item.minQuantity}
                      onChange={(e) => setQuantities({ ...quantities, [item.id]: Number(e.target.value) })}
                    />
                  </td>
                  <td><button className="primary" disabled={busy !== null} onClick={() => add(item)}>Añadir al pedido</button></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </>
  );
}
