# Framily

Your private space for friends, relationships and groups. Invite-only, no public discovery, no dating.

- Stack: Nuxt 4 / Vue 3 / TypeScript PWA (`web/`), ASP.NET Core .NET 10 modular monolith (`api/`), EF Core + PostgreSQL, Docker, GitHub Actions
- Hosting: Azure (production only), deployed by version tags on `main` ([docs/deployment.md](docs/deployment.md))
- Roadmap: GitHub milestones M0 Foundation, M1 MVP, M2 V2, M3 V3
- Contributing and branching: [CONTRIBUTING.md](CONTRIBUTING.md)
- Architecture decisions: [docs/adr-0001-modular-monolith-and-storage.md](docs/adr-0001-modular-monolith-and-storage.md)

## Repository layout
| Path | Contents |
|---|---|
| `api/` | .NET solution (`src/Framily.Api`, `tests/Framily.Api.Tests`) |
| `web/` | Nuxt app, unit tests (`tests/unit`), Playwright smoke tests (`tests/e2e`) |
| `infra/` | Bicep for the Azure production environment, bootstrap script |
| `docs/` | Deployment guide and ADRs |

## Run locally
No database container is started. Use an existing PostgreSQL server.

```powershell
Copy-Item .env.example .env   # fill in DATABASE_CONNECTION_STRING
docker compose up --build
```

Web: http://localhost:3000, API: http://localhost:8080 (`/health`, `/health/ready`, `/api/modules`).

Without Docker:
```powershell
cd api; dotnet run --project src/Framily.Api    # needs ConnectionStrings__Default
cd web; npm install; npm run dev
```

## Tests
```powershell
cd api; dotnet test      # integration tests start a throwaway PostgreSQL via Testcontainers (needs Docker)
cd web; npm test         # unit
cd web; npm run test:e2e # Playwright UI tests with mocked API (desktop + mobile viewports)
docker compose -f docker-compose.ci.yml up --build --wait   # throwaway PostgreSQL + S3Mock + api + web, no volumes
cd web; npm run test:smoke # real-stack smoke tests, see docs/smoke-tests.md
```
