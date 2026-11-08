"use client";

import Link from "next/link";
import { useState } from "react";
import { CartSummary } from "../../../components/CartSummary";
import { ConfirmDialog } from "../../../components/ui/ConfirmDialog";
import { QuantityInput } from "../../../components/ui/QuantityInput";
import { formatUsd, lineKindLabel } from "../../../lib/format";
import { roleIn } from "../../../lib/permissions";
import { useSession } from "../../../lib/session";
import type { Order } from "../../../lib/types";
import { useCartCache, useDraft } from "../../../lib/queries";
import { errorMessage } from "../../../lib/useLoader";

export default function CartPage() {
  const { api, me, organizationId } = useSession();
  const draft = useDraft();
  const cart = useCartCache();
  // Local result of the last action, tagged with its organization so switching organization never shows it.
  const [updated, setUpdated] = useState<{ organizationId: string; order: Order } | null>(null);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const [busy, setBusy] = useState(false);
  const [confirmSubmit, setConfirmSubmit] = useState(false);

  if (!organizationId) return <p className="alert" role="alert">Selecciona una organización.</p>;

  const order = (updated?.organizationId === organizationId ? updated.order : null) ?? draft.data;
  const isAdmin = roleIn(me, organizationId) === "CustomerAdmin";

  async function run(fn: () => Promise<Order>, ok: string) {
    setBusy(true);
    setMessage(null);
    try {
      const result = await fn();
      setUpdated({ organizationId: result.organizationId, order: result });
      setMessage({ ok: true, text: ok });
      cart.set(result);
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
    }
  }

  const submitted = order && order.status !== "Draft";

  return (
    <>
      <h1>Carrito</h1>
      <ol className="flow" aria-label="Cómo se procesa una compra">
        <li className="done">Agregas productos o cambios</li>
        <li className={submitted ? "done" : "now"}>Envías el pedido</li>
        {!isAdmin && <li>Un administrador de tu empresa lo aprueba</li>}
        <li>Tu proveedor lo revisa</li>
        <li>Se aplica en Microsoft</li>
      </ol>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>

      {draft.loading && <p className="muted" role="status">Cargando…</p>}
      {draft.data === null && !draft.loading && !order && (
        <div className="empty card">
          <h2>Tu carrito está vacío</h2>
          <p className="muted">Explora el <Link href="/portal/catalog">marketplace</Link> o cambia licencias desde <Link href="/portal/subscriptions">Mis suscripciones</Link>.</p>
        </div>
      )}

      {order && order.status === "Draft" && (
        <div className="cart">
          <div className="card">
            {order.lines.length === 0 && <p className="muted">No hay productos en el carrito.</p>}
            {order.lines.map((l) => (
              <div key={l.id} className="cart-line">
                <div>
                  <strong>{l.itemName ?? "Producto"}</strong>
                  <div className="muted small">{lineKindLabel[l.kind]}{l.kind === "QuantityChange" && ` · de ${l.previousQuantity} a ${l.quantity} licencias`}{l.kind === "NewSubscription" && ` · ${l.quantity} licencias`}{l.kind === "Cancellation" && " · se cancela la suscripción"}</div>
                </div>
                <div className="cart-line-end">
                  {l.kind === "NewSubscription" && (
                    <LineQuantity quantity={l.quantity} disabled={busy}
                      onSave={(q) => run(() => api.updateLineQuantity(order, l.id, q), "Cantidad actualizada.")} />
                  )}
                  <strong>{formatUsd(l.lineTotalUsd)}</strong>
                  <button className="link" disabled={busy} onClick={() => run(() => api.removeLine(order, l.id), "Producto quitado.")}>Quitar</button>
                </div>
              </div>
            ))}
          </div>
          <aside className="card summary">
            <h2>Resumen</h2>
            <CartSummary order={order} />
            <p className="muted small">Los precios se confirman al enviar. Las reducciones y cancelaciones solo aplican dentro de la ventana de Microsoft (normalmente 7 días).</p>
            <button className="primary block" disabled={busy || order.lines.length === 0} onClick={() => setConfirmSubmit(true)}>
              Revisar y enviar
            </button>
            <p className="muted small">Pedido {order.number}</p>
          </aside>
        </div>
      )}

      {order && order.status === "Draft" && (
        <ConfirmDialog
          title="Revisa tu pedido"
          open={confirmSubmit}
          confirmLabel="Enviar pedido"
          acknowledge="Acepto los términos de Microsoft (NCE) y las condiciones de compra de mi proveedor"
          busy={busy}
          onClose={() => setConfirmSubmit(false)}
          onConfirm={() => { setConfirmSubmit(false); void run(() => api.submit(order), isAdmin ? "Pedido enviado a tu proveedor." : "Pedido enviado. Un administrador de tu empresa debe aprobarlo."); }}
        >
          <ul className="plain review-lines">
            {order.lines.map((l) => (
              <li key={l.id}><span>{l.itemName ?? "Producto"} · {lineKindLabel[l.kind]}{l.kind !== "Cancellation" ? ` · ${l.quantity}` : ""}</span><strong>{formatUsd(l.lineTotalUsd)}</strong></li>
            ))}
          </ul>
          <CartSummary order={order} />
          <p className="muted small">Las licencias anuales y trienales te comprometen por todo el plazo; solo puedes reducirlas durante 7 días después de comprarlas o renovarlas.</p>
        </ConfirmDialog>
      )}

      {submitted && (
        <div className="card">
          <h2>Pedido {order.number} enviado</h2>
          <p>Puedes seguir su estado en <Link href={`/portal/orders/${order.id}`}>Pedidos</Link>.</p>
        </div>
      )}
    </>
  );
}

/** Quantity of a cart line, saved when the user confirms a valid new value. */
function LineQuantity({ quantity, disabled, onSave }: { quantity: number; disabled: boolean; onSave: (quantity: number) => void }) {
  const [value, setValue] = useState<number | null>(quantity);
  return (
    <div className="line-quantity">
      <QuantityInput value={value ?? quantity} min={1} max={10_000} label="Cantidad" onChange={setValue} disabled={disabled} />
      {value !== null && value !== quantity && <button className="link" disabled={disabled} onClick={() => onSave(value)}>Guardar</button>}
    </div>
  );
}
