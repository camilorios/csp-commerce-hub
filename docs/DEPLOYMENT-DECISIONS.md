# Deployment decisions

Confirmed by project owner:
- Subscription display name: `az-ccoetrans-jun01-2026-dev-1000USD-01-gt`
- Isolated development resource group: `rg-csp-commerce-hub-dev`
- Repository: `personal-org-all/csp-commerce-hub`, private
- Deployment technology: Azure Container Apps with GitHub Actions OIDC

Not yet confirmed:
- Subscription ID (GUID), Azure tenant ID, region, quota, budget, network requirements
- GitHub federated credential and deploy identity
- Production resource names, backup/RTO/RPO and cost guardrails

No Azure resources have been created by this repository initialization.
