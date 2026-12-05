# ADR 0005: Serve the compiled storefront and API from one origin

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

The requested UI and API need to work in local Compose and on both cloud targets. Separate browser origins would require CORS policy, cookie/redirect coordination, and independently managed front-door routing.

## Decision

Keep React source/build/tests in `frontend/`, compile static assets in the multi-stage Docker build, and serve them from the API container when `wwwroot/index.html` exists. `/app-config.json` returns only public OIDC values at runtime. Development can run Vite on port 5173 with a proxy to the API on port 5000.

## Consequences and tradeoffs

- **Benefit:** One TLS origin for SPA/API, no production CORS surface, simpler Cognito/Entra callback setup, and runtime identity settings are not baked into JavaScript.
- **Cost:** UI and API image releases are coupled. The static asset CDN/cache and independent UI rollback optimizations are deferred.
- **Migration trigger:** If UI delivery frequency or global static asset traffic justifies separate hosting, publish the SPA to S3/CloudFront or Azure Static Web Apps/Front Door, configure strict CORS for explicit origins, and keep the same OIDC PKCE/audience model.