# Contributing

## Branches
| Branch | Purpose |
|---|---|
| `main` | Production. Only receives release PRs from `dev` (or `hotfix/*`). |
| `dev` | Integration branch and default branch. All work starts here. |
| `feature/<name>`, `fix/<name>`, `chore/<name>` | Short-lived, cut from `dev`, PR back into `dev`. |

Both `main` and `dev` are protected: PR required, the `CI gate` check must pass, no force pushes.

## Flow
1. Pick an issue (milestones M0-M3, epics link their child issues).
2. `git checkout dev && git pull && git checkout -b feature/<name>`.
3. Open a PR to `dev` with `Closes #<issue>`. CI runs automatically.
4. When `dev` is ready to ship, open a release PR `dev` -> `main` (label `release`).
5. Deploy by tagging the merge commit on `main`: `git tag v0.1.0 && git push origin v0.1.0`.

## Deployment
Azure hosts production only. Pushing a tag `vX.Y.Z` on a commit that is on `main` runs
`.github/workflows/deploy-production.yml`. Tags on any other commit are rejected.
See [docs/deployment.md](docs/deployment.md).
