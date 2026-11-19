import type { PortalConfig } from "../lib/config";

/**
 * The portal's brand: the Tigo Business logo shipped in `public/brand/` (BRAND-02) or the image PORTAL_BRAND_LOGO_PATH
 * points to; PORTAL_BRAND_LOGO_PATH=none shows a text wordmark with the brand name. The logo sits on a white plate so
 * its dark blue and grey keep their contrast on the blue header.
 */
export function Wordmark({ brand, size = "md" }: { brand: PortalConfig["brand"]; size?: "md" | "lg" }) {
  if (brand.logoPath) {
    // A plain <img>: the path is local (CSP img-src 'self') and the logo needs no Next image optimization.
    return (
      <span className={`brand-logo-plate ${size}`}>
        {/* eslint-disable-next-line @next/next/no-img-element */}
        <img className={`brand-logo ${size}`} src={brand.logoPath} alt={brand.name} />
      </span>
    );
  }
  return (
    <span className={`wordmark ${size}`}>
      <span className="wordmark-mark" aria-hidden="true" />
      <span className="wordmark-text">{brand.name}</span>
    </span>
  );
}
