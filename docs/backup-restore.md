# Backup and restore runbook

Production database: Azure Database for PostgreSQL Flexible Server 16 (`psql-framily-<suffix>` in `rg-framily-prod`).

## What is backed up
| Data | Mechanism | Retention | Notes |
|---|---|---|---|
| PostgreSQL (all app data, accounts, audit log) | Automatic backups + write-ahead log, point-in-time restore (PITR) | 14 days (`backupRetentionDays`) | Encrypted at rest by Azure. Geo-redundant backup is **disabled** (same region only). |
| Media in Blob Storage | Blob soft delete (and container soft delete) | 14 days | No versioning and no second copy: a deleted blob can be undeleted for 14 days, nothing protects against a deleted storage account. |
| Secrets in Key Vault | Soft delete + purge protection | 30 days | |
| Infrastructure | `infra/main.bicep` in git | forever | Re-deploy by tagging `main`. |

## Restore test (issue #74)
Performed on 2026-11-30 against production with the steps below. Result: **successful**.

- Restore target time: 10 minutes before the test, restore took roughly 10 minutes until the new server was `Ready`.
- The restored copy contained the production schema (last EF migration `20261130141956_Memories`, 6 migrations) and the real data: 2 users, 2 spaces, 3 space members, 2 posts, 1 comment, 2 reactions, 1 event with 2 RSVPs, 3 registration invites, 37 audit entries, 22 module settings.
- The temporary server was deleted afterwards.

### Procedure (Azure Cloud Shell or any machine with `az`)
1. Find the source server: `SRC=$(az postgres flexible-server list -g rg-framily-prod --query "[0].name" -o tsv)`.
2. Check the window: `az postgres flexible-server show -g rg-framily-prod -n $SRC --query backup`. `earliestRestoreDate` is the oldest possible target.
3. Restore into a NEW server (the source is never overwritten):
   `az postgres flexible-server restore -g rg-framily-prod -n psql-framily-restoretest --source-server $SRC --restore-time <UTC ISO timestamp>`.
4. The restore keeps the source admin login and password, but **not the firewall rules**. Add a rule for your own IP:
   `az postgres flexible-server firewall-rule create -g rg-framily-prod --server-name psql-framily-restoretest --name me --start-ip-address <ip> --end-ip-address <ip>`.
   If you do not know the admin password (it only lives in the GitHub environment secret `POSTGRES_ADMIN_PASSWORD`), set a new throwaway one on the **restored** server only: `az postgres flexible-server update -g rg-framily-prod -n psql-framily-restoretest --admin-password <new>`.
5. Verify: connect with `psql "host=<fqdn> dbname=framily user=framilyadmin sslmode=require"` and compare, for example,
   `select max("MigrationId") from "__EFMigrationsHistory";` and row counts per table with
   `select table_name, (xpath('/row/c/text()', query_to_xml(format('select count(*) as c from %I.%I', table_schema, table_name), false, true, '')))[1]::text from information_schema.tables where table_schema='public' and table_type='BASE TABLE' order by 1;`
6. Delete the test server when done: `az postgres flexible-server delete -g rg-framily-prod -n psql-framily-restoretest --yes` (it costs money while it exists).

## Real disaster recovery (not a test)
1. Restore as above to a new server name, to a time just before the incident.
2. Point the app at it: update the Key Vault secret `db-connection` (host, same database `framily`) or redeploy `infra/main.bicep` with the new server, then restart the API container app revision so it picks up the secret. The web app needs no change.
3. Keep the new firewall rules as in the Bicep (`AllowAzureServices`) so the container apps can connect.
4. After verifying the app, retire the damaged server.

Expected recovery time is about 15 minutes of restore plus a few minutes to repoint. Recovery point: any second within the last 14 days (a few minutes of recent writes may be missing).

## Known gaps
- Backups stay in one region (geo-redundancy disabled); a regional outage is not covered.
- Media blobs have only soft delete. Consider blob versioning or a second storage account if photos become irreplaceable.
- The admin password is stored only as a GitHub secret; rotate it by updating the secret and redeploying.
- This test restored the database only, not the application end to end.
