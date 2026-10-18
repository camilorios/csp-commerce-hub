# Azure infrastructure — development

This Bicep template provisions an isolated Container Registry, Container Apps environment, Log Analytics workspace and Key Vault. It does **not** deploy an application, configure OIDC, provision PostgreSQL, or create a Partner Center integration.

## Prerequisites
- Azure CLI with Bicep
- Contributor permissions on the selected subscription for the initial resource group and resources
- A reviewed region and budget

## Deploy manually after review
```bash
az login
az account set --subscription "az-ccoetrans-jun01-2026-dev-1000USD-01-gt"
az group create --name rg-csp-commerce-hub-dev --location eastus2
az deployment group what-if --resource-group rg-csp-commerce-hub-dev --template-file infra/main.bicep --parameters environment=dev
az deployment group create --resource-group rg-csp-commerce-hub-dev --template-file infra/main.bicep --parameters environment=dev
```

The location `eastus2` above is an **example**, not an approved region. Confirm region availability, quotas, data residency, costs, and naming before running. ACR and Log Analytics can incur charges even before workloads are deployed.

## Next work
1. Add GitHub OIDC identity with minimal scopes and environment approval.
2. Add container app deployment and image scanning.
3. Add PostgreSQL with private connectivity and backup policies.
4. Add budget, alerts, network restrictions and security controls.
