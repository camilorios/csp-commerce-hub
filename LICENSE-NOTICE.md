This project is a new implementation inspired by Microsoft's Partner-Center-Storefront repository. No upstream source code has been imported. Before importing any source, review the upstream license and preserve required copyright notices and attribution.

## Third-party components bundled with the API

- **PDFsharp-MigraDoc 6.2.4** (MIT, empira Software GmbH): statement PDF rendering. Pinned: 6.5 and later are AGPL-3.0-only.
- **Anthropic 13.8.0** (MIT, Anthropic PBC): official Claude SDK used by the support assistant (SUPPORT-01).
- **Anthropic.Foundry 1.0.0** (MIT, Anthropic PBC): Microsoft Foundry client of that SDK; the assistant reaches Claude through it by default.
- **Liberation Sans 2.1.5** (SIL Open Font License 1.1; Red Hat, Inc. and Google Corporation): embedded in the statement PDF. License text in `apps/api/Billing/Fonts/OFL.txt`.
