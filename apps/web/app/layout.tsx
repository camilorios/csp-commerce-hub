import type { ReactNode } from "react";
export const metadata = { title: "CSP Commerce Hub", description: "CSP Direct Bill commerce portal" };
export default function RootLayout({ children }: { children: ReactNode }) {
  return <html lang="es"><body style={{fontFamily:"Arial,sans-serif",margin:"2rem"}}>{children}</body></html>;
}
