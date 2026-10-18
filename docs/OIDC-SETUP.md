# GitHub OIDC and Azure deployment — dev

Confirmed subscription display name: `az-ccoetrans-jun01-2026-dev-1000USD-01-gt`; region `eastus2`; RG `rg-csp-commerce-hub-dev`.

## Prerequisites
Azure CLI authenticated with permission to create resource groups, managed identities, federated credentials and role assignments. The connected GitHub integration alone cannot run Azure CLI.

## Bootstrap
From the repository root:
```bash
bash scripts/bootstrap-azure.sh
```
The script performs an Azure what-if and asks for explicit confirmation before applying resources. It then creates a dev Container App with a temporary sample image, a managed identity for GitHub OIDC and scoped role assignments.

## GitHub environment
Create environment `dev` in Settings → Environments. Configure required reviewers and restrict deployment branches to `main`. Add the six **environment variables** printed by the script:
- AZURE_CLIENT_ID
- AZURE_TENANT_ID
- AZURE_SUBSCRIPTION_ID
- AZURE_RESOURCE_GROUP
- AZURE_ACR_NAME
- AZURE_CONTAINER_APP

No client secret is needed. Trigger `Deploy API to Azure (dev)` manually from GitHub Actions after the environment is configured.

## Validation
Inspect the GitHub Actions logs and Azure Container Apps revisions. The deployed API should answer `GET /health` with `status: healthy`. A sample catalog is exposed at `/api/v1/catalog`; it cannot place orders.

## Important controls
Do not connect production Partner Center credentials to this starter. The dev API is publicly reachable and unauthenticated; protect it or disable public ingress before using customer data. This workflow does not deploy the Next.js frontend. Add cost alerts, secure networking, least-privilege custom deployment roles, and approval gates before production.
