"use client";

import { BadgeCheck, Layers, Receipt, ShieldCheck, ShoppingCart, Sparkles } from "lucide-react";
import Link from "next/link";
import { DevSignIn } from "../components/DevSignIn";
import { usePortalConfig } from "../components/Providers";
import { usePortalAuth } from "../lib/auth";

const benefits = [
  { icon: ShoppingCart, title: "Compra en minutos", text: "Microsoft 365, Azure y complementos con precios en USD para tu empresa." },
  { icon: Layers, title: "Ajusta tus licencias", text: "Sube, baja o cancela respetando las reglas de Microsoft, sin tickets." },
  { icon: Receipt, title: "Factura clara", text: "Tu cargo mensual de licencias y consumo de Azure, mes a mes." },
  { icon: Sparkles, title: "Te recomendamos qué comprar", text: "Elige tu caso de uso y te sugerimos las licencias y el servicio de implementación." },
];

/** Landing page: the customer's first impression (Diagnóstico 5.1-7). */
export default function Home() {
  const config = usePortalConfig();
  const auth = usePortalAuth();
  const signedIn = auth.signedIn;

  return (
    <main className="landing">
      <section className="hero">
        <span className="brand big"><span className="brand-mark" aria-hidden="true" />{config.brand.name}</span>
        <h1>Tus licencias Microsoft, en autoservicio</h1>
        <p className="lead">Compra, ajusta y controla Microsoft 365 y Azure de tu empresa desde un solo lugar, con el respaldo de tu proveedor.</p>
        <div className="actions">
          {signedIn ? (
            <Link className="button primary" href="/portal">Ir al portal</Link>
          ) : auth.simulated ? (
            <DevSignIn />
          ) : (
            <button className="primary" onClick={auth.signIn}>
              Iniciar sesión con Microsoft
            </button>
          )}
        </div>
        <ul className="trust">
          <li><BadgeCheck size={18} aria-hidden="true" /> Proveedor de soluciones en la nube (CSP) de Microsoft</li>
          <li><ShieldCheck size={18} aria-hidden="true" /> Inicio de sesión con tu cuenta de Microsoft Entra ID</li>
        </ul>
      </section>
      <section className="benefits" aria-label="Qué puedes hacer">
        {benefits.map(({ icon: Icon, title, text }) => (
          <article key={title} className="benefit">
            <span className="usecase-icon" aria-hidden="true"><Icon size={22} /></span>
            <h2>{title}</h2>
            <p className="muted">{text}</p>
          </article>
        ))}
      </section>
      {config.brand.supportEmail && (
        <p className="muted center-text">¿Necesitas ayuda? <a href={`mailto:${config.brand.supportEmail}`}>{config.brand.supportEmail}</a></p>
      )}
    </main>
  );
}
