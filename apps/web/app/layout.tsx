import type { ReactNode } from "react";
import { Providers } from "../components/Providers";
import { readConfigFromEnv } from "../lib/config";
import "./globals.css";

// Read per request so container environment variables apply without rebuilding the image (Diagnóstico 4.1).
export const dynamic = "force-dynamic";

export function generateMetadata() {
  const { brand } = readConfigFromEnv(process.env);
  return { title: brand.name, description: "Portal de autoservicio CSP Direct Bill" };
}

export default function RootLayout({ children }: { children: ReactNode }) {
  const config = readConfigFromEnv(process.env);
  return (
    <html lang="es" style={{ ["--brand" as string]: config.brand.primaryColor }}>
      <body>
        <Providers config={config}>{children}</Providers>
      </body>
    </html>
  );
}
