# Architecture and Reliability Plan

## Scope and status

This document tracks the implemented storefront/order reference, the local Keycloak administration control plane, and the remaining production decisions. The original customer CRUD/build defects were fixed; later work added a transaction-safe order example, React UIs, two relational provider modes, a separate Keycloak Admin API/portal, two Catalog authorization modes, and cloud deployment templates. The identity integration is a local reference only; this sample is still not production-ready until the adopting team supplies real identity/database/network configuration, reviews plans, sets SLO/RTO/RPO, and runs its deployment and recovery exercises.

## Existing components and features

| Component | Current responsibilities and features |
| --- | --- |
| `CleanArchitecture` | ASP.NET Core API composition root, customer/catalog/order controllers, OIDC scope policies, ProblemDetails, health checks, static SPA host, development-only OpenAPI. |
| `CleanArchitecture.Application` | MediatR customer/product/order commands and queries with cancellation propagation. |
| `CleanArchitecture.Domain` | Customer, product, order, and immutable order-line snapshot entities; repository ports and domain errors. |
| `CleanArchitecture.Infrastructure` | EF Core model, SQL Server provider/migrations, repositories, atomic inventory operations. |
| `CleanArchitecture.Infrastructure.PostgreSql` | Separate PostgreSQL migration history; Npgsql is selected through `Database:Provider`. |
| `CleanArchitecture.Tests` | Controller/domain tests and a provider-backed HTTP checkout race/cancel integration test (enabled with disposable DB environment variables). |
| `frontend` | React/TypeScript/MUI SPA, OIDC PKCE, query caching, forms, customer/catalog/checkout, Vitest/ESLint. |
| `microservices/` | Separate MongoDB catalog, PostgreSQL customer/order/payment/notification services, RabbitMQ outboxes, Mongo analytics projection, and shared contracts/identity helper. |
| `identity-admin-portal` / `microservices/IdentityAdminService` | Separate admin PKCE portal and typed Keycloak Admin REST API for standard user lifecycle, business roles, allowlisted client templates, and Authorization Services; administrative-role grants are deliberately excluded from ordinary user-management operations. |
| `compose.identity.yml`, `deploy/keycloak/` | One PostgreSQL-backed shared Keycloak local project and idempotent Admin REST realm bootstrap; both business stacks use separate clients and the shared identity network. |
| `deploy/initialize-local-environment.ps1` | Idempotent local orchestrator for shared Keycloak, realm bootstrap, one monolith provider, all microservices and datastores, plus readiness checks; reuses stable secrets and does not provision cloud infrastructure or remove volumes. |
| `deploy/` and Compose files | SQL Server/PostgreSQL monolith profiles, microservices local dependencies, provider-specific migration bundles, AWS ECS/Cognito and Azure Container Apps/Entra Terraform templates. |
| `docs/` | C4 architecture, ADRs, feature knowledge base, data-store tradeoffs, onboarding, and cross-domain delivery playbook. |

## Findings addressed in Phase 0

- Fixed the API's call to a misspelled/non-matching infrastructure DI extension and registered connection options with startup validation.
- Corrected the `Microsoft.OpenApi` 3.x incompatibility with the ASP.NET Core 10 source generator; the API now uses compatible, patched `Microsoft.OpenApi` 2.7.5.
- Removed the duplicate `customers` path segment so CRUD routes use `/api/customers` and `/api/customers/{customerId}`.
- Added validated API request/response contracts rather than binding Domain entities directly.
- Changed create to `201 Created` with a resource location, delete to `204 No Content`, and missing get/update/delete results to `404 Not Found`.
- Made repository not-found results nullable, made read queries no-tracking, and propagated cancellation tokens through handlers and EF Core operations.
- Moved the LocalDB connection string from shared settings to `appsettings.Development.json`; non-development deployments must provide their own secret-backed value.

## Remaining production decisions and gaps

### Required before a production rollout

- Replace sample/placeholder cloud inputs with reviewed private network topology, real database endpoints, TLS, managed secrets, OIDC tenant/pool registration, role assignments, callback origins, DNS/certificates, and log retention.
- Provision and own the managed database separately; review/apply the IaC plan in a non-production account/subscription. Terraform here intentionally expects an existing VPC/VNet, database, secret, and registry/logging resource rather than creating costly environment-specific foundations.
- Pin GitHub Actions to reviewed commit SHAs, enable branch protection and required checks, configure OIDC-based cloud deploy credentials, and restrict release workflow environments/approvers.
- Set explicit `AllowedHosts`, privacy/retention policy, customer access model, audit requirements, secret rotation, rate limits, request quotas, and production support ownership.
- Before production, constrain the provisioner's broad Keycloak `manage-realm`/`manage-clients`/`manage-authorization` grants with fine-grained admin permissions and prove cross-client/realm denial. Validate the existing AWS Secrets Manager and Azure Key Vault adapters against least-privilege cloud identities, secret rotation, rollback, and audit requirements before enabling confidential client creation.
- Replace local Keycloak `start-dev` plus a single PostgreSQL container with an approved HA identity topology, managed database/backups, network policy, monitoring, recovery drills, and measured login/decision SLOs; the current local profile is not globally available.
- Decide availability, capacity, autoscaling bounds, backup retention, restore objectives, disaster recovery region, SLI/SLO/alerts, and on-call/runbooks using real workload measurements.
- Validate staged schema migration/rollback/forward-fix procedure and verify restore from backup before first production data.
- Run security/privacy review for the actual identity tenant, ingress, data classification, deployment and DAST findings; the template scan is not certification.

### Good-to-have only when requirements justify them

- Pagination/search and API versioning before collections grow or external clients need compatibility guarantees.
- Audit events, soft deletion, tenant isolation, shipping, or eventual-consistency projections only with approved domain/retention/scale needs. Order/payment idempotency and event projections exist in the separate reference solution, but production ownership/retention needs approval.
- Customer notification delivery currently uses operator-entered contact and explicit consent snapshots in the microservice example. Before production, load contact/consent from an authoritative customer profile (implemented here) and complete jurisdictional opt-in, unsubscribe, retention, sender registration, and privacy review.
- MCP, RAG, vector database, or model inference endpoint only after an approved user problem, data permissions, quality evaluation, model/region/cost policy, and abuse/security review. The current storefront does not need generative AI.

## Battle-tested implementation sequence

### Phase 0 — Build and CRUD correctness (completed)

- Restore a clean dependency graph and make the solution build.
- Validate required database configuration early; keep development connection settings separate from production secrets.
- Define explicit API contracts and HTTP status semantics; preserve cancellation and not-found behavior end to end.
- Add targeted automated tests and run the complete solution test command.

### Phase 1 — Core product flow (implemented)

Customer CRUD, catalog creation/read, order placement/retrieval/cancellation, stock reservation/restore, snapshot totals, validated API DTOs, scope authorization, ProblemDetails, liveness/readiness, and responsive React journeys are implemented.

### Phase 2 — Persistence and verification (implemented; local provider checks passed)

SQL Server and PostgreSQL are selectable alternatives, each has its own EF migration history/bundle, and the monolith integration test covers migration-from-empty, HTTP checkout concurrency, and cancellation. On 2026-12-05, the monolith suite passed 14/14 against disposable PostgreSQL and 14/14 against disposable SQL Server; the microservices suite passed 24/24 with its disposable PostgreSQL connectivity test enabled. The SQL Server host test must use `127.0.0.1,1433` in this environment; `localhost` timed out despite the container health check. Full-stack smoke also exercised MongoDB/RabbitMQ paths, but dedicated MongoDB/RabbitMQ contract suites and production migration jobs remain open.

### Phase 3 — Security and delivery (template implemented; repository setup required)

GitHub workflow includes restore/build/test, NuGet/npm audit, CodeQL, dependency review, OWASP ZAP baseline, release image publishing, and manual deployment workflows. It still needs explicit microservice/frontend/IaC jobs, protected deployment environments, immutable action SHA pinning, and credential-free OIDC cloud federation before it is a complete release gate.

### Phase 4 — Cloud onboarding (templates implemented; no infrastructure provisioned)

AWS templates provision a VPC foundation, regional ECS/Fargate API/Cognito stamp, and a CloudFront/WAF/Route 53 global entry point. Azure templates provision Entra/Container Apps regional resources and a Front Door/WAF global entry point. They expect existing managed database/registry/key vault/logging foundations and have not been plan-applied against real accounts. Separate microservice deployment stamps/jobs and cross-region database replication/promotion automation remain to be implemented/validated.

### Phase 5 — Measured operations and remaining backlog

The requested polyglot microservice reference is implemented: MongoDB owns catalog/analytics documents; PostgreSQL owns customer, inventory/order, payment, and notification operational records; RabbitMQ carries durable outbox events. The monolith remains one relational provider at a time; it now shares the local Keycloak realm but retains a distinct OIDC client/audience and only its existing API-scope enforcement. Do not equate this local reference with global production readiness.

## Latest local verification snapshot — 2026-12-05

- The fresh shared Keycloak environment bootstrapped twice through Admin REST; discovery, all service readiness URLs, `smoke-identity-admin.ps1`, and the `smoke-local.ps1` end-to-end journey passed. Catalog allow/deny and the order/payment/refund/analytics flow passed in both `TokenPermissions` and `RemoteDecision` modes. The full-stack run used the SQL Server monolith profile; a full-stack PostgreSQL profile and browser-driven PKCE sign-in remain unverified.
- Monolith provider tests passed 14/14 for both SQL Server and PostgreSQL; microservices passed 24/24 including PostgreSQL connectivity. Storefront lint/tests/build passed (5 tests); Identity Admin portal lint/tests/build passed (7 tests); both `npm ci` runs reported zero vulnerabilities.
- `terraform fmt -check -recursive deploy`, backend-free init, and `validate` passed for `aws-foundation`, `aws`, `aws-global`, `azure`, and `azure-global` using Terraform 1.9.8. No cloud plan/apply was run; Terraform printed an update-available notice.
- User-authorized test reset removed project app containers and data volumes after the smoke run. Docker pruning reclaimed 3.51 GB of unused images and 19.04 GB of build cache; only three unrelated Kind containers/images and their two volumes remain. No operator or production credentials were used or retained; one initial disposable test-only placeholder appeared in session status and its container/volume were discarded before any tests used it.

## Explicit pending-task checklist (next planning session)

### P0 — finish/verify current implementation

- [x] After the user-authorized reset, create a fresh Keycloak PostgreSQL volume, run the Admin REST bootstrap twice, and verify discovery, shared issuer/client behavior, Identity Admin API access, and the monolith token path. The old volume was intentionally not reused; restart persistence and migration from old realm-import data remain separate checks.
- [ ] Run the full initializer with the PostgreSQL monolith profile; this run exercised the full stack with SQL Server and separately exercised the monolith PostgreSQL provider test.
- [x] Run both Catalog policy modes plus `microservices/scripts/smoke-identity-admin.ps1`; Admin API-created identities/tokens were accepted by the monolith API, and the Order-consumer/fan-out changes passed the live journey.
- [x] Verify all readiness endpoints in the fresh SQL Server + microservices stack. The named test volumes were removed after the explicitly requested reset/verification; this did not validate reusing a pre-existing volume.
- [x] Rerun `microservices/scripts/smoke-local.ps1` in both modes. It asserted order lines/totals, Order `Paid` then `Refunded`, Analytics `Captured` then `Refunded`, event fan-out, and consent-aware notification.
- [ ] Execute the individual examples in `microservices/Microservices.http` and inspect RabbitMQ queue depth/DLQs explicitly.
- [ ] Add/run dedicated disposable MongoDB, RabbitMQ, and service-contract integration suites. Full E2E exercised MongoDB/RabbitMQ, and microservices PostgreSQL connectivity passed, but those are not substitutes for focused failure/replay/DLQ tests.
- [x] Run monolith SQL Server/PostgreSQL and microservices PostgreSQL integration tests against disposable databases: 14/14, 14/14, and 24/24 respectively.
- [x] Validate AWS/Azure Terraform: `fmt -check -recursive deploy`, backend-free `init`, and `validate` passed for all five Terraform projects. No cloud plan/apply has been run.
- [ ] Generate production migration bundles/jobs for each microservice database. `EnsureCreated`/`MigrateOnStartup` in the microservice solution is Development-only local bootstrap and is not the production deployment path.
- [ ] Add payment refund and webhook transition tests; verify signature/raw-body/duplicate/amount-mismatch behavior and Razorpay `payment_id`/refund callback mapping. Test real Stripe/Razorpay **test-mode** accounts only after authorized credentials are supplied.
- [ ] Verify `PaymentService` only moves to Captured/Refunded from verified gateway webhook or an authoritative reconciliation operation; reconcile PendingReconciliation attempts/refunds and alert on stuck state.
- [ ] Review local HMAC credentials, Keycloak scopes/audiences, callback URLs, bootstrap role/scope allowlist, and direct-grant state; ensure no test-only password grant or local secret is enabled in shipped realm/config. The smoke's password-grant client must remain disposable and distinct from browser clients.
- [ ] Add a disposable Keycloak integration-test profile to CI; unit tests and PowerShell parse checks do not prove Admin REST behavior against the pinned server.

### P1 — production hardening / cloud deployment

- [ ] Enable Keycloak fine-grained admin permissions and narrow provisioner authority to the specific resources/clients/actions required; test cross-client/realm denial, privilege escalation, last-admin safety, and audit events.
- [ ] Implement a delegated-administrator onboarding workflow in the portal and Identity Admin API. The current first-admin process is break-glass/out-of-band, and ordinary user creation/role assignment intentionally rejects administrative roles; add a separate least-privilege admin grant/revoke operation for allowlisted `identity.*` roles, with step-up or independent approval for privilege elevation, no self-elevation, last-admin protection, and secret-free audit records.
- [ ] Add disposable-Keycloak integration and browser-driven E2E coverage for the full admin journey: an authorized administrator creates another administrator through the dedicated workflow, creates system users and business roles, manages restricted client templates and Authorization Services resources/scopes/policies/permissions, and verifies allowed/denied Catalog behavior in both enforcement modes. Verify unauthorized callers are rejected and admin-role revocation takes effect; keep initial bootstrap credentials outside the portal and repository.
- [ ] Validate the existing AWS Secrets Manager and Azure Key Vault adapters for confidential client creation: least-privilege workload identity, versioning/rotation, fail-closed behavior, partial-client compensation, audit/log redaction, and proof that the secret never reaches API responses or the portal.
- [ ] Decide whether/how to deploy Keycloak and Identity Admin to supported AWS/Azure environments; Cognito and Entra are different providers, not interchangeable Keycloak Admin REST backends. Design multi-AZ identity/PostgreSQL, backup/restore, private network, migration, and recovery before global claims.

- [ ] Add microservice-specific AWS ECS and Azure Container Apps service deployment templates (Catalog, Customer, Order, Payment, Notification, Analytics), provider-specific secret/IAM/managed identity, queues, DBs, health probes, and migration jobs.
- [ ] Implement least-privilege AWS/Azure workload identities for Order→Catalog/Customer/Payment and EventBus; the current local HMAC contract is not the production credential strategy.
- [ ] Provision private managed MongoDB/PostgreSQL/SQL Server, provider registry/network/Key Vault/Secrets Manager, WAF rules, private endpoints, TLS, alarms, backup/PITR, retention, and audit.
- [ ] Rehearse regional failover: fence former writer, confirm replica lag/RPO, promote exactly one write leader, rotate/update writer endpoint, enable `Availability:WriteEnabled`, shift Route 53/Front Door, replay webhooks/outboxes, reconcile, and test failback.
- [ ] Define and approve global SLO/SLI, peak-load/capacity budget, scaling/connection limits, cost, RTO/RPO, DR region, on-call, and incident runbooks. The edge service alone cannot make databases/gateways globally available.
- [ ] Complete sender verification/consent/unsubscribe/provider quota/compliance for SES/SNS and Azure Communication Services, and PCI/payment/jurisdiction review for merchant accounts/UPI/refunds/disputes.
- [ ] Add approved database migration between servers runbook to rehearsal, and test backup restore/CDC/cutover/rollback on both database providers.

### P2 — domain data engineering and evolution

- [ ] Add container-backed tests for order/payment outbox publishing, inbox deduplication, dead-letter replay, Mongo order-projection rebuild/reconciliation, and deletion/retention.
- [ ] Add pipeline contracts, schema versioning, lineage/run metadata, data-quality dashboards, freshness/lag alerts, replay/backfill scripts, PII retention/erasure, and a tested rebuild path.
- [ ] Decide whether analytics needs a separate warehouse/lakehouse. If so, add only after consumer/SLO/data-owner requirements are known; no reporting fact tables, CDC/ETL framework, or cloud data-lake project has been provisioned.
- [ ] Add a CustomerService profile-update/consent revocation workflow and propagate changes to notification preferences with auditable events; current service supports create/read only.
- [ ] Add payment dispute/refund settlement reconciliation schedules and an operator repair/audit screen; gateway dashboards/webhooks alone do not reconcile a ledger.
- [ ] Do not add MCP/RAG/inference to this domain until an approved use case/data permission/evaluation need exists; see `.claude/skills/ai-mcp-rag/SKILL.md`.

## Validation commands

```powershell
dotnet restore CleanArchitecture.slnx
dotnet build CleanArchitecture.slnx --no-restore
dotnet test CleanArchitecture.slnx --no-build
dotnet restore microservices/CleanArchitecture.Microservices.slnx
dotnet build microservices/CleanArchitecture.Microservices.slnx --no-restore
dotnet test microservices/CleanArchitecture.Microservices.slnx --no-build
Set-Location frontend
npm ci
npm run lint
npm test
npm run build
Set-Location ..\identity-admin-portal
npm ci
npm run lint
npm test
npm run build
```

For the provider-backed integration test, set `RUN_DATABASE_INTEGRATION_TESTS=true`, `DATABASE_PROVIDER`, and `DATABASE_TEST_CONNECTION` to a disposable SQL Server or PostgreSQL admin-capable test connection. Never point it at a shared or production database.