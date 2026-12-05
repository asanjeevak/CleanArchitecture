# Clean Architecture Store and Service-Decomposition Reference

This repository contains two intentionally separate .NET 10 examples: the original modular monolith in `CleanArchitecture.slnx`, and the polyglot microservice reference in `microservices/CleanArchitecture.Microservices.slnx`. The monolith demonstrates customer/catalog/order checkout with one selected relational provider; the separate services demonstrate MongoDB catalog documents, PostgreSQL customer/order/payment/notification data, RabbitMQ outboxes, Stripe/Razorpay hosted checkout, and analytics projections.

The monolith does **not** call payment gateways. The multi-service solution owns payment/provider integration. Both remain examples, not a production availability guarantee; real account/tenant/database/network, SLO/RTO/RPO, compliance, and failover decisions are required before production. A standalone Identity Admin portal/API administers the shared local Keycloak realm; the monolith and microservices retain separate API clients, scopes, and business authorization boundaries.

## Architecture overview

The monolith follows inward dependencies: API → Application → Domain; Infrastructure implements Domain ports. A separate PostgreSQL migrations assembly supports the alternate provider.


### `CleanArchitecture` API
**Presentation layer**

- Entry point of the application
- Handles HTTP requests and responses
- Configures middleware and dependency injection
- No business logic

### `CleanArchitecture.Application`
**Application layer**

- Contains application logic and use cases
- Implements **CQRS** using **MediatR**
- Defines commands and queries
- Depends only on the Domain layer

### `CleanArchitecture.Domain`
**Core domain**

- Contains business entities
- Defines repository interfaces
- Completely independent from frameworks
- No dependency on EF Core or ASP.NET

### `CleanArchitecture.Infrastructure`
**Infrastructure layer**

- Handles database access using **Entity Framework Core** for SQL Server or PostgreSQL
- Implements repositories
- Contains `DbContext` and migrations
- Depends on the Application layer

---

## 🔗 Dependency Flow
Api → Application → Domain
Api → Infrastructure → Application → Domain



Dependencies always point **inward**, never outward.

---

## Persistence choices

- Entity Framework Core
- Monolith: one provider per deployment (`SqlServer` or `PostgreSql`), with provider-specific migrations.
- Microservices: MongoDB for Catalog/Analytics document use cases; PostgreSQL for Customer/Order/Payment/Notification transactions; RabbitMQ for durable local events.
- Code-first migrations
- Monolith database logic stays in Infrastructure; each microservice owns its database and migrations.

---

## Getting started

- [Local monolith setup](docs/getting-started/local-development.md): shared PostgreSQL-backed Keycloak identity stack + SQL Server or PostgreSQL, React/Vite, tests, and `CleanArchitecture.http`.
- [Microservice stack setup](docs/getting-started/microservices.md): the same Keycloak realm, MongoDB, PostgreSQL, RabbitMQ, Customer/Catalog/Order/Payment/Notification/Analytics services, Identity Admin portal/API, and the complete local HTTP journey.
- [Complete local initializer](deploy/initialize-local-environment.ps1): repeatable startup of shared identity, either monolith database provider, all microservices/data stores, and health checks without deleting volumes.
- [AWS integration](docs/getting-started/aws.md) and [Azure integration](docs/getting-started/azure.md): regional templates, managed secrets/identity, migration steps, global routing and DR prerequisites.
- [Cloud configuration contract](docs/getting-started/cloud-integration.md): shared runtime settings, state, security, and global-availability decisions.

For domain logic, use-case flows and rationale, read the [order fulfillment knowledge base](docs/knowledge-base/order-fulfillment.md), [domain data patterns](docs/knowledge-base/domain-data-patterns.md), [repository stack and Keycloak learning guide](docs/knowledge-base/repository-stack-and-keycloak.md), [Keycloak control-plane ADR and risk review](docs/architecture/keycloak-admin-control-plane-adr.md), [catalog policy modes and example flow](docs/architecture/catalog-authorization-policy-flow.md), [C4/sequence diagrams](docs/architecture/overview.md), [module/service boundary guide](docs/architecture/module-and-service-boundaries.md), [persistence tradeoffs](docs/data-store-tradeoffs.md), and [low-downtime database migration runbook](docs/operations/database-migration-with-low-downtime.md).

Use [`docs/operations/run-and-diagnose.md`](docs/operations/run-and-diagnose.md) as the single local command reference for prerequisites, PowerShell environment setup, startup/stop, health checks, HTTP examples, safe cleanup, diagnostics, and verified-versus-pending state.

Cross-domain software-delivery workflows live in [`skills.md`](skills.md), [`agents.md`](agents.md), [`claude.md`](claude.md), and the on-demand `.claude/skills/` and `.claude/agents/` directories.

### Quick verification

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

Database HTTP integration tests need explicitly configured disposable test connections. Never put real customer data, gateway credentials, or production connection strings in source control or tests.

