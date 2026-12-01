# razor-htmx-showcase

Manufacturing workflow showcase (Build, Part, Test-run): ASP.NET Core minimal API + Razor Pages + HTMX, live updates over SSE, per-phase analytics. **No GraphQL.** The plan, roadmap, budget and gates are in discussion 2.

## Read first

- Discussion 1: blueprint and its four decisions. Discussion 2: strategy, roadmap, budget and gates, with a link to each sprint's post. A sprint post holds that sprint's readings and assessment; task scopes are in the sprint issues. Discussions 44 and 45 are design references. All in `pluto-atom-4/razor-htmx-showcase` (`gh api` or `gh discussion view`).
- Start from the roadmap in discussion 2: take the next unmerged pull request, after checking the open items of its sprint.

## Rules

- Stack: .NET SDK 10.0.301, SQL Server 2022 in Docker, EF Core, htmx 2.x and its SSE extension pinned (htmx 4 changes SSE handling).
- `FactoryApp.Domain` is a vendored snapshot from `~/Documents/stoke-full-stack/ng-graphql-playground/backend/src/FactoryApp.Domain`. Copy `AuthService.cs` from the GraphQL project. Do not reference or copy Hot Chocolate, Elsa, Dapper or Redis.
- Builder cap per issue: 2 production files plus tests for service, domain, endpoint and script work, 4 for Razor UI work with wiring files counted. More needs an owner-approved one-off cap written in the issue, or a split.
- Events are published after commit, never before. Every accepted status change writes one `WorkflowHistory` row (station, operator).
- Secrets only in `.env`; commit `.env.example`.

## Workflow

- Use `issue-build-review-loop` with a Haiku builder. Run the architect (Sonnet) only when the spec is unclear. cavecrew-reviewer runs each round, slop-hunter once per pull request. Ask the owner before a third round; never more than 4. Agents never merge; the owner merges.
- A sprint is 8 to 10 points of the weekly usage meter and never more than 10. It is a budget, not a calendar week. Read the meter at the sprint start and before and after each pull request (ask the owner if no current reading is available; never estimate it from token logs). Apply the gates in discussion 2.
- Comment rules come from the user-level CLAUDE.md. Do not duplicate the discussions here.

## Commands

- `docker compose up -d` then `./scripts/apply-migrations.sh` (needs `.env` copied from `.env.example`; quote `FACTORY_CONNECTION`, it contains spaces).
- `dotnet build` and `dotnet test` at the repo root. CI runs both, then starts SQL Server from `docker-compose.yml` and runs the migrations against it. The pinned image digest lives only in that file; the tests read it from there. Pull requests that change only non-production files (list in `.github/workflows/ci.yml`) skip these CI steps; pushes to `main` run them all.
- `FactoryApp.Domain/DesignTimeFactoryDbContextFactory.cs` and `FactoryApp.Domain/Transitions.cs` are hand-added to the vendored domain; the first lets `dotnet ef` work without a web host, the second holds the build and test-run transition tables.
- Branches `feat/issue-N-short-desc`, one PR per issue, `Closes #N` in the PR body.
