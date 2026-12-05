# Catalog authorization policy flow: from role to API decision

## Example and boundaries

The representative protected business use case is deliberately small:

- A user with the existing business role `catalog-reader` may read product descriptions.
- A user with the existing business role `catalog-editor` may update catalog products.
- A user who has an OIDC `catalog.read` scope but neither matching business role is denied by the fine-grained Catalog policy.
- These Catalog policies do not grant rights to the Identity Admin API. The monolith continues to enforce its existing OIDC scopes and does not claim fine-grained Catalog policy enforcement.

The model resides in the `cleanarchitecture-api` Authorization Services resource server in Keycloak PostgreSQL:

| Object | Example | Meaning |
| --- | --- | --- |
| Resource | `catalog/products` | Protected Catalog product collection/route. |
| Resource scopes | `read`, `update` | Actions on that resource; distinct from OIDC client scopes named `catalog.read`/`catalog.write`. |
| Realm roles | `catalog-reader`, `catalog-editor` | Business capabilities assigned to users by an authorized admin. |
| Role policies | `catalog-reader-policy`, `catalog-editor-policy` | Conditions that match those roles. |
| Scope permissions | `catalog-read-permission`, `catalog-update-permission` | Bind resource scope to its corresponding role policy. |

The idempotent default model is created or reconciled by [`deploy/keycloak/bootstrap-admin.ps1`](../../deploy/keycloak/bootstrap-admin.ps1) via Admin REST. The Admin Portal/API can manage runtime state through explicit typed operations. There is no direct SQL, realm JSON import, or generic REST proxy.

```mermaid
flowchart LR
  User[Keycloak user] --> Role[Realm role: catalog-editor]
  Role --> Policy[Role policy: catalog-editor-policy]
  Policy --> Permission[Permission: catalog-update-permission]
  Permission --> ResourceScope[Resource catalog/products + update]
  ResourceScope --> PEP[CatalogService policy enforcement point]
```

## Shared setup flow

```mermaid
sequenceDiagram
  participant Op as Authorized operator
  participant Portal as Identity Admin Portal
  participant API as Identity Admin API
  participant KC as Keycloak Admin REST / Authorization Services
  participant DB as Keycloak PostgreSQL
  Op->>Portal: Sign in with OIDC Authorization Code + PKCE
  Portal->>API: Typed request + operator access token
  API->>API: Validate Admin API audience and operation identity.* role
  API->>KC: Narrow Admin REST command (no arbitrary URL)
  KC->>DB: Persist user, role, resource, scope, policy, or permission
  KC-->>API: Provider result
  API-->>Portal: Safe metadata / validation error / permission denial
```

The user's authorization path is separate from the provisioner's Admin REST credential. For example, the operator assigns `catalog-editor` to a user; a Catalog policy references that role. The API subsequently evaluates the user's permission, not the operator's token or the hidden state of a screen.

Copy-ready user/role/client/resource/scope/policy/permission examples are in [`microservices/Microservices.http`](../../microservices/Microservices.http). They intentionally contain no credentials or bearer tokens—fill short-lived values locally, do not commit them.

## Mode A — `TokenPermissions` (permission-bearing RPT)

The caller first authenticates using its approved OIDC flow and obtains a normal access token. It requests a Keycloak UMA permission-bearing token (RPT) for a specific resource/scope, such as `catalog/products#read`. The resulting signed JWT contains an `authorization.permissions` claim. `CatalogService` validates its signature, issuer, expected audience, and normal lifetime, then requires the exact resource name and scope before executing the endpoint.

```mermaid
sequenceDiagram
  participant C as Business client
  participant KC as Keycloak
  participant API as CatalogService
  C->>KC: OIDC login (PKCE) / normal access token
  C->>KC: UMA ticket grant using the scoped access token: audience cleanarchitecture-api; permission catalog/products#read
  KC->>KC: Evaluate catalog-reader-policy and catalog-read-permission
  KC-->>C: Signed RPT with authorization.permissions
  C->>API: GET /api/catalog/products with RPT
  API->>API: Validate issuer/signature/audience/expiry and exact RPT permission
  API-->>C: Allow or deny
```

**Benefits:** no Keycloak network request on each protected Catalog operation; predictable local decision work; an outage at Keycloak does not interrupt an already-valid RPT for its remaining lifetime.

**Costs and limits:** policy changes only affect newly issued tokens; access may persist until the old RPT expires. Keep token lifetime bounded to the use case, request only needed permissions, never trust an unsigned/incorrect-audience permission claim, and decide how refresh/logout/revocation works. An ordinary access token without a granted `authorization.permissions` entry is denied.

## Mode B — `RemoteDecision` (UMA central decision)

The caller presents its validated access token to CatalogService. For each protected operation, the API requests a yes/no UMA decision from Keycloak for the current subject, `catalog/products`, and the required scope. It allows only an explicit positive decision. Denial, malformed result, timeout, provider exception, or cancellation never becomes an allow.

```mermaid
sequenceDiagram
  participant C as Business client
  participant API as CatalogService
  participant KC as Keycloak token endpoint / PDP
  C->>API: GET or update request + bearer access token
  API->>API: Validate access token and coarse API scope
  API->>KC: UMA decision grant for catalog/products + required scope
  KC->>KC: Evaluate current role policy and scope permission
  KC-->>API: result=true or result=false
  API-->>C: Execute only on explicit result=true; otherwise deny
```

**Benefits:** policy edits can affect the next decision without waiting for a client to obtain a new RPT; decisions can be centrally observed.

**Costs and limits:** adds an identity-provider call and latency to each protected request, increases Keycloak load, creates request-path availability coupling, and can create a retry storm if not bounded. This implementation uses a strict timeout and concurrency limit; operators must instrument latency/error/denial rates and prove capacity under expected peak/failure traffic. It fails closed and does not fall back to local permissions.

## Selecting and testing the mode

`compose.microservices.yml` selects one mode at startup:

- Default: `CATALOG_AUTHORIZATION_MODE=TokenPermissions`.
- Alternate: set `$env:CATALOG_AUTHORIZATION_MODE = 'RemoteDecision'` in the same PowerShell session before `docker compose -f compose.microservices.yml up --build -d`.
- Do not change the mode while the old Catalog container is still serving traffic; recreate that service so its startup dependency-injection registration reflects the chosen strategy.

`CatalogService` uses the Strategy pattern through `ICatalogAuthorizationEvaluator`; exactly one evaluator is registered from validated configuration. The API has no request-time mode switch and no permissive fallback. Local Compose is a learning profile, not a measured performance result.

Test each mode independently with a disposable user that has both Catalog roles and one without either role. Verify:

| Case | Expected result |
| --- | --- |
| Reader role + read request | Allow. |
| Reader role + update request | Deny. |
| Editor role + update request | Allow. |
| No reader/editor role, even with coarse OIDC scope | Deny. |
| Wrong issuer/audience, expired token, missing/malformed permission | Deny before executing protected work. |
| Policy changed | `TokenPermissions`: an old RPT may remain effective until expiry; a fresh RPT reflects the new policy. `RemoteDecision`: next successful remote decision reflects current policy. |
| Keycloak timeout/outage | `RemoteDecision` denies; no fallback. A still-valid RPT can continue in token mode until its expiry. |

The scripts `microservices/scripts/smoke-local.ps1` and `microservices/scripts/smoke-identity-admin.ps1` generate disposable identities and exercise the relevant local journeys. Both still require runtime execution against the pinned Keycloak image; script parsing and unit tests alone do not prove the integration. See the [operator guide](../operations/run-and-diagnose.md) for exact commands and current verification state.

## Important distinction: OIDC scopes vs Authorization Services scopes

`catalog.read` and `catalog.write` are OIDC client scopes requested on the user's ordinary access token; the client needs the relevant coarse scope before asking Keycloak for an RPT. The UMA-issued RPT carries the Authorization Services grant and may not preserve the original OIDC `scope` claim, so `TokenPermissions` validates the signed RPT's exact resource/scope permission and does not require the coarse scope to be repeated in that RPT. In `RemoteDecision`, the API receives the ordinary access token, requires the matching coarse OIDC scope, and then asks Keycloak for the fine-grained decision. Both modes require a valid issuer/audience/lifetime and an explicit allow; neither a role name in the UI nor an OIDC scope alone proves the fine-grained decision.

## Measurement and next production controls

Before choosing a production mode, measure representative sustained and peak request rate, p50/p95/p99 added decision latency, Keycloak saturation/connection limits, token issuance rate, cache behavior, and error behavior under Keycloak degradation. Define an explicit max acceptable policy staleness and access-revocation objective. If remote decisions are used, define bulkhead/circuit-breaker and overload behavior without converting provider failures to allow; if RPTs are used, set a documented short lifetime and account for revocation latency. Do not claim a winner until those measurements exist.

## Public learning references

- [Keycloak Authorization Services](https://www.keycloak.org/docs/latest/authorization_services/) and [Server Administration Guide](https://www.keycloak.org/docs/latest/server_admin/).
- [Keycloak Admin REST reference](https://www.keycloak.org/docs-api/latest/rest-api/index.html) and [Keycloak source](https://github.com/keycloak/keycloak).
- [RFC 9700 OAuth 2.0 Security BCP](https://www.rfc-editor.org/rfc/rfc9700) and [RFC 8725 JWT Best Current Practices](https://www.rfc-editor.org/rfc/rfc8725).
- [OWASP Authorization Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Authorization_Cheat_Sheet.html).
- Community video introductions: [Keycloak Authorization Services](https://www.youtube.com/watch?v=KKmscDZySzo) and [Keycloak fundamentals](https://www.youtube.com/watch?v=7Ict7nML-Yo). Use these for concepts only; UI steps may differ by Keycloak version.