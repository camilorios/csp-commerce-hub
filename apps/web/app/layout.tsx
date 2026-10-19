import type { ReactNode } from "react";
import { Providers } from "../components/Providers";
import "./globals.css";

export const metadata = { title: "CSP Commerce Hub", description: "Portal de autoservicio CSP Direct Bill" };

export default function RootLayout({ children }: { children: ReactNode }) {
  return (
    <html lang="es">
      <body>
        <Providers>{children}</Providers>
      </body>
    </html>
  );
}
