# Monitoring, alerts and cost budget

Production runs in `rg-framily-prod`. Alerts are email notifications to the address in the GitHub variable `ALERT_EMAIL` (environment `production`).

## What is watched
| What | How | Alert when |
|---|---|---|
| Site and API up | GitHub Actions workflow `uptime.yml` every 15 min: `GET <web>/login` and `GET <api>/health/ready` (checks the database too) | Either answers anything but 200: opens (or updates) a GitHub issue "Production is down" with label `incident`, closes it when healthy again. GitHub emails you about new issues. Free. |
| API errors | Azure Monitor metric alert on the API container app (`Requests`, `statusCodeCategory = 5xx`) | more than 5 server errors in 15 minutes |
| API / web not running | metric alerts on `Replicas` | fewer than 1 replica for 5 minutes |
| API crash loop | metric alert on `RestartCount` | more than 3 restarts in 15 minutes |
| Database | metric alerts on the PostgreSQL server | CPU above 85 percent for 15 min, storage above 80 percent |
| Cost | Azure budget `budget-framily-monthly` on the resource group (monthly, variable `MONTHLY_BUDGET`, default 30 EUR) | 50, 80 and 100 percent of actual spend, and when the forecast exceeds 100 percent |

All Azure resources are defined in `infra/monitoring.bicep` and deployed by the release pipeline (tag on `main`) when `ALERT_EMAIL` is set.

## Settings
| GitHub setting | Where | Purpose |
|---|---|---|
| `ALERT_EMAIL` | environment variable `production` | recipient of Azure alerts and budget warnings (empty = no alert resources) |
| `MONTHLY_BUDGET` | environment variable `production` | budget amount in the subscription currency (EUR) |
| `PROD_WEB_URL`, `PROD_API_URL` | repository variables | what the uptime check probes |

Change a value with `gh variable set ... --env production`, then tag a release so the template is redeployed (the uptime URLs apply immediately).

## Where the logs are
The API writes structured JSON logs (with correlation ids) to the console. The container apps join the shared Container Apps environment `managedEnvironment-rgprintosprod-9928` in `rg-printos-prod`, so the logs are in **that environment's Log Analytics workspace**, table `ContainerAppConsoleLogs_CL`, not in `log-framily-*`. Useful queries there (filter `ContainerAppName_s == "ca-framily-api"`):

```kusto
ContainerAppConsoleLogs_CL
| where ContainerAppName_s == "ca-framily-api"
| where Log_s has '"LogLevel":"Error"' or Log_s has '"LogLevel":"Critical"'
| order by TimeGenerated desc
```

```kusto
ContainerAppConsoleLogs_CL
| where ContainerAppName_s == "ca-framily-api"
| where Log_s has "Sending account email failed" or Log_s has "SMTP"
| order by TimeGenerated desc
```

## Known gaps
- No application-level telemetry (traces, slow requests, exceptions with stack traces) beyond the console logs; consider Application Insights if you need it.
- There is no log-based alert because the logs live in another team's workspace (see above); the 5xx metric alert covers server errors.
- The uptime check runs from GitHub (every 15 minutes at best effort), so short outages can be missed.
- The monthly budget only warns, it never stops spending. Real fixed costs today are roughly the database, container registry and the always-on replicas (estimate 25 to 40 EUR per month; check Cost Management for the real number).
