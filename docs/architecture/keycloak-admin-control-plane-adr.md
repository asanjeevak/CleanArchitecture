# ADR: Separate Keycloak identity administration control plane

- **Status:** Accepted for local reference implementation; production rollout is not approved.
- **Date:** 2026-12-03
- **Decision owners:** Application/security operators adopting this repository must approve production identity, availability, and least-privilege settings.

## Context

The storefront and business APIs need user authentication, but giving a browser or general business API Keycloak Admin REST credentials would let an ordinary application compromise identities and authorization configuration. The requested admin screens also need to change realm users, roles, clients, and Authorization Services policies in a way that changes access to a real endpoint—not just the appearance of a settings screen.

The existing monolith has API-side OIDC scope checks. The separate microservice solution has a representative `CatalogService` route where fine-grained resource permissions can be evaluated. AWS Cognito and Microsoft Entra remain distinct provider integrations; this ADR does not translate Keycloak policies into their APIs.

## Decision

Use a dedicated admin-only React portal and a dedicated .NET Identity Admin API. The browser authenticates with Authorization Code + PKCE and submits the user’s access token to the Admin API. The API validates its audience and operation-specific `identity.*` role, then invokes a typed Keycloak Admin REST adapter using a server-only service-account credential. Recurring bootstrap uses client credentials; a first-time deployment injects a short-lived bootstrap access token from an approved path. Password-grant bootstrap is permitted only as an explicit local Development fallback. Keycloak—not the portal, Admin API, or a hand-written SQL script—persists runtime realms, users, roles, clients, resources, scopes, policies, and permissions in its PostgreSQL database.

```mermaid
graph LR
  Operator[Operator browser] -->|OIDC PKCE| Portal[Identity Admin Portal]
  Portal -->|User access token| AdminAPI[Identity Admin API]
  AdminAPI -->|Typed, allowlisted commands| KC[Shared Keycloak]
  KC --> KCDB[(Keycloak-owned PostgreSQL)]
  Storefront[Monolith storefront] -->|PKCE token| Monolith[Monolith API]
  Business[Microservice caller] -->|Token or RPT| Catalog[CatalogService]
  Catalog -->|RemoteDecision only| KC
```

Local Compose runs Keycloak and its dedicated PostgreSQL in `compose.identity.yml`. The monolith and microservices are independent Compose projects attached to its `cleanarchitecture-identity` network. There must be exactly one Keycloak process connected to that database. The volume is external to preserve the database created by the former microservices Compose project; inspect its exact name and use its original PostgreSQL password before starting the migrated service.

The idempotent `deploy/keycloak/bootstrap-admin.ps1` is the desired default-model initializer. It uses supported Admin REST/CLI operations; application code must never query or modify Keycloak’s internal tables. `deploy/keycloak/realm.json` is not imported by the active profile and is not the runtime source of truth.

### Client and authority boundaries

| Purpose | Client | Trust boundary |
| --- | --- | --- |
| Monolith browser | `cleanarchitecture-monolith-ui` | Public, PKCE S256, exact loopback callback URLs, direct grants disabled. |
| Monolith API audience | `cleanarchitecture-monolith-api` | Token audience accepted by the monolith; does not receive Catalog Authorization Services policy enforcement. |
| Microservice browser/test clients | `cleanarchitecture-ui` and approved clients | Separate from the monolith’s audience/client settings. |
| Catalog resource server | `cleanarchitecture-api` | Confidential, non-interactive Authorization Services resource server; only Catalog routes currently enforce its fine-grained policy model. |
| Admin browser | `cleanarchitecture-admin-ui` | Separate public PKCE client, callback at loopback port `5174`. |
| Admin API audience | `cleanarchitecture-admin-api` | User token audience required by the Identity Admin API. |
| Keycloak provisioner | `cleanarchitecture-provisioner` | Server-only client-credentials secret; never exposed in portal bundles or API responses. |

User creation, role assignment, and policy mutation are distinct operations. A `catalog-editor` business role may satisfy a Catalog policy; it does not grant `identity.authorization.write`. Each Admin API endpoint authorizes its operation server-side. The initial Keycloak master administrator is an infrastructure bootstrap identity, not a portal account; operators must create a separate realm account and grant only the needed admin roles.

Client creation is constrained to explicit public-PKCE and confidential-service templates. The confidential secret is written directly to a configured server-side secret manager and is never returned. Local configuration uses `SecretStore:Provider=None`, so confidential-client creation must fail closed; this local profile cannot demonstrate a usable confidential client until a store is configured.

## Authorization choices for Catalog

Both implementations protect the same `catalog/products` resource with `read` and `update` scopes and role-based policies. A deployment selects exactly one at startup:

1. `TokenPermissions`: the caller obtains a permission-bearing RPT from Keycloak’s UMA grant. `CatalogService` validates issuer, signature, audience, expiry, and the exact `authorization.permissions` resource/scope locally. It avoids a Keycloak call on each request; changed policies affect new RPTs, not an already-issued token.
2. `RemoteDecision`: `CatalogService` sends the caller’s bearer token and resource/scope to the Keycloak token endpoint with `response_mode=decision` for each protected operation. It returns denial on timeout/provider error; this gives a fresher policy decision at the cost of Keycloak latency, load, and availability coupling.

The API uses a Strategy boundary (`ICatalogAuthorizationEvaluator`) and registers only the configured evaluator. It does not silently fall back between modes. The [Catalog policy flow](catalog-authorization-policy-flow.md) documents the example, request bodies, failure cases, and measurement questions. No performance winner is claimed without workload measurements.

## Alternatives considered

| Alternative | Reason not selected |
| --- | --- |
| Put Keycloak Admin REST credentials in the storefront or monolith API | A browser leak or general business-API compromise would expose realm administration; mixes user traffic and server-to-server identity authority. |
| Write realm/client/role/policy rows directly into Keycloak tables | Unsupported schema coupling can corrupt migrations and bypass Keycloak validation, cache invalidation, and audit events. |
| Treat a realm JSON import as the live source of truth | Runtime Admin Console/API changes persist in Keycloak PostgreSQL, not back to the file; importing can overwrite or conflict with evolving state. |
| Keep permissions UI-only or enforce only OIDC scopes | A hidden control is not authorization, and coarse scopes cannot demonstrate that the new resource policies affect a business endpoint. |
| Use one permission decision mode as universally best | Local RPTs trade freshness for latency/availability; remote decisions trade availability/latency for freshness. Workload, revocation, and failure objectives decide. |
| Unify Cognito, Entra, and Keycloak administration behind one pretend policy model | Their provisioning, authorization, tenant, and managed-identity models differ; use provider-specific adapters and explicit capability contracts. |

## Patterns present in source code

Patterns are used where they make a boundary explicit, not as a requirement to wrap every class:

- **Strategy:** `microservices/CatalogService/CatalogAuthorization.cs` defines `ICatalogAuthorizationEvaluator`, with separate token-permission and remote-decision evaluators. `CatalogService/Program.cs` selects one implementation from validated configuration.
- **Adapter:** `microservices/IdentityAdminService/KeycloakAdminClient.cs` implements the Admin API’s typed operations over Keycloak REST and maps provider responses to application-facing results. `PaymentGatewayClient` and gateway adapters provide a separate provider boundary.
- **CQRS / Mediator:** `CleanArchitecture.Application` separates commands and queries and dispatches handlers through MediatR; writes and reads have different intent and validation paths.
- **Repository / Dependency Inversion:** Domain repository ports are implemented in Infrastructure, keeping EF Core and provider choices outside the Domain.
- **Transactional Outbox / Inbox:** microservice Order/Payment persistence records durable events with state changes; consumers deduplicate before applying effects. This is a local transaction + asynchronous delivery pattern, not a distributed ACID transaction.

Do not introduce a generic repository over all stores, a generic Admin REST proxy, or a distributed saga solely to advertise a pattern. Patterns must preserve testability, transaction boundaries, least privilege, cancellation, and explicit failure semantics.

## Five highest-impact weaknesses and failure risks

| Priority | Weakness / assumption challenged | How it can fail | Current mitigation / required next action |
| --- | --- | --- | --- |
| 1 — critical production gate | The dedicated Keycloak provisioner still needs `manage-realm`, `manage-clients`, and `manage-authorization` roles for the requested functions. These are broad realm-wide privileges; API template validation does not constrain a compromised service account. | A compromised Admin API or leaked provisioner secret could change unrelated clients, realm roles, users, or authorization configuration. | Bootstrap now reconciles the provisioner to an explicit set and removes stale role/scope mappings, including adding the explicit view/manage authorization roles. Before production, enable and test Keycloak fine-grained admin permissions/permissions scoped to only the required client and operations, reduce the role set, isolate network access, and test cross-client/realm denial. |
| 2 — critical availability gap | `start-dev` plus a single local PostgreSQL container and volume is not globally available, multi-region, or production-ready. “Global” edge routing cannot make this identity database or an upstream payment provider highly available. | A single database, Keycloak process, region, or bad bootstrap/restore can block logins, admin operations, and remote authorization decisions. | This is explicitly a local reference. Production needs a supported HA topology, managed PostgreSQL, tested backups/restore, RTO/RPO, monitoring, traffic/failover design, and separate AWS/Entra provider decisions; none is deployed by this feature. |
| 3 — unverified integration | The live shared-volume migration, Admin REST bootstrap, OIDC discovery, and cross-stack smoke could not run because Docker’s Linux-engine pipe is unavailable in this session. Compose parsing and unit tests cannot prove the pinned Keycloak runtime behavior. | Wrong volume mapping/password, unsupported REST details, external issuer mismatch, or service DNS errors can break login after startup. | The operator guide labels this blocked and preserves the volume. Start Docker, inspect the existing volume, run bootstrap twice, then run `smoke-identity-admin.ps1` and both Catalog modes before marking these journeys verified. |
| 4 — incomplete secret-store capability | The local Admin API intentionally has `SecretStore:Provider=None`. The API refuses confidential-client creation; only metadata/public templates are usable locally. | Operators may expect a generated server-to-server secret to be retrievable or may attempt to return it once to the browser. | Fail closed and keep secrets out of responses. Production requires a real secret-store adapter, access policy, versioning/rotation, write/read health checks, compensation, audit redaction, and tests before enabling the template. |
| 5 — release evidence gap | The disposable runtime smoke scripts are not equivalent to a CI-managed Keycloak integration suite. CI and the sample run have not demonstrated provisioning security, realm upgrade/idempotency, every role/endpoint denial, stale token behavior, or both modes under provider faults. | A passing unit suite can miss Keycloak-version changes, role-grant regressions, authorization drift, or a permissive endpoint. | Add a pinned disposable-Keycloak CI profile with setup/teardown, policy-mutation allow/deny tests in both modes, least-privilege and self/last-admin cases, timeout/outage checks, and secret scanning; protect it with required review and non-bypassable gates. |

These are material risks, not caveats to hide. The repository is a local demonstration; do not claim production readiness, compliance, or measured global SLOs until the listed tests and operating controls have evidence.

## Public references

- [Keycloak Authorization Services guide](https://www.keycloak.org/docs/latest/authorization_services/) — resources, scopes, policies, permissions, UMA, and RPT concepts.
- [Keycloak Server Administration Guide](https://www.keycloak.org/docs/latest/server_admin/) and [Admin REST API reference](https://www.keycloak.org/docs-api/latest/rest-api/index.html) — supported realm administration and service accounts.
- [Keycloak source repository](https://github.com/keycloak/keycloak) — versioned implementation and issues; use docs for the deployed version.
- [RFC 9700: OAuth 2.0 Security Best Current Practice](https://www.rfc-editor.org/rfc/rfc9700) — current OAuth security recommendations.
- [RFC 8725: JSON Web Token Best Current Practices](https://www.rfc-editor.org/rfc/rfc8725) — issuer/audience/algorithm and token-validation pitfalls.
- [OWASP Authorization Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Authorization_Cheat_Sheet.html) and [Secrets Management Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Secrets_Management_Cheat_Sheet.html) — authorization and secret-handling review prompts.
- [Part 8.1: configure authorization within Keycloak (Quarkus application)](https://www.youtube.com/watch?v=KKmscDZySzo) — 2023 community video; its UI and Quarkus example are version/framework-specific.
- [Keycloak Tutorial for Beginners](https://www.youtube.com/watch?v=7Ict7nML-Yo) — 2025 community introduction to realms, users, clients, roles, scopes, and protocol mappers.