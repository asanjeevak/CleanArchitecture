# Repository Stack and Keycloak Control Plane: Beginner-to-Expert Guide

**Reviewed:** 2026-12-03  
**Purpose:** Explain the shared Keycloak administration/authorization model and map the images, direct libraries, and scripts that make up this repository. This is a learning guide, not a production deployment manual; use the [operations guide](../operations/run-and-diagnose.md) for executable run/diagnose procedures.

> “100% knowledge” cannot be promised: libraries, provider APIs, and security guidance evolve, and each deployment has its own threat model. This guide gives a source-linked learning path and shows how to verify the current repository state instead of asking the reader to trust an unverified claim.

## 1. Start with the repository map

There are two deliberately separate application shapes:

| Area | What it is | Main entry point |
| --- | --- | --- |
| Modular monolith | One ASP.NET Core API with inward-facing Domain, Application, and Infrastructure projects. SQL Server or PostgreSQL is selected per deployment. | `CleanArchitecture.slnx` |
| Microservices example | Six independently hosted .NET services with separate service-owned data, RabbitMQ events, and HTTP contracts. | `microservices/CleanArchitecture.Microservices.slnx` |
| Storefront | React/TypeScript browser application; it is not the new identity administration portal. | `frontend/` |
| Local identity | One Keycloak instance with dedicated PostgreSQL persistence, Admin REST bootstrap, and a shared local network. | `compose.identity.yml`, `deploy/keycloak/bootstrap-admin.ps1` |
| Infrastructure | Terraform examples for AWS/Azure foundations and global routing. | `deploy/` |

The monolith and microservices solution remain separate business deployments, but attach to the same local Keycloak realm using different OIDC clients/audiences. The monolith retains its existing scope enforcement; fine-grained Catalog policies apply only to CatalogService. For service-by-service business flows, see [Order Fulfillment](order-fulfillment.md), [the Catalog policy flow](../architecture/catalog-authorization-policy-flow.md), and [Getting started with microservices](../getting-started/microservices.md).

## 2. What the local control plane includes—and what it does not

The local control plane now includes the Admin API, independent portal, shared PostgreSQL-backed realm, idempotent REST bootstrap, and two explicit Catalog enforcement strategies. The source of default realm state is [`bootstrap-admin.ps1`](../../deploy/keycloak/bootstrap-admin.ps1); runtime state is persisted in Keycloak PostgreSQL. `realm.json` is not imported and is not the source of truth.

| Implemented/configured in the local reference | Important boundary |
| --- | --- |
| Separate public PKCE clients and API audiences for monolith, admin portal, and microservice/catalog consumers. | Public clients never hold a client secret; business roles are distinct from `identity.*` administrative roles. |
| `IdentityAdminService` and `identity-admin-portal` for typed user/role/client-template/Authorization Services operations. | API authorization is mandatory; the portal is never a privileged trust boundary. |
| Confidential `cleanarchitecture-provisioner` service account for Admin REST. | Its secret is server-side only; local `SecretStore:Provider=None` intentionally blocks confidential-client creation. |
| Catalog resource, `read`/`update`, role policies, and scope permissions. | `CatalogService` selects local permission-token or remote decision strategy at startup; policies do not affect monolith routes. |
| Shared Keycloak PostgreSQL volume and Admin REST bootstrap. | Runtime persistence and idempotency still need live verification after the latest Compose extraction because Docker was unavailable in the latest session. |

The earlier realm-import path produced warnings about built-in client scopes such as `profile` and `roles`; that path is no longer active. The current bootstrap explicitly maps scopes and roles through Admin REST, but live tokens must still be inspected after Docker is available. The provisioner role mapping is now an explicit reconciled set and includes `manage-authorization`; it still includes broad `manage-realm`/`manage-clients` rights and is **not** a production least-privilege result. Use Keycloak Fine-Grained Admin Permissions and prove cross-client/realm denial before shared or production deployment.

The local implementation is present, but not all acceptance outcomes are runtime-verified. Current Docker unavailability and remaining production gaps are listed in the [ADR risk review](../architecture/keycloak-admin-control-plane-adr.md) and [operator verification snapshot](../operations/run-and-diagnose.md).

## 3. Identity and authorization in plain language

### Authentication versus authorization

- **Authentication** answers “Who signed in?” Keycloak authenticates a person or client and issues tokens.
- **Authorization** answers “May this identity perform this action on this thing?” The API must enforce the answer. Hiding a button in React is only a usability choice, not security.
- An **access token** is a short-lived credential sent to an API. APIs validate its signature, issuer, audience, expiry, and required claims; they must not treat a decoded-but-unverified JWT as trusted.
- An **audience** identifies the API a token is meant for. An Admin API should reject a token intended only for the storefront/business API.

### Clients have different jobs

- `cleanarchitecture-monolith-ui` is the monolith's public browser client; it uses Authorization Code + PKCE `S256` and exact local redirects.
- `cleanarchitecture-monolith-api` is the monolith's audience marker.
- `cleanarchitecture-ui` / `cleanarchitecture-api` are separate microservice consumer/resource-server clients. The latter is confidential and owns the Catalog Authorization Services model.
- `cleanarchitecture-admin-ui` is the separate portal's public PKCE client; `cleanarchitecture-admin-api` is its audience marker.
- `cleanarchitecture-provisioner` is a confidential machine identity. Its secret is used only server-side for Keycloak Admin REST calls and must never be shipped in JavaScript, HTTP examples, realm files, logs, or API responses.

The operator's user token and the provisioner's machine token are not interchangeable. The API authorizes the signed-in operator's action first, then uses its separate service identity for the provider call. The browser never calls privileged Admin REST endpoints directly.

### Role and scope words can mean different things

- A **realm role** such as `catalog-editor` is a named capability assigned to a user or group. A role definition by itself grants nobody anything.
- An **OIDC/client scope** such as `catalog.write` is part of the authentication/token protocol: it can request or shape token claims. The existing APIs use these coarse scopes.
- An **Authorization Services scope** such as `update` names an action on a protected resource. It is evaluated as part of a permission decision. It is not the same object as the OIDC scope named `catalog.write`.

Keeping these names and meanings separate prevents an easy-to-miss mistake: receiving `catalog.write` does not automatically prove that a Keycloak Authorization Services permission for `catalog/products#update` was granted.

### Resource → scope → policy → permission

Use the analogy of a locked storage room:

| Keycloak term | Beginner analogy | Catalog example |
| --- | --- | --- |
| Resource server | The building that owns protected rooms | The existing `cleanarchitecture-api` client configured as a resource server |
| Resource | The room or record being protected | `catalog/products`, associated with `/api/catalog/products` paths |
| Authorization scope | The action allowed in that room | `read` or `update` |
| Policy | The rule about who qualifies | A role policy checks for `catalog-reader` or `catalog-editor` |
| Permission | The rule binding a resource/action to one or more policies | `catalog-read-permission` and `catalog-update-permission` |

The intended example is:

- `catalog-reader` → positive role policy → permission for `catalog/products#read`.
- `catalog-editor` → positive role policy → permission for `catalog/products#update`.
- A user with neither role should not receive these fine-grained permissions.

Authorization Services policies do not enforce themselves merely because they appear in the Keycloak console. The protected API must validate a permission-bearing token or ask Keycloak for a decision, then deny on missing permission or provider failure.

## 4. Environment initialization and persistence

The supported local route is `compose.identity.yml` → Keycloak PostgreSQL health → [`deploy/keycloak/bootstrap-admin.ps1`](../../deploy/keycloak/bootstrap-admin.ps1) via Admin REST → monolith/microservices Compose. The complete [local orchestrator](../../deploy/initialize-local-environment.ps1) automates that sequence, starts the selected monolith database and all microservice stores/services, then waits for readiness. It never removes volumes and only creates the external Keycloak volume after two explicit new-volume switches.

For a separately deployed Keycloak environment, [`deploy/keycloak/initialize-environment.ps1`](../../deploy/keycloak/initialize-environment.ps1) validates HTTPS outside loopback Development, exact callback/origin pairs, the externally advertised issuer, and required environment-injected credentials before invoking the same idempotent bootstrap. It supports `-WhatIf`; Production changes require `-ConfirmApply`. It initializes the realm only—it does not deploy cloud infrastructure, service workloads, or managed databases.

The bootstrap requires `KEYCLOAK_PROVISIONER_CLIENT_SECRET` to be injected from a protected secret source. It first requests a client-credentials token from an already-provisioned service account; on a new realm, it uses a protected short-lived `KEYCLOAK_BOOTSTRAP_ACCESS_TOKEN`. The legacy admin username/password grant is accepted only when `KEYCLOAK_ALLOW_ADMIN_PASSWORD_GRANT=true` is explicitly set for local Development; it is rejected in Staging/Production. It then reconciles the realm/clients/scopes/roles and ensures the catalog resource/policies/permissions. Client callbacks can be supplied as exact JSON string arrays for microservices, monolith, and admin portal clients; local defaults are loopback-only.

The script now performs exact-name read-back for Authorization Services resources before using their IDs and reconciles stale provisioner role/scope mappings. This is code-level intent, not live proof: Docker’s Linux engine was unavailable in the latest session, so run the bootstrap twice against the pinned `26.8.2` image and verify token claims/CRUD before relying on it.

The intended pattern is repeatable “ensure” logic, not a generic endpoint proxy. Never pass arbitrary URL paths from a caller to Keycloak. Never print tokens or secrets in diagnostics. The local Compose secret store is `None`, which deliberately blocks confidential client creation; a production managed secret-store adapter and fine-grained Keycloak admin permissions remain required.

### Admin bootstrap flow

```mermaid
sequenceDiagram
    participant O as Operator / protected deployment job
    participant B as bootstrap-admin.ps1
    participant K as Keycloak master/cleanarchitecture realms
    participant S as Provisioner service account
    O->>B: Provisioner secret + bootstrap token if first run
    B->>K: Client credentials (reruns); use bootstrap token if service account is not created yet
    K-->>B: Short-lived provisioner/bootstrap access token
    B->>K: Configure provisioner client and role mappings
    B->>K: Enable AuthZ and ensure catalog resources/policies
    K-->>B: Admin REST responses
    B->>S: Set stable client secret and reconcile minimal configured roles
```

The operator request path is separate from the caller's business authorization:

```mermaid
sequenceDiagram
    participant U as Administrator browser
    participant P as Identity Admin portal
    participant A as Identity Admin API
    participant K as Keycloak
    U->>K: OIDC Authorization Code + PKCE
    K-->>P: Admin-user access token for Admin API audience
    P->>A: Explicit user/role/policy operation with Bearer token
    A->>A: Validate issuer, signature, expiry, audience, and operation role
    A->>K: Server-side Admin REST call using provisioner identity
    K-->>A: Typed provider response
    A-->>P: Safe result; no service secret or admin token
```

The portal and API are implemented; live Keycloak-backed behavior still needs runtime verification against the pinned server.

## 5. Two Catalog enforcement modes

Both modes must evaluate the same `catalog/products` resource and `read`/`update` scopes. They are separate configuration choices, not a silent fallback chain.

### Mode A — signed permission token (RPT)

The user obtains a Requesting Party Token through Keycloak's UMA grant with the resource server audience and requested permission. `CatalogService` validates the token locally: issuer, signature/JWKS, expiry, audience, and the `authorization.permissions` entry containing the resource/scope. This avoids contacting Keycloak on every API request, but a policy change normally affects a caller only after a new RPT is obtained; short token lifetimes and revocation behavior must be explicit.

### Mode B — remote Keycloak decision

The API sends a Keycloak UMA authorization request for the caller, audience, resource, and action, asking for a decision rather than carrying a durable local permission claim. Denial, timeout, malformed response, and Keycloak outage all fail closed. This can make policy changes take effect sooner, but adds latency, request load, and Keycloak availability coupling. Set bounded timeouts, safe retry/rate limits, and measure before claiming capacity.

Both enforcement strategies are implemented and selected independently at service startup by `Authorization:EnforcementMode`. The current-session allow/deny smoke is not runtime-verified because Docker could not connect; see the dated [operator snapshot](../operations/run-and-diagnose.md).

## 6. Container images: repository references vs. the local machine

### Images referenced by repository configuration

| Image | Where it comes from | Purpose |
| --- | --- | --- |
| `quay.io/keycloak/keycloak:26.8.2` | `compose.identity.yml` | Local OIDC issuer backed by its dedicated PostgreSQL database. The realm is seeded through Admin REST, not imported; `start-dev` is not production configuration. |
| `postgres:17-alpine` | Identity, monolith, and microservices Compose files | Dedicated Keycloak persistence, selected monolith profile, and microservice-owned relational databases. |
| `mcr.microsoft.com/mssql/server:2022-latest` | Monolith Compose profile and GitHub Actions | SQL Server alternative and CI integration-test database. `2022-latest` is a moving tag. |
| `mongo:8.0` | Microservices Compose | Catalog documents and rebuildable analytics projections. |
| `rabbitmq:4.1-management` | Microservices Compose | Event broker plus the management UI/API used for local diagnosis. |
| `cleanarchitecture-api:dev` | Root Compose build target | Locally built monolith API image; it was not present in the Docker image snapshot below. |
| `cleanarchitecture-microservices-<service>:latest` | Microservices Compose build targets | Locally built Catalog, Customer, Order, Payment, Notification, Analytics, and Identity Admin API images. |
| `node:22-alpine` | Root `Dockerfile` build stage | Builds the React storefront assets. It is a build stage, not the ASP.NET runtime. |
| `mcr.microsoft.com/dotnet/sdk:10.0` | Both Dockerfiles' build stage | Restores and publishes .NET projects and bundles monolith migrations. |
| `mcr.microsoft.com/dotnet/aspnet:10.0` | Both Dockerfiles' final stage | Runs the published ASP.NET applications without shipping the SDK build toolchain. |

### Docker inventory observed on this machine

The `docker image ls` / `docker ps` inspection on 2026-12-02 was a historical snapshot before the current shared-identity Compose extraction: it showed six locally built core microservice images, `postgres:17-alpine`, `mongo:8.0`, `rabbitmq:4.1-management`, and `quay.io/keycloak/keycloak:26.8.2`. That run's ten Compose containers were six core services plus four dependencies. Docker was unavailable during the 2026-12-03 session, so this is not a current image/container inventory or a requirement for every developer.

The same Docker engine also showed:

| Container / image | Meaning | Is it defined by this repository? |
| --- | --- | --- |
| `kind-cloud-provider` / `docker/desktop-cloud-provider-kind:v0.6.0` | Docker Desktop-managed cloud-provider component for its local Kubernetes/Kind integration. | No. |
| `kind-registry-mirror` / `docker/desktop-containerd-registry-mirror:v0.0.4` | Docker Desktop-managed registry mirror support for local Kubernetes image pulls. | No. |
| `desktop-control-plane` / `kindest/node:v1.36.1` | Docker Desktop's local Kubernetes control-plane/node image based on the Kind node image. | No. |

These are platform-managed containers, not a hidden Identity Admin dependency. No `kind` commands, Kubernetes manifests, `Chart.yaml`, or Kustomize files were found in this repository; there is no Helm chart here today. Do not remove Docker Desktop's Kubernetes containers just because the store examples do not use them. Use the repository operations guide for safe storage diagnostics and avoid broad prune commands while containers or named volumes matter.

To inspect your own machine at any time:

```powershell
docker ps --format '{{.Names}} | {{.Image}} | {{.Status}}'
docker image ls --format '{{.Repository}}:{{.Tag}} | {{.ID}} | {{.Size}}'
docker compose -f compose.microservices.yml images
```

Image tags such as `latest`, `2022-latest`, `10.0`, and `22-alpine` are not immutable identifiers. Production deployment pipelines should review updates, scan images, and pin approved digests or otherwise enforce a tested version policy; local tags are not a production supply-chain strategy.

## 7. Direct application libraries and why they are here

The versions below come from the project manifests as reviewed on 2026-12-02. NuGet packages are direct references; transitive dependencies are not individually repeated here. `Directory.Build.props` enables package lock files and NuGet auditing. `frontend/package.json` and `identity-admin-portal/package.json` use semver ranges, while each `package-lock.json` is the exact npm dependency graph used by `npm ci`.

### .NET direct packages

| Package (declared version) | Role in this repository |
| --- | --- |
| `Microsoft.AspNetCore.Authentication.JwtBearer` `10.0.15` | Validates bearer JWTs for APIs using ASP.NET Core authentication middleware. |
| `Microsoft.AspNetCore.OpenApi` `10.0.15`; `Microsoft.OpenApi` `2.13.0` | OpenAPI document generation and OpenAPI contract types. |
| `MediatR` `15.0.0` | Dispatches monolith Application commands/queries to handlers (CQRS style). |
| `Microsoft.Extensions.DependencyInjection.Abstractions` `10.0.15` | Shared DI registration abstractions for application/infrastructure wiring. |
| `Microsoft.EntityFrameworkCore` `10.0.15` | ORM and unit-of-work for relational modules. |
| `Microsoft.EntityFrameworkCore.SqlServer` `10.0.15` | SQL Server EF Core provider. |
| `Npgsql.EntityFrameworkCore.PostgreSQL` `10.0.4` | PostgreSQL EF Core provider for monolith and microservice relational data. |
| `Microsoft.EntityFrameworkCore.Design` `10.0.15`; `Microsoft.EntityFrameworkCore.Tools` `10.0.15` | Design-time migration and EF tooling; marked private where included so tooling dependencies do not leak as normal consumer APIs. |
| `MongoDB.Driver` `3.14.1` | MongoDB document reads/writes for Catalog and Analytics. |
| `RabbitMQ.Client` `7.1.2` | AMQP client used by service publishers and consumers. |
| `Azure.Communication.Email` `1.1.0`; `Azure.Communication.Sms` `1.0.2`; `Azure.Identity` `1.17.1` | Azure notification provider adapters and Azure credential support. |
| `AWSSDK.SimpleEmailV2` `4.1.1`; `AWSSDK.SimpleNotificationService` `4.1.0.1` | AWS SES/SNS notification provider adapters. |
| `System.Security.Cryptography.Pkcs` `10.0.15` | Declared directly in the API/Infrastructure projects, but the repository source scan found no direct `SignedCms`/`EnvelopedCms` use; review whether this dependency is still needed. |
| `Microsoft.AspNetCore.Mvc.Testing` `10.0.15` | In-process ASP.NET Core host for API integration tests. |
| `Microsoft.NET.Test.Sdk` `17.14.1`; `xunit` `2.9.3`; `xunit.runner.visualstudio` `3.1.5`; `Moq` `4.20.72` | .NET test discovery/runner, test framework, Visual Studio adapter, and test doubles. |

The PaymentService currently implements provider HTTP calls in its own `PaymentGatewayClient`; no Stripe or Razorpay SDK package is declared directly in the project files. This means the team owns HTTP payload, idempotency, signature, and provider-version compatibility behavior and must contract-test it against provider documentation/sandbox. Do not infer provider correctness from the package list alone.

### Frontend direct npm dependencies

| Package | Role |
| --- | --- |
| `react` `^19.0.0`, `react-dom` `^19.0.0` | Component model and browser rendering. |
| `react-router-dom` `^7.0.0` | Client-side route composition/navigation. |
| `@mui/material` and `@mui/icons-material` `^7.0.0`; `@emotion/react` and `@emotion/styled` `^11.14.0` | Accessible Material UI components/icons and styling engine. |
| `@tanstack/react-query` `^5.0.0` | Server-state caching, request lifecycle, invalidation, and retries. |
| `oidc-client-ts` `^3.0.0`; `react-oidc-context` `^3.0.0` | OIDC protocol client and React context integration; the app uses PKCE, not a client secret. |
| `react-hook-form` `^7.0.0`; `@hookform/resolvers` `^5.0.0`; `zod` `^4.0.0` | Form state, schema resolver integration, and runtime validation. |
| `@eslint/js` `^10.0.1`; `eslint` `^10.16.0`; `eslint-plugin-react-hooks` `^7.1.1`; `eslint-plugin-react-refresh` `^0.4.0`; `globals` `^16.0.0` | Lint configuration and React/Vite-specific static checks. |
| `@testing-library/react` `^16.0.0`; `@testing-library/user-event` `^14.0.0`; `@testing-library/jest-dom` `^6.0.0`; `jsdom` `^26.0.0` | Browser-like component tests and accessible interaction assertions. |
| `typescript` `^5.8.0`; `typescript-eslint` `^8.0.0`; `@types/react` and `@types/react-dom` `^19.0.0` | Type checking and React TypeScript types. |
| `vite` `^8.4.0`; `@vitejs/plugin-react` `^6.3.0`; `vitest` `^5.1.2` | Development/build server, React transform plugin, and unit/component test runner. |

The frontend package script names and package ranges are in [`frontend/package.json`](../../frontend/package.json). The lock file selects exact package versions. The root Dockerfile currently runs `npm ci --no-audit --no-fund`; CI should separately run frontend lint/test/build and a dependency audit before treating frontend quality/security gates as complete.

The independent `identity-admin-portal` uses the same React/TypeScript/MUI, TanStack Query, OIDC PKCE, Vitest, Vite, and ESLint family, with its own lock file and Docker build. Its test/lint/build passed in the current session; the repository CI still needs to add this portal and the Admin API to its security/build gates.

### Infrastructure providers and CI actions

- Terraform requires `>= 1.6.0`. AWS configurations use `hashicorp/aws` `>= 5.0, < 6.0`; Azure uses `hashicorp/azurerm` `>= 4.0, < 5.0`, plus `hashicorp/azuread` `>= 3.0, < 4.0` and `hashicorp/random` `>= 3.6, < 4.0` where declared.
- The local .NET tool manifest pins `dotnet-ef` `10.0.15`; this CLI tool generates/applies EF migration artifacts and is not an API runtime dependency.
- `.github/workflows/ci.yml` uses `actions/checkout@v4`, `actions/setup-dotnet@v4`, GitHub CodeQL `@v4`, `actions/upload-artifact@v4`, `zaproxy/action-baseline@v0.15.0`, and `actions/dependency-review-action@v4`.
- The workflow currently runs .NET tests, a NuGet vulnerability query, CodeQL for C#, dependency review, and OWASP ZAP baseline DAST. ZAP is configured with `fail_action: false`; frontend npm checks/SCA and a blocking DAST policy are not evidenced by this workflow. Treat those as coverage gaps, not completed security gates.

## 8. Scripts and automation: what to run and what not to assume

| File / entry point | Purpose | Important caution |
| --- | --- | --- |
| [`deploy/initialize-local-environment.ps1`](../../deploy/initialize-local-environment.ps1) | Starts shared Keycloak/PostgreSQL, bootstraps the realm, selects a monolith provider, starts all microservices/data stores, and waits for health/readiness. | Local Compose only; preserves volumes, requires protected local secrets, and needs Docker runtime verification. It does not deploy cloud infrastructure. |
| [`deploy/keycloak/initialize-environment.ps1`](../../deploy/keycloak/initialize-environment.ps1) | Validates an existing Keycloak endpoint, issuer, HTTPS, exact frontend redirects/origins, and then invokes the shared bootstrap for a new environment. | Credentials must be injected from a protected secret source; the script does not provision AWS/Azure infrastructure or a production secret-store adapter. |
| [`deploy/keycloak/bootstrap-admin.ps1`](../../deploy/keycloak/bootstrap-admin.ps1) | Idempotent Admin REST realm/client/role/scope/authorization bootstrap and provisioner configuration. | Runtime idempotency is not verified in the latest session; service-account `manage-realm`/`manage-clients` grants remain too broad for production. |
| [`microservices/scripts/smoke-local.ps1`](../../microservices/scripts/smoke-local.ps1) | Disposable user/client, Catalog role allow/deny in the selected mode, then customer → catalog → order → Demo payment/refund → notification/analytics journey. | Uses a generated direct-grant test client, not the storefront or monolith PKCE client; the test identity/client are removed in `finally`. Runtime execution remains pending. |
| [`microservices/scripts/smoke-identity-admin.ps1`](../../microservices/scripts/smoke-identity-admin.ps1) | Admin API user/role/client/authorization flow and shared-realm token acceptance by the monolith. | Requires Keycloak, Admin API, and a monolith API profile; test-only password grant is isolated to a disposable client and must not be used by browser clients. |
| [`deploy/run-migrations.sh`](../../deploy/run-migrations.sh) | Selects the already-built SQL Server or PostgreSQL EF migration bundle using `Database__Provider`. | This is an explicit migration job entry point, not permission to migrate a production database during every API startup. Review/approve migration bundles separately. |
| [`microservices/dev/init-databases.sql`](../../microservices/dev/init-databases.sql) | Creates local Customer, Payment, and Notification databases when the PostgreSQL data volume is initialized for the first time. | Docker's Postgres entrypoint does not rerun this script on an existing initialized volume. |
| [`CleanArchitecture/CleanArchitecture.http`](../../CleanArchitecture/CleanArchitecture.http), [`microservices/Microservices.http`](../../microservices/Microservices.http) | Rider/HTTP-client request collections for manually exercising local API journeys. | These are interactive examples, not automated test suites; replace token placeholders with short-lived local tokens and never commit real tokens. |
| Root [`Dockerfile`](../../Dockerfile) | Multi-stage storefront build + monolith API publish + provider-specific migration bundle creation. | Build stages use SDKs; runtime image is smaller. Build-time placeholder connection strings are not live database credentials. |
| [`microservices/Dockerfile`](../../microservices/Dockerfile) | Parameterized build for one selected microservice and final ASP.NET runtime image. | Compose supplies the service project/DLL build arguments. |
| [`frontend/package.json`](../../frontend/package.json), [`identity-admin-portal/package.json`](../../identity-admin-portal/package.json) | Independent storefront/admin portal `npm run dev`, `build`, `lint`, `test`, and `preview` scripts. | Use `npm ci` in each project so its lock file is respected. |
| [`.github/workflows/ci.yml`](../../.github/workflows/ci.yml) | Hosted build/test, SQL Server CI service, dependency checks, CodeQL, DAST, and review action. | CI configuration itself must be maintained; don't infer checks absent from the workflow. |
| [`compose.identity.yml`](../../compose.identity.yml), [`compose.yml`](../../compose.yml), [`compose.microservices.yml`](../../compose.microservices.yml) | Separate identity, monolith, and microservices projects with a shared local network and persistent Keycloak volume. | Local development settings, loopback ports, and dev Keycloak are not production infrastructure. |

`microservices/Identity` remains the shared JWT configuration library; `microservices/IdentityAdminService` is a separate running API project and `identity-admin-portal` is its independent React portal. Keycloak uses its own external named PostgreSQL volume so normal project recreation preserves realm state. The local orchestrator starts all three application projects and their stores, but runtime state restoration, two-mode policy behavior, and health readiness still require Docker-backed verification.

### Inspect dependencies and scripts yourself

```powershell
dotnet list CleanArchitecture.slnx package --include-transitive
dotnet list microservices/CleanArchitecture.Microservices.slnx package --include-transitive
dotnet list CleanArchitecture.slnx package --vulnerable --include-transitive
Set-Location frontend
npm ls --depth=0
npm audit
```

These commands distinguish direct packages from transitive packages and reveal current advisories. Review lockfile changes in code review; do not suppress a vulnerability report just to make a build pass.

## 9. Security and reliability review checklist

Before a non-disposable environment uses this design, verify all of the following:

- [ ] Admin portal and Admin API are separate from the storefront and business APIs; API authorization enforces each user/role/policy mutation.
- [ ] The API validates issuer, signature, expiry, not-before, audience, and operation-specific role/scope. UI gating is only additional UX.
- [ ] Provisioner secret comes from a managed secret store, rotates under a documented procedure, and never appears in browser code, realm exports, logs, command output, or test reports.
- [ ] Use service-account client credentials for recurring bootstrap runs; allow password grant only as the explicit local Development first-run fallback, never in staging/production automation.
- [ ] Replace broad `manage-realm`/`manage-clients` permissions with explicitly reviewed, tested least-privilege access; assess Keycloak FGAP V2 and ensure legacy admin roles do not bypass the intended boundary.
- [ ] Prevent self-elevation, assigning prohibited admin roles, removing the last administrator, cross-realm access, and unsafe role/policy references.
- [ ] Enable and retain auditable administrative events; record actor, target identifier, operation, outcome, and correlation ID without credentials or unnecessary PII.
- [ ] Use HTTPS, exact production redirect origins, strong admin authentication/MFA, controlled network access, and a production database with backups/restore tests.
- [ ] Run the Admin REST bootstrap twice and inspect discovery/tokens for expected `aud`, `scope`, role, and Authorization Services permission claims; `realm.json` is not the active source of truth.
- [ ] Run both authorization modes' allow/deny, expiry/staleness, policy-change, timeout, and outage cases; outages fail closed.
- [ ] Pin/scan container images and dependencies, keep the frontend in CI, and publish measured latency/availability results before production claims.

## 10. Beginner-to-expert learning path

1. **Beginner — identity vocabulary:** learn realm, client, user, role, access token, audience, redirect URI, OIDC, OAuth 2.0, and PKCE. Draw which clients belong to monolith, microservices, and admin portal.
2. **Practitioner — inspect claims:** use a disposable local user, inspect a short-lived token locally without copying it into tickets/logs, and verify `iss`, `aud`, `exp`, `scope`, and role claims. Remember that decoding is not signature validation.
3. **Intermediate — model authorization:** use Keycloak's Authorization tab to trace `catalog/products` → `read`/`update` → role policy → permission, and use the built-in Evaluate view to reason about decisions.
4. **Advanced — protect the API:** compare the implemented `TokenPermissions` and `RemoteDecision` strategies, require API-side checks, write positive and negative integration tests, and inject timeout/outage behavior. Never make a client-side navigation guard the only control.
5. **Expert — operate safely:** threat-model privilege escalation, token replay/staleness, key rotation/JWKS caching, admin event retention, service-account scope, realm upgrades/import diffs, RPT revocation limits, and PDP latency/availability. Measure before choosing a system-wide default.

## 11. Public learning references

### Standards and official Keycloak docs

- [Keycloak Authorization Services Guide](https://www.keycloak.org/docs/latest/authorization_services/index.html) — resources, scopes, policies, permissions, UMA, RPTs, and evaluation.
- [Keycloak Admin REST API](https://www.keycloak.org/docs-api/latest/rest-api/index.html) — endpoint contracts; use typed calls, not a generic proxy.
- [Keycloak Server Administration Guide](https://www.keycloak.org/docs/latest/server_admin/index.html) — service accounts, role mappings, realm administration, and fine-grained permissions.
- [Keycloak authorization client guide](https://www.keycloak.org/securing-apps/authz-client) — resource registration and client-side authorization examples.
- [Keycloak Fine-Grained Admin Permissions V2 announcement](https://www.keycloak.org/2025/05/fgap-kc-26-2) — why delegated admin is preferable to broad `manage-*` roles.
- [Keycloak import/export guide](https://www.keycloak.org/server/importExport) — realm import/export behavior.
- [OAuth 2.0 Security Best Current Practice, RFC 9700](https://www.rfc-editor.org/rfc/rfc9700) and [PKCE, RFC 7636](https://www.rfc-editor.org/rfc/rfc7636).
- [UMA 2.0 core specification](https://docs.kantarainitiative.org/uma/rec-uma-core-v1_0_1.html) — background for permission tickets and Requesting Party Tokens.

### Videos (supplemental; confirm UI details against current docs)

- [Authorization simplified | Keycloak edition](https://www.youtube.com/watch?v=E5g50CVRGv8) — Farhad's 2025 community walkthrough of RBAC/ABAC/ReBAC, resources, decisions, and permissions.
- [Keycloak Admin REST API and Service Accounts (Automate Everything)](https://www.youtube.com/watch?v=SA6JOtLied4) — community terminal walkthrough against Keycloak 26.8.1, published 2026; the author discloses AI-generated voice narration, so treat it as a demo and verify every privilege against official docs.
- [Example: configure Keycloak fine-grained admin permissions](https://www.youtube.com/watch?v=ZrWH9nuumbg) — 2025 community demonstration; it explicitly uses a local/demo setup, so do not copy its grants into production.
- [Configure resources, roles, and policies for Keycloak + Spring Boot 3](https://www.youtube.com/watch?v=63ry59YT47o) — 2023 community walkthrough; useful for the concepts, but the Spring code and old UI steps are not directly reusable here.

### Source repositories and library documentation

- [Keycloak source](https://github.com/keycloak/keycloak) and [Keycloak quickstarts](https://github.com/keycloak/keycloak-quickstarts).
- [.NET / ASP.NET Core docs](https://learn.microsoft.com/dotnet/) and [ASP.NET Core source](https://github.com/dotnet/aspnetcore).
- [EF Core docs](https://learn.microsoft.com/ef/core/) and [EF Core source](https://github.com/dotnet/efcore); [Npgsql EF provider](https://www.npgsql.org/efcore/) / [source](https://github.com/npgsql/efcore.pg).
- [MongoDB .NET driver docs](https://www.mongodb.com/docs/drivers/csharp/current/) / [source](https://github.com/mongodb/mongo-csharp-driver); [RabbitMQ .NET client docs](https://www.rabbitmq.com/client-libraries/dotnet-api-guide) / [source](https://github.com/rabbitmq/rabbitmq-dotnet-client).
- [AWS SDK for .NET](https://docs.aws.amazon.com/sdk-for-net/) / [source](https://github.com/aws/aws-sdk-net); [Azure SDK for .NET](https://learn.microsoft.com/dotnet/azure/) / [source](https://github.com/Azure/azure-sdk-for-net).
- [React docs](https://react.dev/), [MUI docs](https://mui.com/), [TanStack Query docs](https://tanstack.com/query/latest), [oidc-client-ts source](https://github.com/authts/oidc-client-ts), [Vite docs](https://vite.dev/), and [Vitest docs](https://vitest.dev/).
- [Docker Compose docs](https://docs.docker.com/compose/), [Docker build best practices](https://docs.docker.com/build/building/best-practices/), and [Kind source/docs](https://github.com/kubernetes-sigs/kind). Kind is useful background for the Docker Desktop system containers seen on this machine, but it is not currently configured by this repository.
- [Terraform AWS provider](https://registry.terraform.io/providers/hashicorp/aws/latest/docs), [AzureRM provider](https://registry.terraform.io/providers/hashicorp/azurerm/latest/docs), and [AzureAD provider](https://registry.terraform.io/providers/hashicorp/azuread/latest/docs).

## 12. Source files to read next

1. [`compose.identity.yml`](../../compose.identity.yml) and [`deploy/keycloak/bootstrap-admin.ps1`](../../deploy/keycloak/bootstrap-admin.ps1) — persistent identity stack and supported Admin REST initialization.
2. [`deploy/keycloak/initialize-environment.ps1`](../../deploy/keycloak/initialize-environment.ps1) and [`deploy/initialize-local-environment.ps1`](../../deploy/initialize-local-environment.ps1) — new-realm and complete local-stack automation.
3. [`docs/architecture/identity-and-user-provisioning.md`](../architecture/identity-and-user-provisioning.md) — identity boundary and provider differences.
4. [`docs/operations/run-and-diagnose.md`](../operations/run-and-diagnose.md) — commands, persistent stop/reset, and diagnosis.
5. [`microservices/Identity/OidcJwtConfiguration.cs`](../../microservices/Identity/OidcJwtConfiguration.cs), [`microservices/IdentityAdminService/KeycloakAdminClient.cs`](../../microservices/IdentityAdminService/KeycloakAdminClient.cs) — JWT validation and typed Keycloak adapter boundaries.
6. [`microservices/CatalogService/CatalogAuthorization.cs`](../../microservices/CatalogService/CatalogAuthorization.cs) and [the policy flow guide](../architecture/catalog-authorization-policy-flow.md) — implemented strategies and their operational trade-offs.
