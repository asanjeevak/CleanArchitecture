# ADR 0003: Use OIDC authorization code with PKCE and provider-specific issuers

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

The React storefront is a browser-based public client and cannot protect a client secret. The API needs signed access tokens and endpoint-level permissions while local development must not depend on a cloud tenant.

## Decision

- The browser uses OIDC Authorization Code + PKCE (`S256`) with `react-oidc-context` / `oidc-client-ts`; it does not use implicit flow or a client secret.
- ASP.NET Core JwtBearer validates the configured HTTPS issuer, API audience, token signature/expiry, and `customers.read/write`, `catalog.read/write`, and `orders.read/write` scopes.
- Local Compose imports a Keycloak development realm. AWS IaC provisions a Cognito user pool/resource server/public app client and binds the API resource audience. Azure IaC provisions separate Entra API and SPA registrations with delegated scopes.
- Runtime config returns only public issuer, SPA client ID, audience, scopes, and optional resource value. Connection strings and provider credentials remain server-side.

## Consequences and tradeoffs

- **Benefit:** The API depends on the OIDC/JWT contract rather than a cloud SDK; providers can be replaced without changing Domain/Application.
- **Cost:** Each identity platform needs correct audience mapping, delegated-scope consent, redirect URI registration, and issuer metadata reachability. Provider claims can use prefixed scope names; policy normalization is deliberately limited to removing a URI prefix.
- **Local-only exception:** Compose sets `Authentication:AllowInsecureMetadata=true` because its API reaches Keycloak by the internal development HTTP endpoint. Production startup rejects that setting and requires an HTTPS authority, audience, and public client ID.
- **Boundary:** Access tokens are not accepted as identity proof by the UI; the API still validates every request. Authorization is enforced on the API, not only by hiding UI controls.