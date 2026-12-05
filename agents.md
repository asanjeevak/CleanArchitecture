# Repository Guidance for Coding Agents

## Project map

- `CleanArchitecture` is the ASP.NET Core API and composition root; it also serves the built React SPA from `wwwroot` when present.
- `CleanArchitecture.Application` contains MediatR commands, queries, and handlers.
- `CleanArchitecture.Domain` contains customer, catalog, and order entities plus repository abstractions.
- `CleanArchitecture.Infrastructure` contains provider-neutral EF Core mappings, repositories, SQL Server persistence, and its migration history.
- `CleanArchitecture.Infrastructure.PostgreSql` contains the isolated PostgreSQL migration history.
- `CleanArchitecture.Tests` contains unit, API, and opt-in SQL Server/PostgreSQL integration tests.
- `frontend` is the independently testable React/TypeScript storefront.
- `deploy/aws` and `deploy/azure` contain cloud-specific Terraform; `deploy/keycloak` contains local-only OIDC realm configuration.
- `docs/` contains onboarding, ADRs, C4 views, the feature knowledge base, data-store tradeoffs, and delivery playbooks.

## Architecture and implementation rules

- Keep dependencies directed inward: the Domain must not reference the API or Infrastructure; Application depends on Domain; Infrastructure implements Domain abstractions; the API composes the layers.
- Keep EF Core and SQL Server/PostgreSQL details inside Infrastructure. Do not query the database from controllers or handlers directly.
- Keep HTTP request/response contracts in the API. Do not bind or expose Domain entities directly as HTTP payloads.
- Use resource-oriented customer routes under `/api/customers`, validate request data at the API boundary, and return meaningful HTTP status codes (`201`, `204`, `400`, `404`).
- Propagate `CancellationToken` through asynchronous application and persistence calls. Represent missing database records with nullable results rather than fake entities.
- Keep database reads read-only where possible. Add or change EF migrations whenever the persisted model changes; never apply migrations automatically during normal application startup.
- Validate required configuration at startup. Do not commit credentials or environment-specific production connection strings; use user secrets locally and the deployment platform's secret store outside development.
- Avoid introducing packages or infrastructure without a demonstrated need. Keep dependency versions compatible with the target framework and address NuGet audit warnings rather than suppressing them.
- Treat SQL Server and PostgreSQL as alternative providers selected by `Database:Provider`; do not assume one provider's migration or SQL behavior applies to the other.
- Keep migrations provider-specific and run `deploy/run-migrations.sh` as an explicit deployment task; never migrate the production schema during normal API startup.
- Keep authentication provider-neutral in the application: Keycloak for local development, Cognito in the AWS example, and Microsoft Entra in the Azure example. Enforce scopes in the API, not only in the SPA.
- Keep the order/stock write authoritative in one relational transaction. Do not add a NoSQL store unless a specific module access pattern demonstrates a benefit and its consistency/recovery model is documented.
- Keep cloud SDKs, secrets, and managed-service configuration out of Domain and Application. Use environment-based configuration and cloud secret stores.

## Verification

Run these commands from the repository root after relevant backend changes:

```powershell
dotnet restore CleanArchitecture.slnx
dotnet build CleanArchitecture.slnx --no-restore
dotnet test CleanArchitecture.slnx --no-build
```

For persistence changes, add or update tests that exercise the changed behavior against each affected provider. Use only disposable test databases; do not rely on a developer's LocalDB or real customer data for automated CI. The monolith provider integration test requires `RUN_DATABASE_INTEGRATION_TESTS=true`, `DATABASE_PROVIDER`, and `DATABASE_TEST_CONNECTION`.

For frontend changes, run `npm ci`, `npm run lint`, `npm test`, and `npm run build` in `frontend`. For cloud/IaC changes, run `terraform fmt -check`, `terraform validate`, and a plan using non-production state/credentials. CI additionally runs SAST, SCA, DAST, and the database integration profiles.

## Cross-domain delivery expectations

- Start from user outcomes, constraints, data classification, acceptance examples, and measurable nonfunctional requirements; label unknowns and assumptions.
- Choose architecture by quality attributes and operating constraints; capture consequential decisions as ADRs and communicate context/container/component/runtime/deployment views as appropriate.
- Break work into vertical, independently reviewable stories with observable acceptance criteria and explicit dependencies/risks. Relative estimates belong to the people doing the work; do not turn story points into individual hours or compare team velocity as productivity.
- Use SOLID, DRY, and YAGNI as tools, not checklists. Prefer the least complex design that preserves explicit security, reliability, accessibility, and data-integrity requirements.
- Test domain rules as unit tests, persistence/provider behavior with disposable integration tests, API/UI contracts with component tests, and critical journeys end-to-end. Include negative paths, concurrency, retries, and cancellation where relevant.
- Apply threat modeling and secure-by-default review at design time; use SAST, DAST, SCA, secret scanning, least-privilege CI, and reviewed dependency/action updates. Never bypass a failing security or quality gate to force green CI.
- Plan capacity from demand/peak/failure scenarios and measured load, define SLI/SLO, headroom, scaling bounds, quotas, RTO/RPO, cost ownership, and a tested recovery path before production commitments.
- Data pipelines need named owners, source contracts, schema evolution, idempotency, retries/DLQ, quality checks, lineage, privacy/retention, replay/backfill, observability, and cost controls.
- Use MCP only for a demonstrated tool-integration need and scope each tool to the minimum data/actions required. Use RAG only for grounded retrieval over an approved corpus; protect document ACLs, evaluate retrieval/groundedness, monitor inference endpoints, and do not send secrets/PII to an unapproved model.
- Delegate bounded read-only or testable work to specialized agents when available; the primary agent owns integration, verification, security, and final decisions. Agent output is advisory and must be checked against repository evidence.

See [`skills.md`](skills.md), [`docs/architecture/overview.md`](docs/architecture/overview.md), and [`docs/data-store-tradeoffs.md`](docs/data-store-tradeoffs.md) for detailed reusable workflows and rationale.

## Working-tree safety

- Preserve pre-existing user changes and untracked files. Do not reset, clean, or overwrite them as a shortcut.
- Treat local IDE configuration and analysis configuration as user-owned unless the task explicitly asks to change them.
- Do not use real customer data, secrets, or production databases in tests or examples.