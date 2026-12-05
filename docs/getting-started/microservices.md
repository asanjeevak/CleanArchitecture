# Getting started: decomposed store, payment, notification, and analytics services

## Separate solution boundary

The original `CleanArchitecture.slnx` remains a modular monolith and its checkout remains order/inventory only. The independent `microservices/CleanArchitecture.Microservices.slnx` demonstrates a different deployment boundary:

| Service | Owns | Store / adapter |
| --- | --- | --- |
| `CatalogService` | Product descriptions, SKU uniqueness, flexible bounded attributes, catalog versions | MongoDB document collection |
| `CustomerService` | Customer profile, unique normalized email, phone and explicit notification consent | Separate PostgreSQL database |
| `OrderService` | Stock reservations, order state, immutable product/price/currency snapshots, idempotency and order outbox | PostgreSQL relational transaction |
| `PaymentService` | Payment attempts, hosted gateway references, provider webhook inbox, state transitions and outbox | Separate PostgreSQL database; Stripe, Razorpay, or local Demo adapter |
| `NotificationService` | Notification event/channel inbox, delivery attempts and status | Separate PostgreSQL database; local console, AWS SES/SNS, or Azure Communication Services adapters |
| `AnalyticsService` | Rebuildable order/payment read projections and daily submitted-order-value aggregation | MongoDB projection documents |

The data pipeline is `OrderService PostgreSQL transaction → durable order outbox → RabbitMQ quorum queue → AnalyticsService Mongo upsert`. Payment state uses a durable outbox and a fan-out exchange with separate Order and Analytics quorum subscriptions, so both bounded contexts receive every state change; each consumer has its own dead-letter queue. NotificationService deduplicates by event/channel before sending. Projections are not authoritative and can be rebuilt from source events. The sample intentionally does not make a distributed ACID transaction across Catalog, Order, Payment, and Notification.

## Local prerequisites

- .NET 10 SDK and Docker Compose v2 with enough memory for Keycloak, MongoDB, PostgreSQL, RabbitMQ, and service containers.
- Ports `5174`, `8081`–`8087`, `8280`, `5433`, `5673`, `15673`, and `27018` available. The monolith may run concurrently because both stacks use one separately managed Keycloak instance.

This profile binds data services to loopback for local development. MongoDB has no password in this disposable local profile; never reuse it or the development HMAC key in a shared environment. PostgreSQL databases and demo payment state use local volumes.

## Start the complete microservice stack

From PowerShell at the repository root, set local-only secrets, start the shared identity project, and bootstrap its realm before starting the services:

For the complete monolith + microservices + data-store environment in one safe command, use [`deploy/initialize-local-environment.ps1`](../../deploy/initialize-local-environment.ps1) as documented in the [operator guide](../operations/run-and-diagnose.md#initialize-every-local-service-in-one-command). The manual sequence below shows the microservices-only portion after the shared identity project is ready.

```powershell
function Set-LocalSecret {
    param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string]$Prompt)
    $secure = Read-Host $Prompt -AsSecureString
    $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { [Environment]::SetEnvironmentVariable($Name, [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer), 'Process') }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer); $secure.Dispose() }
}

$env:KEYCLOAK_ADMIN_USERNAME = 'admin'
Set-LocalSecret 'KEYCLOAK_ADMIN_PASSWORD' 'Enter a local-only Keycloak bootstrap password'
Set-LocalSecret 'KEYCLOAK_POSTGRES_PASSWORD' 'Enter the existing local Keycloak PostgreSQL password'
Set-LocalSecret 'KEYCLOAK_PROVISIONER_CLIENT_SECRET' 'Enter the stable provisioner secret from your local secret manager'
$env:KEYCLOAK_ALLOW_ADMIN_PASSWORD_GRANT = 'true' # Local first-bootstrap fallback only.
$env:KEYCLOAK_HOST_PORT = '8280'
$env:KEYCLOAK_POSTGRES_VOLUME_NAME = 'cleanarchitecture-microservices_keycloak_postgres'
Set-LocalSecret 'MICROSERVICES_POSTGRES_PASSWORD' 'Enter a local-only microservices PostgreSQL password'
Set-LocalSecret 'MICROSERVICES_RABBITMQ_PASSWORD' 'Enter a local-only RabbitMQ password'
$env:MICROSERVICES_RABBITMQ_PASSWORD_URIENCODED = [uri]::EscapeDataString($env:MICROSERVICES_RABBITMQ_PASSWORD)
Set-LocalSecret 'MICROSERVICES_HMAC_KEY' 'Enter the stable local microservices HMAC key'
docker volume inspect $env:KEYCLOAK_POSTGRES_VOLUME_NAME
docker compose -f compose.identity.yml up -d
.\deploy\keycloak\bootstrap-admin.ps1
Remove-Item Env:KEYCLOAK_ALLOW_ADMIN_PASSWORD_GRANT -ErrorAction SilentlyContinue
docker compose -f compose.microservices.yml up --build -d
```

If the volume does not exist, stop and confirm that this is a genuinely new local identity database before creating it; the detailed safe first-volume procedure is in [local development](local-development.md). When reusing a volume, enter the original Keycloak PostgreSQL password. Bootstrap environment values do not reset credentials already stored in the database.

Endpoints and local tools:

| Component | Local address | Use |
| --- | --- | --- |
| Keycloak | `http://localhost:8280` | PostgreSQL-backed `cleanarchitecture` realm provisioned by Admin REST; create a local test user. |
| Catalog API | `http://localhost:8081` | `GET/POST /api/catalog/products`; MongoDB is source of catalog documents. |
| Customer API | `http://localhost:8086` | Create/read customer profiles and notification consent. |
| Order API | `http://localhost:8082` | Set inventory, place/idempotently retry orders, request payment sessions, inspect status. |
| Payment API | `http://localhost:8083` | Internal HMAC API, signed webhook endpoints, local-only demo checkout pages. |
| Notification worker health | `http://localhost:8084/health/ready` | Console-only delivery in this profile; email/SMS addresses are masked in logs. |
| Analytics API | `http://localhost:8085` | `GET /api/analytics/daily-order-value`; MongoDB read projection. |
| Identity Admin API | `http://localhost:8087` | User, role, client-template, resource, scope, policy, and permission endpoints. |
| Identity Admin Portal | `http://localhost:5174` | Separate PKCE portal; sign in using a realm user granted the required `identity.*` role. |
| RabbitMQ management UI | `http://localhost:15673` | Inspect durable queues and dead-letter queues with local-only credentials. |
| Microservice HTTP requests | [`microservices/Microservices.http`](../../microservices/Microservices.http) | Catalog → inventory/order → Demo/Stripe/Razorpay session → payment status → analytics. |

The service containers set `Database__EnsureCreatedOnStartup=true` only in `Development` to create disposable local schemas. Production must use reviewed provider-specific migration jobs; do not set this option in a production service.

## Local authentication

The public Catalog and Order endpoints validate Keycloak-issued access tokens and enforce coarse OIDC scopes. Catalog product read/update additionally enforces Keycloak Authorization Services permissions through one explicitly selected mode: `TokenPermissions` (short-lived RPT, local verification) or `RemoteDecision` (UMA decision on each request, fail-closed). The default Compose mode is `TokenPermissions`; set `$env:CATALOG_AUTHORIZATION_MODE = 'RemoteDecision'` before Compose to compare the other mode. Create users and roles in the Admin Portal/API; policies bind `catalog-reader` to `read` and `catalog-editor` to `update`. The HTTP file has copy-ready requests and placeholders for user-supplied short-lived tokens. No default human credentials are seeded. Internal Order→Catalog/Payment calls use timestamped HMAC requests with a local-only shared secret; cloud deployments should use workload identity or a separately rotated service credential.

See the [repository stack and Keycloak learning guide](../knowledge-base/repository-stack-and-keycloak.md) for the distinction between OIDC scopes and Authorization Services scopes, the admin boundary, local images/libraries, and external learning resources. The monolith shares this realm but has separate `cleanarchitecture-monolith-ui` and `cleanarchitecture-monolith-api` clients; monolith routes continue to enforce their existing API scopes and do not claim Catalog Authorization Services enforcement.

## Checkout and gateway modes

The browser/order caller never sends the charge amount or notification contact/consent. `OrderService` retrieves the profile through `CustomerService` and versioned product documents from Catalog, checks stock, and creates snapshots in a single PostgreSQL transaction; only then does the signed Order→Payment request carry the persisted order total in integer minor units and customer-service-owned contact/consent.

- **Demo** is enabled only in Development, does not contact a payment provider, and has a local button to simulate a successful payment. It is for state-machine testing only.
- **Stripe** uses hosted Checkout Sessions and server-side `STRIPE_TEST_SECRET_KEY`/`STRIPE_TEST_WEBHOOK_SECRET` values. UPI is disabled unless an eligible test merchant explicitly enables it; only INR UPI is accepted.
- **Razorpay** uses hosted Payment Links and server-side test key/webhook secrets. UPI is requested via the provider flow only for INR and only when the merchant/account/device/region supports it.
- Webhooks must be forwarded to `http://localhost:8083/webhooks/stripe` or `/webhooks/razorpay`, verified over raw bytes, deduplicated and reconciled. A return URL is not proof of settlement.
- No real card number, CVV, UPI PIN, bank credentials, or live merchant key belongs in this demo.

## Build and tests

```powershell
dotnet restore microservices/CleanArchitecture.Microservices.slnx
dotnet build microservices/CleanArchitecture.Microservices.slnx --no-restore
dotnet test microservices/CleanArchitecture.Microservices.slnx --no-build
```

The included tests cover internal-service HMAC tampering and stale timestamps plus provider webhook signature tampering. Container integration tests for MongoDB/PostgreSQL/RabbitMQ and sandbox gateway contract tests remain required before production. Run provider tests only against disposable service instances.

With both the microservices stack and a monolith API profile running against the shared identity project, run `microservices/scripts/smoke-identity-admin.ps1` to exercise Admin API user/role lifecycle, verify the monolith PKCE client configuration, and prove that an Admin API-created user's short-lived token is accepted by the monolith. This smoke uses generated disposable users and an isolated direct-grant test client; the real monolith PKCE client remains direct-grant-disabled. It needs the local Keycloak bootstrap username/password in the shell.

## Stop and reset

```powershell
docker compose -f compose.microservices.yml down
```

This stops only the microservices project and leaves its named volumes and the shared identity project intact. Do not add `-v` unless intentionally deleting disposable microservices state. Stop the monolith before stopping identity; only then use `docker compose -f compose.identity.yml down` to stop Keycloak/PostgreSQL. The Keycloak data volume is external and is not deleted by that command. PostgreSQL's init SQL runs only on a fresh microservices data volume and creates the `payments` and `notifications` databases in addition to `orders`.

## Change map: where to make a change

- Product attributes/SKU/search/write policy → `CatalogService` document and API; update Mongo indexes, compatibility tests, and reindex/backfill plan.
- Stock/order/idempotency/quote snapshot → `OrderService` PostgreSQL model, transaction, API contract, migration and outbox; do not edit Catalog's database directly.
- Gateway methods, webhooks, refund/chargeback reconciliation → `PaymentService` gateway adapter/state machine/inbox/outbox and provider signature tests; never put API keys in the browser.
- Email/SMS template, consent, retry/DLQ/provider route → `NotificationService` event consumer and sender adapter; notification delivery must not block or undo checkout.
- Analytics query → `AnalyticsService` projection/read model and event pipeline; projections are rebuildable, not order authority.
- Shared event/request shape → `microservices/Contracts`; version the event contract and update producers, consumers, and compatibility tests together.
- Identity, endpoint, secrets, queue, database, network, scale, or region → `deploy/aws*`, `deploy/azure*`, and cloud guides; preserve the same business contracts and test failover/least privilege.

See [module/service boundary method](../architecture/module-and-service-boundaries.md), [payment and global resilience](../architecture/payments-notifications-global.md), and [domain data patterns](../knowledge-base/domain-data-patterns.md).