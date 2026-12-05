# Identity and user provisioning

## Current local arrangement

- `compose.identity.yml` runs the one shared Keycloak `26.8.2` instance against its own PostgreSQL database and persistent Docker volume. Both the monolith and microservices attach to the same `cleanarchitecture-identity` Docker network; do not start a second Keycloak process against that database.
- [`deploy/keycloak/bootstrap-admin.ps1`](../../deploy/keycloak/bootstrap-admin.ps1) is the default-model initializer and reconciliation source. It uses supported Keycloak Admin REST operations to create the realm, separate monolith/microservice/admin clients, roles, scopes, and catalog Authorization Services resources/policies/permissions. Runtime state belongs to Keycloak PostgreSQL; no application writes Keycloak internal tables.
- `deploy/keycloak/realm.json` is not imported by the active Compose stacks and is not the source of truth. Do not edit Keycloak internal database tables or expect runtime Admin Console changes to be exported back to that legacy file.
- The monolith storefront uses `cleanarchitecture-monolith-ui` (public Authorization Code + PKCE) and `cleanarchitecture-monolith-api` (audience). Microservice users use separate `cleanarchitecture-ui` / `cleanarchitecture-api` clients; the admin portal uses its own public PKCE client and audience. These client boundaries do not split the realm’s user directory.
- `identity-admin-portal` calls the separate `IdentityAdminService`; API policies enforce the `identity.*` role required for each operation. UI visibility is only a usability aid and is never the authorization boundary.
- `IdentityAdminService` exposes explicit user lifecycle, role assignment, restricted client-template, and Authorization Services operations. It never proxies arbitrary Admin REST calls or returns provisioning credentials. Credential reset uses Keycloak required actions/email only when SMTP is configured.
- The confidential provisioner credential is server-side only. In this local Compose profile the secret-store provider defaults to `None`, so creation of confidential service clients is intentionally denied; public PKCE templates remain available. Production requires a configured managed secret store before enabling confidential client creation.
- Bootstrap uses the provisioner client-credentials grant on reruns. First-time non-local setup needs a short-lived bootstrap access token from an approved operator/bootstrap path; the admin username/password grant is an explicit Development-only fallback and must not be used in staging or production automation.
- The bootstrap Keycloak administrator is not a portal account. A human realm user must be created and explicitly granted the narrow `identity.*` roles required for their admin tasks. No default portal username/password is seeded.
- No demo user is seeded. Create optional local test users through the Admin API/portal with only the required business roles; new accounts require `UPDATE_PASSWORD`. Password-setup email requires configured SMTP; without it, an operator can use Keycloak Admin Console to set a temporary local-only password and require a change at sign-in. Keep credentials out of files/logs and disable or remove disposable users after testing.

## Is there a user creation/admin API in this code?

**Yes, for Keycloak in the local control-plane implementation.** The flow is `admin browser → PKCE portal → user access token → Identity Admin API authorization → typed Keycloak Admin REST adapter → Keycloak PostgreSQL`. The portal never talks directly to Keycloak Admin REST or to its database. The API requires the corresponding `identity.users.*`, `identity.roles.*`, `identity.clients.*`, or `identity.authorization.*` permission; requests without the role receive a denial even if a portal screen is manually opened.

User creation and role assignment are separate explicit operations. Authorization Services policies bind business roles (for example `catalog-reader` and `catalog-editor`) to resource scopes; they do not grant administrative API privileges. Client creation is restricted to public PKCE and confidential-service templates; arbitrary Keycloak settings are not accepted. The service-account secret is never returned to the portal and confidential creation fails closed when no server-side secret store is configured.

This control plane administers Keycloak only; it does not provision AWS Cognito or Microsoft Entra. Customer contact records in business databases remain separate from identity credentials, so deleting/updating a customer does not automatically delete an IdP account.

## Production provisioning choices

Select and document one owner/workflow with product/security/tenant administrators:

| Need | Preferred approach | Tradeoff / control |
| --- | --- | --- |
| Employees/store operators | Enterprise directory federation (Entra, corporate IdP) or governed SCIM provisioning | Central lifecycle/MFA is strong; group-to-application-scope mapping and deprovision latency must be tested. |
| Consumer/self-service signup | Keycloak registration flow, Cognito self-registration, or Entra External ID if approved | Requires verified email/phone, abuse controls, recovery/MFA policy, terms/consent, and support workflow. Do not silently grant privileged scopes to new accounts. |
| Invited customers/operators | An explicit invite workflow that records inviter, tenant, expiry, intended roles, and acceptance | Adds invite state, token replay/expiry, deactivation, audit, and email delivery requirements. |
| Back-office create/update/deactivate | Separate Identity Administration service/job using the provider Admin API/Graph API/SCIM with least privilege | Keep service credentials out of the main API and browser; require privileged authorization, audit, approval for sensitive role changes, rate limits, and reconciliation. |
| AWS local user pool account operations | Cognito admin APIs such as `AdminCreateUser`/`AdminDisableUser` through a dedicated role | Restrict IAM to a specific user pool and actions; MFA/recovery and custom claims/scopes need separate design. |
| Azure directory users/groups | Entra admin center, governed access packages/SCIM, or a separately approved Microsoft Graph provisioning worker | Graph application permissions are powerful; use workload identity, least privilege, admin consent, audit, and tenant policy. |

For Keycloak Admin REST, create a confidential service account only for the dedicated provisioning component, grant the smallest realm/client management roles possible, rotate credentials, protect it with network policy, and audit every action. Never forward a browser access token to Keycloak Admin REST, store the realm bootstrap password in a general API setting, or expose arbitrary “create user with roles” endpoints. The exact current service-account role scope should be reviewed before production; the local model is not a production security certification.

## Scope and account lifecycle

- API scopes (`customers.read/write`, `catalog.read/write`, `orders.read/write`) are coarse OIDC grants, not user profile attributes. The monolith enforces these scopes. `CatalogService` additionally enforces the `catalog/products` Authorization Services resource with `read` and `update` scopes.
- Catalog enforcement has two mutually exclusive configurations: `TokenPermissions` validates a signed, audience-checked, short-lived RPT locally (lower request latency, policy changes apply after token refresh); `RemoteDecision` calls Keycloak for each decision and fails closed on denial, timeout, or provider error (fresher decisions, but Keycloak becomes a request-path dependency). Never mix or silently fall back between modes.
- For multi-tenant use, add tenant identity to trusted token claims, enforce ownership in every query/write, include tenant in unique indexes/idempotency keys, and test cross-tenant access denial before enabling tenants.
- Define account creation, email/phone verification, MFA, password reset/recovery, invitation acceptance, role changes, suspension, deprovisioning, refresh-token revocation, audit retention, and support escalation.
- Deprovisioning must stop active tokens according to an approved revocation/expiry policy and remove/revoke downstream permissions; it must not delete financial/order audit data without a retention decision.
- Never log passwords, admin tokens, access/refresh tokens, secret answers, or full PII. Use synthetic identities in automated tests.

## Boundaries and operational limitations

- The monolith retains API-side OIDC scope checks; catalog Authorization Services policies are not applied to monolith routes because those routes do not implement that fine-grained resource/scope check.
- This local Keycloak uses `start-dev`, loopback HTTP, and a single PostgreSQL instance; it is not a globally available production identity deployment. Production needs HTTPS, HA Keycloak, managed PostgreSQL/backups, secret management, network policy, audit retention, monitoring, recovery drills, and tested RTO/RPO.
- Switching the monolith to the shared realm does not automatically migrate users from the former realm-import profile. Back up and review old identity data separately; do not delete any old container or volume until a migration is approved and verified.
- Cognito and Entra remain distinct provider integrations. Their user lifecycle and authorization models need separate provider-specific adapters and approval; this Keycloak Admin API makes no claim to provision them.

Define the business owner and authorization model before extending the admin plane to new services. Add explicit commands, least-privilege role policies, audit, idempotency, rate limits, approval for sensitive changes, reconciliation, and contract/security tests. Keep identity-provider credentials out of Domain/Application and keep normal authentication validation in each API.