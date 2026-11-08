import type { Messages } from "./i18n/messages";

// Typed message keys (Diagnóstico UX-12): `tsc --noEmit` fails on a key that does not exist in messages/es.json.
declare module "next-intl" {
  interface AppConfig {
    Messages: Messages;
  }
}
