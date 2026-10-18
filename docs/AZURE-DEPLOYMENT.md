# Azure deployment plan (not yet deployed)

1. Select subscription, region, naming conventions, and budget.
2. Provision resource group, ACR, Container Apps environment, Log Analytics, Key Vault and PostgreSQL.
3. Establish GitHub OIDC federation with narrowly scoped deploy identity; avoid client secrets.
4. Configure managed identity, private networking where appropriate, HTTPS, monitoring, and secret references.
5. Build and scan immutable container images; deploy first to nonproduction.
6. Add smoke tests, staged rollout, rollback, backup/restore drills, and alerts.
7. Only enable Partner Center writes after explicit production approval and audit.

The CI workflow does not deploy infrastructure or publish containers. Infrastructure-as-code and release workflows are future milestones.
