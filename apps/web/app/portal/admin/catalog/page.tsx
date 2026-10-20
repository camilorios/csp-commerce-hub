"use client";

import { useState } from "react";
import { buildItemFromOffer, offerLabel, slugify, suggestSku, withPublication, type ItemDraft } from "../../../../lib/catalogAdmin";
import { formatUsd, termLabel } from "../../../../lib/format";
import { isPartnerManager } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import type { CatalogItemAdmin, PartnerCenterProduct, ProductOffer } from "../../../../lib/types";
import { errorMessage, useLoader } from "../../../../lib/useLoader";

type Message = { ok: boolean; text: string } | null;

export default function CatalogAdminPage() {
  const { api, me } = useSession();
  const manager = isPartnerManager(me);
  const categories = useLoader(manager ? () => api.categories() : null, [api]);
  const items = useLoader(manager ? () => api.adminItems() : null, [api]);
  const [message, setMessage] = useState<Message>(null);

  if (!manager) return <p className="alert" role="alert">Esta sección es solo para operadores del partner.</p>;

  async function togglePublish(item: CatalogItemAdmin) {
    setMessage(null);
    try {
      await api.updateItem(item.id, withPublication(item, !item.isPublished));
      items.reload();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    }
  }

  return (
    <>
      <h1>Catálogo (administración)</h1>
      <p className="muted">Ítems internos del marketplace mapeados a productos de Partner Center. Los clientes nunca ven el costo ni el margen.</p>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>

      <CategoryForm onCreated={categories.reload} />

      <h2>Ítems</h2>
      {items.error && <p className="alert" role="alert">{items.error}</p>}
      {items.data?.length === 0 && <p className="muted">Aún no hay ítems. Crea el primero abajo.</p>}
      {items.data && items.data.length > 0 && (
        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th scope="col">Ítem</th><th scope="col">Plazo</th><th scope="col" className="num">Costo</th>
                <th scope="col" className="num">Margen</th><th scope="col" className="num">Precio lista</th>
                <th scope="col">Estado</th><th scope="col"><span className="sr-only">Acción</span></th>
              </tr>
            </thead>
            <tbody>
              {items.data.map((i) => (
                <tr key={i.id}>
                  <td><strong>{i.name}</strong><div className="muted"><code>{i.sku}</code></div></td>
                  <td>{termLabel(i.termDuration, i.billingCycle)}</td>
                  <td className="num">{formatUsd(i.costUsd)}</td>
                  <td className="num">{i.defaultMarginPercent} %</td>
                  <td className="num">{formatUsd(i.listPrice.unitPriceUsd)}</td>
                  <td><span className={`badge ${i.isPublished ? "ok" : ""}`}>{i.isPublished ? "Publicado" : "Borrador"}</span></td>
                  <td><button onClick={() => togglePublish(i)}>{i.isPublished ? "Despublicar" : "Publicar"}</button></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      <NewItemWizard
        categories={categories.data ?? []}
        onCreated={(name) => { setMessage({ ok: true, text: `Ítem "${name}" creado.` }); items.reload(); }}
      />
    </>
  );
}

function CategoryForm({ onCreated }: { onCreated: () => void }) {
  const { api } = useSession();
  const [name, setName] = useState("");
  const [message, setMessage] = useState<Message>(null);

  async function create() {
    setMessage(null);
    try {
      await api.createCategory(name.trim(), slugify(name));
      setMessage({ ok: true, text: "Categoría creada." });
      setName("");
      onCreated();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    }
  }

  return (
    <section aria-labelledby="cat-title">
      <h2 id="cat-title">Nueva categoría</h2>
      <form className="actions" onSubmit={(e) => { e.preventDefault(); void create(); }}>
        <label>
          Nombre
          <input value={name} onChange={(e) => setName(e.target.value)} placeholder="Microsoft 365" />
        </label>
        <span className="muted">Slug: <code>{slugify(name) || "—"}</code></span>
        <button type="submit" disabled={name.trim().length < 2}>Crear categoría</button>
      </form>
      {message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}
    </section>
  );
}

function NewItemWizard({ categories, onCreated }: { categories: { id: string; name: string }[]; onCreated: (name: string) => void }) {
  const { api } = useSession();
  const [search, setSearch] = useState("");
  const [products, setProducts] = useState<PartnerCenterProduct[] | null>(null);
  const [product, setProduct] = useState<PartnerCenterProduct | null>(null);
  const [offers, setOffers] = useState<ProductOffer[] | null>(null);
  const [offer, setOffer] = useState<ProductOffer | null>(null);
  const [draft, setDraft] = useState<ItemDraft>({ categoryId: "", name: "", sku: "", costUsd: "", marginPercent: "15", publish: true });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function run<T>(fn: () => Promise<T>): Promise<T | undefined> {
    setBusy(true);
    setError(null);
    try {
      return await fn();
    } catch (e) {
      setError(errorMessage(e));
      return undefined;
    } finally {
      setBusy(false);
    }
  }

  async function findProducts() {
    setProduct(null); setOffers(null); setOffer(null);
    const page = await run(() => api.partnerCenterProducts(search.trim()));
    if (page) setProducts(page.items);
  }

  async function chooseProduct(p: PartnerCenterProduct) {
    setProduct(p); setOffer(null);
    const list = await run(() => api.productOffers(p.productId));
    if (list) setOffers(list);
  }

  function chooseOffer(o: ProductOffer) {
    setOffer(o);
    setDraft((d) => ({ ...d, name: `${o.skuTitle ?? product?.title ?? ""} (${offerLabel(o).split(" · ").slice(1).join(", ")})`, sku: suggestSku(product!.productId, o) }));
  }

  async function create() {
    if (!product || !offer) return;
    const created = await run(() => api.createItem(buildItemFromOffer(product.productId, product.productType, offer, draft)));
    if (created) {
      onCreated(created.name);
      setOffer(null); setOffers(null); setProduct(null); setProducts(null); setSearch("");
      setDraft((d) => ({ ...d, name: "", sku: "", costUsd: "" }));
    }
  }

  const canCreate = offer && draft.categoryId && draft.name.trim().length >= 2 && draft.sku.trim().length >= 2 && Number(draft.costUsd) >= 0 && draft.costUsd !== "";

  return (
    <section aria-labelledby="new-item-title" className="card" style={{ marginTop: "1.5rem" }}>
      <h2 id="new-item-title" style={{ marginTop: 0 }}>Nuevo ítem desde Partner Center</h2>
      <ol>
        <li>
          <form className="actions" role="search" onSubmit={(e) => { e.preventDefault(); void findProducts(); }}>
            <label>
              Buscar producto sincronizado
              <input type="search" value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Business Basic" />
            </label>
            <button type="submit" disabled={busy || search.trim().length < 2}>Buscar</button>
          </form>
          {products?.length === 0 && <p className="muted">Sin resultados. ¿Sincronizaste el catálogo?</p>}
          {products && products.length > 0 && !product && (
            <ul>
              {products.map((p) => (
                <li key={`${p.productId}-${p.targetView}`}>
                  <button onClick={() => chooseProduct(p)} disabled={busy}>{p.title}</button> <code>{p.productId}</code> <span className="muted">{p.targetView}</span>
                </li>
              ))}
            </ul>
          )}
          {product && <p>Producto: <strong>{product.title}</strong> <code>{product.productId}</code> <button onClick={() => { setProduct(null); setOffers(null); setOffer(null); }}>Cambiar</button></p>}
        </li>
        {product && (
          <li>
            {busy && !offers && <p className="muted" role="status">Consultando SKUs y disponibilidades en Partner Center…</p>}
            {offers?.length === 0 && <p className="muted">No hay ofertas comprables para este producto en el mercado configurado.</p>}
            {offers && offers.length > 0 && (
              <label>
                Oferta (SKU, término y facturación)
                <select value={offer ? `${offer.availabilityId}|${offer.termDuration}|${offer.billingCycle}` : ""}
                  onChange={(e) => {
                    const o = offers.find((x) => `${x.availabilityId}|${x.termDuration}|${x.billingCycle}` === e.target.value);
                    if (o) chooseOffer(o);
                  }}>
                  <option value="">Selecciona…</option>
                  {offers.map((o) => (
                    <option key={`${o.availabilityId}|${o.termDuration}|${o.billingCycle}`} value={`${o.availabilityId}|${o.termDuration}|${o.billingCycle}`}>{offerLabel(o)}</option>
                  ))}
                </select>
              </label>
            )}
          </li>
        )}
        {offer && (
          <li>
            <form className="grid" onSubmit={(e) => { e.preventDefault(); void create(); }}>
              <label>Nombre visible<input value={draft.name} onChange={(e) => setDraft({ ...draft, name: e.target.value })} /></label>
              <label>SKU interno<input value={draft.sku} onChange={(e) => setDraft({ ...draft, sku: e.target.value })} /></label>
              <label>
                Categoría
                <select value={draft.categoryId} onChange={(e) => setDraft({ ...draft, categoryId: e.target.value })}>
                  <option value="">Selecciona…</option>
                  {categories.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
                </select>
              </label>
              <label>Costo partner (USD por unidad)<input type="number" min="0" step="0.01" value={draft.costUsd} onChange={(e) => setDraft({ ...draft, costUsd: e.target.value })} /></label>
              <label>Margen por defecto (%)<input type="number" min="0" max="300" step="0.5" value={draft.marginPercent} onChange={(e) => setDraft({ ...draft, marginPercent: e.target.value })} /></label>
              <label style={{ flexDirection: "row", alignItems: "center", gap: "0.5rem" }}>
                <input type="checkbox" checked={draft.publish} onChange={(e) => setDraft({ ...draft, publish: e.target.checked })} /> Publicar
              </label>
              <p className="muted">
                Mapeo: <code>{product!.productId}:{offer.skuId}:{offer.availabilityId}</code> · {offer.termDuration} · {offer.billingCycle} · cantidad {offer.minimumQuantity}–{offer.maximumQuantity}
              </p>
              <div><button type="submit" className="primary" disabled={busy || !canCreate}>Crear ítem</button></div>
            </form>
          </li>
        )}
      </ol>
      {error && <p className="alert" role="alert">{error}</p>}
    </section>
  );
}
