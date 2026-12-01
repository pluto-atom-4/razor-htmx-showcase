# razor-htmx-showcase

Manufacturing workflow showcase for builds, their parts and test runs: ASP.NET Core Razor Pages and htmx, live updates over Server-Sent Events, phase analytics, SQL Server through EF Core. No GraphQL.

Plan: [discussion 1](https://github.com/pluto-atom-4/razor-htmx-showcase/discussions/1) (blueprint), [discussion 2](https://github.com/pluto-atom-4/razor-htmx-showcase/discussions/2) (strategy, roadmap, budget and gates).

![Board with phase cards, failure Pareto and four status columns](docs/images/board.png)

## What it does

**Sign-in**

- Cookie sign-in (`factory.auth`, HttpOnly, SameSite=Lax; a session cookie whose ticket lasts 8 hours, sliding; Secure outside Development). Every page and `/events` need a signed-in user; the sign-in page, `/health` and static files do not.
- After sign-in, `/` lists the 100 newest builds by name and status. The header links to the board.

**Board (`/Board`)**

- Four columns: Pending, Running, Complete, Failed. Each shows up to 200 builds, most recently updated first.
- Moves: Pending to Running; Running to Complete or Failed; Failed to Pending (retry). Complete is final. The server enforces the table (`FactoryApp.Domain/Transitions.cs`).
- A card with a possible move has a station dropdown (ASSEMBLY-1, TEST-BAY-1, TEST-BAY-2) and one button per move.
- A Running card also records a finished test run: station, optional failure code, Passed or Failed. A failed run needs one of LEAK, OVERPRESSURE, SENSOR_FAULT, TIMEOUT, OTHER; a passed run takes none. The card shows the latest test result.
- A rejected move or test run returns 422 and the message appears on the card. This includes a build that changed since it was read.
- Each accepted build move writes one `WorkflowHistory` row with station and operator email. A submitted test run writes two rows (started, then passed or failed). A rejected request writes nothing.
- Antiforgery is checked on every POST, including htmx requests (`app.js` sends the `RequestVerificationToken` header).

![A rejected test run: the card shows the message](docs/images/board-rejected-move.png)

**Build detail (`/Builds/{id}`, linked from the card title)**

- Status and dates, description, parts (name, SKU, quantity), test runs (newest first), each up to 200.
- Timeline: the latest 200 history rows, oldest first: time, activity, event, change, station, operator, failure code, error, elapsed.

![Build detail page with parts, test runs and timeline](docs/images/build-detail.png)

**Analytics (on the board)**

- Pending card: work in progress and oldest age. Running card: the same plus median, p90, sample count and untimed count of Running durations.
- Test run card: first-pass yield (share of tested builds whose first finished run passed), builds tested, median, p90, sample count, untimed count.
- Percentiles use linear interpolation over up to 5000 samples per phase, taken from the newest rows; test-run samples are paired from the newest 10,000 history rows, so a pair whose start row lies outside that window is dropped. There is no time window.
- Failure Pareto: all failed test runs by failure code with count, share and cumulative share; runs without a code count as UNKNOWN.

**Live updates**

- `/events` is an authenticated SSE stream. Events: `column-Pending`, `column-Running`, `column-Complete`, `column-Failed`, `analytics-changed`, `resync`, `ping` (on connect and after 15 seconds without another event).
- Events are signals; the page refetches the HTML fragment. Board columns, phase cards and Pareto refetch themselves; an open detail page refetches when its own build changes.
- Each connection buffers 32 events; if some are dropped the server sends `resync`.
- The page refetches after the stream reopens and after a tab was hidden for 30 seconds or more. If the stream closes for good, the page reloads once, only if it can still be fetched.

## MES coverage

A manufacturing execution slice, not a full MES. Functions follow MESA-11.

| MESA-11 function | What the app does | Not covered | Evidence |
|---|---|---|---|
| Process management | Build moves enforced on the server, with a retry path | Test results do not gate build moves; no routings | [`Transitions.cs`](FactoryApp.Domain/Transitions.cs), [`BuildService.cs`](FactoryApp.Domain/BuildService.cs) |
| Product tracking and genealogy | Parts and test runs per build; build history timeline | Lot or serial genealogy; part history | [`Detail.cshtml.cs`](FactoryApp.Web/Pages/Detail.cshtml.cs), [`TimelineService.cs`](FactoryApp.Web/Services/TimelineService.cs) |
| Data collection and acquisition | Operator enters moves, station, test result and failure code | Machine or sensor input | [`_StatusForm.cshtml`](FactoryApp.Web/Pages/Shared/_StatusForm.cshtml), [`_TestRunForm.cshtml`](FactoryApp.Web/Pages/Shared/_TestRunForm.cshtml) |
| Quality management | Pass or fail with fixed failure codes; first-pass yield; failure Pareto | Inspection plans, nonconformance handling, date ranges | [`FailureCodes.cs`](FactoryApp.Domain/FailureCodes.cs), [`ParetoService.cs`](FactoryApp.Web/Services/ParetoService.cs) |
| Performance analysis | Work in progress, age, median and p90 durations, first-pass yield | Per-station metrics, trends | [`AnalyticsService.cs`](FactoryApp.Web/Services/AnalyticsService.cs), [`PhaseStats.cs`](FactoryApp.Web/Services/PhaseStats.cs) |
| Resource allocation and status | Station recorded on every accepted move and test run | Station availability or assignment | [`Board.cshtml.cs`](FactoryApp.Web/Pages/Board.cshtml.cs) |
| Labor management | Operator email recorded on every accepted move and test run | Shifts, skills, labor time | [`Board.cshtml.cs`](FactoryApp.Web/Pages/Board.cshtml.cs), [`WorkflowHistoryRecord.cs`](FactoryApp.Domain/Entities/WorkflowHistoryRecord.cs) |
| Dispatching production units | None | Queues, assignment, role gating | none |
| Operations and detail scheduling | None | All | none |
| Document control | None | All | none |
| Maintenance management | None | All | none |

## Known limits

Found in code or recorded in pull requests. Deployment limits are also in [docs/deploy.md](docs/deploy.md).

**Data and workflow**

- No page creates builds, parts or users; demo data comes from the development seed.
- Test runs submitted in the UI are untimed: start and end share one timestamp, so they show `n/a` duration and do not enter the test-run median or p90. Only seeded runs have durations.
- A build can be completed with no test run or a failed one.
- Caps: 200 cards per column (the column count stops there), 200 parts, test runs and timeline rows on the detail page. With more than 200 history rows the oldest shown result may lack its start row; with more than 200 coded failed runs older rows show `n/a`.
- The app writes no error text to history; only seeded or imported rows have it.
- Rows with the same timestamp from different activities have no defined order beyond started first.

**Pages and live updates**

- A column refresh drops a half-filled test-run form, and can remove an error message on a card.
- A failed refresh answered with an error replaces that area with "The request failed. Reload the page and try again." until a later refresh; a network failure is silent.
- Changes between page load and the first stream connection are not replayed; there is no `Last-Event-ID` replay.
- `resync` is not filtered by build.
- One app instance only: events are held in memory.
- Over HTTP/1.1 about six open board or build pages per origin can stall requests.
- A stream stays open after sign-out in another tab or session expiry, until it reconnects.
- While the stream stays closed, the page is requested again on each failed attempt.
- The vendored htmx scripts have no version parameter, so a browser may keep an old copy after an upgrade. (`app.css` and `app.js` are versioned.)
- The phase cards push the Pareto and columns down. With five failure codes at 1280x720 only the top of the columns is visible without scrolling.

**Analytics**

- No date range or per-station view; whole percentages may not add to 100.
- Statistics and Pareto are recomputed on each load and refresh; speed on large data is not measured. Ages change only on refetch. An index for the board's latest-test lookup is open (#42).

**Security and deployment**

- No roles: every signed-in user can make every move and see operator emails.
- No sign-in rate limit or lockout.
- Local use only: no hosted deployment; behaviour behind a proxy is not verified; the container serves plain HTTP, connects as `sa`, trusts the server certificate; recreating it signs users out.

**Verification**

- Browser behaviour (reconnect, hidden tab, event filter) has no automated test. Browser checks used Chromium; narrow screens and other browsers were not checked; no load testing.

## Requirements

- .NET SDK 10.0.301 or a later 10.0 SDK (`global.json` sets `rollForward` to `latestFeature`). The container image uses the SDK image pinned in the `Dockerfile`.
- Docker. It runs SQL Server 2022 for local use, and the tests start their own SQL Server containers through Testcontainers.
- `dotnet-ef` 10.0.x, only for `scripts/apply-migrations.sh`: `dotnet tool update -g dotnet-ef --version "10.0.*"`. CI installs the same version as `Microsoft.EntityFrameworkCore.Tools` in `FactoryApp.Domain/FactoryApp.Domain.csproj`.

## Run it

Run these from the repository root.

### 1. Configure

```bash
cp .env.example .env
```

Edit `.env`: set `MSSQL_SA_PASSWORD` to a strong password of your own, and put the same value in the `Password=` part of `FACTORY_CONNECTION`. The value in `.env.example` is a placeholder. `.env` is git-ignored; do not commit it. The password must not contain `'` if you run the app container.

### 2. Start SQL Server

```bash
docker compose up -d --wait sql-server
```

The command waits for the health check; the app does not retry database connections. `docker compose logs sql-server | tail` shows the server log. If you change `MSSQL_PORT` from 1433, change the port in `FACTORY_CONNECTION` too.

### 3. Run the app with demo data

```bash
set -a; . ./.env; set +a
export FACTORY_DEV_SEED=true ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://localhost:5080
dotnet run --project FactoryApp.Web --no-launch-profile
```

`dotnet run` does not read `.env`, so the first line loads it. The `export` line overrides the `FACTORY_DEV_SEED=false` value in `.env`. With `FACTORY_DEV_SEED=true`, the app applies migrations and seeds demo users, builds, parts, test runs and history on startup. This works only in the Development environment.

### 4. Sign in

Open http://localhost:5080, sign in as `admin@example.com` with password `SecurePassword123!`, then open **Board** in the header. All three users have the same role.

This is a fixture password from `FactoryApp.Domain/TestFixtures/FixtureSeeder.cs`. All three seeded users (`test@example.com`, `admin@example.com`, `user@example.com`) share it, and it exists only when the dev seed runs. The seeder refuses to run outside Development. Never use the seed or this password outside development.

### Without the seed

The app does not migrate on startup unless the dev seed is on. To apply migrations only (the script loads `.env` itself and needs `dotnet-ef`):

```bash
./scripts/apply-migrations.sh
```

Then run the app as in step 3 with `FACTORY_DEV_SEED=false`. Migrations create no users, so a database that was never seeded has no one to sign in as.

### Run as a container

`docker compose --profile app up -d --build web` serves the app on http://localhost:8080. Create the schema and users first; see [docs/deploy.md](docs/deploy.md).

### Stop

```bash
docker compose down
```

`docker compose down -v` also deletes the SQL Server data volume.

If the app container is running, use `docker compose --profile app down`.

### Troubleshooting: line endings

`.gitattributes` forces LF for `.env.example` and `*.sh`, so a fresh clone is fine even when `git config core.autocrlf` is `true` (common on Windows and WSL setups). A clone made before that file existed can have CRLF in those files, and then `.env` gets CRLF too:

- after `set -a; . ./.env; set +a`, `docker compose` fails with `invalid hostPort: 1433`;
- `./scripts/apply-migrations.sh` fails with `set: pipefail: invalid option name`.

Fix, then run the step again:

```bash
sed -i 's/\r$//' .env scripts/apply-migrations.sh
```

## Tests and CI

`main` runs 332 tests in CI (as of 2026-12-01, commit `2a576fd`).

```bash
dotnet build
dotnet test
```

Docker must be running. The integration tests start SQL Server containers through Testcontainers (see `FactoryApp.Web.Tests/WebAppFactory.cs`).

CI (`.github/workflows/ci.yml`) always checks the syntax of `scripts/*.sh`. For production changes it runs a Release build and test, starts SQL Server from `docker-compose.yml` and runs `dotnet ef database update` against it, checks the Docker build context, builds the app image, and checks for a non-root user and no `.env*` files. CI does not start the app. The tests use the image pinned in that file. A pull request that changes only non-production files (Markdown, `LICENSE`, `.gitignore`, `.gitattributes`, `.mcp.json`, `.claude/`, `scripts/`, `.github/dependabot.yml`) skips these steps; pushes to `main` always run them.

## Layout

- `FactoryApp.Domain/`: vendored from `ng-graphql-playground`, with migrations and seed changes made here. Hand-added: `Transitions.cs`, `BuildService.cs` (create build, change status, submit test run, history), `TransitionResult.cs`, `DesignTimeFactoryDbContextFactory.cs`, `FailureCodes.cs`.
- `FactoryApp.Web/`: `Program.cs`; `EventHub.cs`, `EventsEndpoint.cs`; `Pages/` (Index, Login, Board, Detail, shared partials); `Services/` (AuthService, AnalyticsService with PhaseStats, TimelineService, ParetoService); `wwwroot/` (`app.js`, plus htmx 2.0.11 and the htmx SSE extension 2.2.4 pinned under `lib/htmx/`, see `VERSIONS.md`). `AuthService.cs` was copied from the GraphQL project with its JWT code removed.
- `FactoryApp.Web.Tests/`: xUnit tests. `WebAppFactory` runs the app against a Testcontainers SQL Server.
- Root: `Dockerfile`, `.dockerignore`, `docker-compose.yml`, `docs/deploy.md`, `scripts/`.

Rules that matter:

- No GraphQL, Elsa, Dapper or Redis.
- htmx stays on 2.x. htmx 4 changes SSE handling.
- In repository files, secrets live only in `.env` (git-ignored). `.env.example` is committed with placeholders only. Test-only passwords also appear in tracked files: one for the throwaway CI database in `.github/workflows/ci.yml`, and one in the development seed and the tests.
- Events are published after commit: the board handlers publish once `BuildService` has committed. A new caller of `BuildService` must publish too.

## Measured sprints

A point is one point of the weekly Claude Code usage meter. A sprint is a budget, not a calendar week. The meter shows whole numbers and covers all work on the account. The budget per sprint is 8 to 10 points and never more than 10; a sprint may use less. Only closed sprints are listed.

| Sprint | Points | Record |
|---|---|---|
| 2 | 5 | [discussion 97](https://github.com/pluto-atom-4/razor-htmx-showcase/discussions/97); pull requests #98 to #101 |
| 3 | 6 | [issue #96](https://github.com/pluto-atom-4/razor-htmx-showcase/issues/96) (assessment); readings in [discussion 110](https://github.com/pluto-atom-4/razor-htmx-showcase/discussions/110); pull requests #111 to #114 |

## Workflow

The project is built with an architect, builder and reviewer agent loop. The owner merges every PR. Shared agent rules are in [the rules file](.claude/rules/cavecrew-rules.md).

### Claude Code configuration (optional)

`.claude/` and `.mcp.json` hold the shared Claude Code configuration. Building, running and testing the app do not need it.

These files start commands on your machine. Before you run Claude Code on a branch or fork that changes them, read the changes. The file guard hook is a convenience, not a security boundary.

Prerequisites:

- `bash`, `jq` and `git`.
- `code-review-graph`, `graphify` and `graphify-mcp`, installed separately. `graphify-mcp` reads `graphify-out/graph.json`, which you build locally and which is git-ignored.
- `GITHUB_MCP_PAT`: set it in your shell environment, outside this repository, as a fine-grained personal access token limited to this repository, with only the permissions you need (the architect agent reads and writes issues). Never write its value into a file in the repository.
- `gh`, used by the `gate-enforcer` agent to read CI results.
- The `issue-build-review-loop` skill, the `caveman` plugin and user-level comment rules. They are not part of this repository.

#### Pre-commit check (optional)

`scripts/check-ai-config.sh` checks staged changes to `.claude/` and `.mcp.json` before a commit:

- `.claude/settings.json` and `.mcp.json` are valid JSON;
- `.claude/hooks/*.sh` pass `bash -n` and have LF line endings;
- `.claude/settings.local.json` is not staged;
- those staged files hold no recognised token pattern, user home path or email address. `example.com`, `.org`, `.net` and some no-reply addresses are allowed.

It needs `bash`, `git` and `jq`. It is a local convenience: it is not a CI check or a security boundary, `git commit --no-verify` skips it, and it does not run until you install it. The pattern list is not complete.

First see whether `core.hooksPath` is set:

```bash
git config --show-origin --get core.hooksPath
```

- **No output:** install once, from the main checkout. Linked worktrees use the same hook.
- **A global hooks directory is set:** Git ignores `.git/hooks` unless your global `pre-commit` calls the repository hook. If it calls `$(git rev-parse --git-common-dir)/hooks/pre-commit`, install once, from the main checkout. If it calls `$(git rev-parse --git-dir)/hooks/pre-commit`, each linked worktree has its own Git directory, so also run the install block inside every worktree. If your global hook does not call a repository hook, this check does not run; adjust that hook first. Do not install into the global directory.
- **A repository-level path is set** (for example by Husky): add `bash scripts/check-ai-config.sh || exit 1` to the `pre-commit` hook in that directory instead of running the install block.

Install, from the repository root:

```bash
h="$(git rev-parse --git-dir)/hooks/pre-commit"
if [ -e "$h" ]; then
  echo "$h already exists: add 'bash scripts/check-ai-config.sh || exit 1' to it, before any exit or exec line"
else
  mkdir -p "${h%/*}" &&
  printf '%s\n' '#!/bin/sh' 'if [ -f scripts/check-ai-config.sh ]; then exec bash scripts/check-ai-config.sh; fi' > "$h" &&
  chmod +x "$h"
fi
```

The hook runs the script from your checked-out branch, so read changes to it before you commit on a branch or fork that modifies it. On a branch without the script, the hook does nothing. To uninstall, delete the hook file.

## License

[MIT](LICENSE). The vendored htmx files in `FactoryApp.Web/wwwroot/lib/htmx/` keep their own licenses (packages and versions in `VERSIONS.md`).
