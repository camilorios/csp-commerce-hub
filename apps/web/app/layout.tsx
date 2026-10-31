import { Inter } from "next/font/google";
import type { ReactNode } from "react";
import { Providers } from "../components/Providers";
import { readConfigFromEnv } from "../lib/config";
import "./styles/tokens.css";
import "./globals.css";

// Self-hosted variable font so the portal looks the same on Windows, macOS, Linux and Android (Diagnóstico 5.2).
const inter = Inter({ subsets: ["latin"], display: "swap", variable: "--font-inter" });

// Read per request so container environment variables apply without rebuilding the image (Diagnóstico 4.1).
export const dynamic = "force-dynamic";

export function generateMetadata() {
  const { brand } = readConfigFromEnv(process.env);
  return { title: brand.name, description: "Portal de autoservicio CSP Direct Bill" };
}

export default function RootLayout({ children }: { children: ReactNode }) {
  const config = readConfigFromEnv(process.env);
  const brand = { ["--brand" as string]: config.brand.primaryColor, ["--brand-contrast" as string]: config.brand.onPrimaryColor };
  return (
    <html lang={config.locale.split("-")[0]} className={inter.variable} style={brand}>
      <body>
        <Providers config={config}>{children}</Providers>
      </body>
    </html>
  );
}
