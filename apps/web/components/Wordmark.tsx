import type { PortalConfig } from "../lib/config";

/**
 * The portal's brand: the partner's logo when PORTAL_BRAND_LOGO_PATH points to a local image, otherwise a text
 * wordmark with the brand name. No logo file ships with the portal (Tigo Business brand refresh): partners mount
 * their own licensed asset.
 */
export function Wordmark({ brand, size = "md" }: { brand: PortalConfig["brand"]; size?: "md" | "lg" }) {
  if (brand.logoPath) {
    // A plain <img>: the path is local (CSP img-src 'self') and the logo needs no Next image optimization.
    // eslint-disable-next-line @next/next/no-img-element
    return <img className={`brand-logo ${size}`} src={brand.logoPath} alt={brand.name} />;
  }
  return (
    <span className={`wordmark ${size}`}>
      <span className="wordmark-mark" aria-hidden="true" />
      <span className="wordmark-text">{brand.name}</span>
    </span>
  );
}
