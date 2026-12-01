# Real-stack smoke tests

Playwright tests that drive the real system: browser, Nuxt server proxy, ASP.NET API, PostgreSQL and S3-compatible
storage. Nothing is mocked (the mocked UI specs live in `web/tests/e2e` and stay separate). They run on a desktop
and a mobile (Pixel 7) viewport and are the automated check behind the MVP release gate "core mobile and desktop
flows pass automated smoke tests".

## Covered flows
| Spec (`web/tests/smoke`) | Flow |
|---|---|
| `auth.spec.ts` | register with the bootstrap invite, sign out, protected page redirects, wrong password, sign in, create a space; registration refused with an invalid code |
| `spaces.spec.ts` | owner creates an invite link in settings, a second browser context registers through it and joins; a plain member only gets read-only settings |
| `feed.spec.ts` | post text plus an image (direct upload to storage), second account sees the image, reacts and comments, the owner's bell shows the notification |
| `events.spec.ts` | create an event, second account RSVPs, counts and attendee list update, the member gets the notification |
| `memories.spec.ts` | create an album, upload a photo into it, open it in the viewer, second account sees it |

Every test creates its own accounts with unique emails (`<name>-<random>@smoke.test`), so tests are independent and
can run in parallel against the same stack. Setup that is not the point of a test (registering the account, creating a
space, joining) goes through the API; the behaviour under test is always driven through the UI.

## Run locally
No persistent database is needed. `docker-compose.ci.yml` starts throwaway containers without volumes
(PostgreSQL, S3Mock, api, web). The normal dev stack (`docker-compose.yml`) never starts a database; the CI compose
file exists only for ephemeral test runs.

```powershell
docker compose -f docker-compose.ci.yml up --build --wait
cd web
npm ci
npx playwright install chromium
npm run test:smoke
docker compose -f docker-compose.ci.yml down -v
```

Environment knobs: `SMOKE_BASE_URL` (default `http://localhost:3000`), `SMOKE_BOOTSTRAP_CODE`
(default `smoke-bootstrap-code`, matches the compose file), `SMOKE_STORAGE_HOST` (default `s3mock`).

## How the stack is wired
- The api runs with `Accounts__BootstrapInviteCode`, no SMTP (no email confirmation), `Accounts__AuthRequestsPerMinute=10000`,
  `Events__RemindersEnabled=false` and `Database__MigrateOnStartup=true`.
- Storage: the api signs presigned URLs for host `s3mock`, and the browser PUTs/GETs straight to that host. Inside the
  compose network `s3mock` resolves by service name; the smoke config makes Chromium map `s3mock` to `127.0.0.1`
  (`--host-resolver-rules`), where the container publishes port 9090, so no `/etc/hosts` edit is needed.
- CORS: S3Mock answers preflight and cross-origin requests for any origin by default, so no extra CORS setup is required.
- TLS: presigned URLs follow the scheme of `Storage:ServiceUrl`, so with `http://s3mock:9090` the browser uses the plain
  http port of S3Mock (host 9090 -> container 9090); no certificate handling is needed (the `ignoreHTTPSErrors` setting is now harmless).
  The api itself talks plain http to `s3mock:9090` inside the network.
- Image: `quay.io/minio/minio` can no longer be pulled anonymously, so the stack uses `adobe/s3mock` pinned by digest.
- The 60 s notification poll is never waited for: tests reload the page, which fetches the unread count immediately.
- Pages are server-rendered, and typing before hydration is lost; `go(page, path)` in `support.ts` waits for Nuxt to hydrate.

## CI
The `smoke` job in `.github/workflows/ci.yml` builds and starts `docker-compose.ci.yml`, waits for the containers to be
healthy (`/health/ready`), installs Chromium, runs `npm run test:smoke` (2 workers, 1 retry, trace on first retry),
prints the container logs on failure and uploads `web/test-results/smoke` as the `smoke-traces` artifact. It is part of
the `CI gate` and only runs when both `api` and `web` exist.

## Debug a failure
1. Download the `smoke-traces` artifact from the run.
2. `npx playwright show-trace <folder>/trace.zip` (or drag the zip into https://trace.playwright.dev). Screenshots are in the same folders.
3. Reproduce locally with the stack up: `npm run test:smoke -- -g "feed" --project=desktop --headed --trace on`.
4. API side: `docker compose -f docker-compose.ci.yml logs api`.

## Add a flow
1. Create `web/tests/smoke/<flow>.spec.ts` and import `test`, `expect`, `go` from `./support`.
2. Use the `newActor('Name')` fixture for each account (own browser context, already signed in), `createSpaceAs` and
   `joinSpaceAs` for setup. Use `unique('...')` for names you assert on.
3. Navigate with `go(page, path)`, assert with web-first assertions, never fixed sleeps. For notification badges use
   `reloadUntilUnread(page)`.
4. Run it on both projects; keep the whole suite well under 5 minutes.

## Known issues found by the real stack (not fixed here)
- API: presigned URLs are always `https://`, even when `Storage:ServiceUrl` is `http://` (the SDK's presign `Protocol` defaults to HTTPS).
  Production (real S3 / Azure) is unaffected; plain-http S3 emulators need a TLS port.
- API: registering with a space invite consumes a use, after which `GET /api/spaces/invites/{code}` returns 404 for a single-use code
  although `POST .../join` still accepts it, so the join page tells a new user the link is invalid. The test uses a multi-use invite.
- Web: the event form keeps the default end time (today) when the start is moved to a later date, so saving fails with "The end must be after the start"
  until the end is cleared or changed.
