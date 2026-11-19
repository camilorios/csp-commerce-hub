This project is a new implementation inspired by Microsoft's Partner-Center-Storefront repository. No upstream source code has been imported. Before importing any source, review the upstream license and preserve required copyright notices and attribution.

## Third-party components bundled with the API

- **PDFsharp-MigraDoc 6.2.4** (MIT, empira Software GmbH): statement PDF rendering. Pinned: 6.5 and later are AGPL-3.0-only.
- **Anthropic 13.8.0** (MIT, Anthropic PBC): official Claude SDK used by the support assistant (SUPPORT-01).
- **Anthropic.Foundry 1.0.0** (MIT, Anthropic PBC): Microsoft Foundry client of that SDK; the assistant reaches Claude through it by default.
- **Liberation Sans 2.1.5** (SIL Open Font License 1.1; Red Hat, Inc. and Google Corporation): embedded in the statement PDF. License text in `apps/api/Billing/Fonts/OFL.txt`.

## Third-party components used only by the tests

- **FsCheck 3.6.0** and **FsCheck.Xunit 3.6.0** (BSD-3-Clause, Kurt Schelfthout and contributors): property-based tests of the managed-services billing invariants (MANAGED-02).
- **Microsoft.Extensions.TimeProvider.Testing 10.11.0** (MIT, Microsoft): `FakeTimeProvider` for the time-edge tests.
- **fast-check 4.10.2** (MIT, Nicolas Dubien): property-based tests of the portal (`apps/web`, devDependency).
- **Stryker.NET 5.1.0** (`dotnet-stryker`, Apache-2.0, Stryker Mutator): local dotnet tool (`.config/dotnet-tools.json`) for the mutation tests; not shipped.

