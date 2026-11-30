# Deployment

Production only. There is no dev or staging environment in Azure; `dev` is validated by CI.

## Flow
1. Feature PRs merge into `dev` (CI gate required).
2. Release PR `dev` -> `main`.
3. Tag the commit on `main`: `git tag v0.1.0 && git push origin v0.1.0`.
4. `deploy-production.yml` verifies the tag is on `main`, deploys `infra/main.bicep`, builds and pushes
   `framily-api` / `framily-web` to ACR, updates the Container Apps, smoke-tests `/health` and creates a GitHub Release.

Rollback: push a new tag from the previous good commit on `main` (or revert on `main` and tag).

## Azure resources (resource group `rg-framily-prod`)
Log Analytics, Container Registry, Container Apps (api, web), PostgreSQL Flexible Server 16 (14-day backups),
Storage account (private `media` container, soft delete), Key Vault (DB connection secret), user-assigned managed identity.

Note: Azure Blob is not S3-compatible. The storage abstraction (see issue "S3-compatible media storage abstraction")
must decide between a Blob adapter and an S3-compatible service.

## One-time bootstrap
Requires Azure CLI (`az login`) and GitHub CLI (`gh auth login`):

```powershell
./infra/bootstrap.ps1
```

It registers resource providers, creates the resource group, an Entra app with a GitHub OIDC federated credential
for the `production` environment (no stored Azure secret), grants Contributor + User Access Administrator on the
resource group only, and sets the environment secrets `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`,
`AZURE_SUBSCRIPTION_ID`, `POSTGRES_ADMIN_PASSWORD` and variable `AZURE_RESOURCE_GROUP`.

## Known follow-ups
- PostgreSQL uses the "Allow Azure services" firewall rule; move to private networking when hardening.
- Alerts, budget and restore rehearsal are tracked in the M0 issues.

## Shared Container Apps environment
The subscription allows one Container Apps environment, so the api and web apps join the existing `managedEnvironment-rgprintosprod-9928` (rg-printos-prod, northeurope). The deploy app has Contributor on that environment resource only. Parameters: `existingEnvName`, `existingEnvResourceGroup`. Variable `AZURE_LOCATION` must match the environment region (northeurope).
