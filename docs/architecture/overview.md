# Architecture overview

## Scope and reference use case

This repository is a **modular monolith**: a single deployable API owns customer, catalog, and order workflows while Domain, Application, Infrastructure, and API boundaries stay explicit. The store/checkout example is informed by the public [eShopOnWeb reference application](https://github.com/NimblePros/eShopOnWeb), an ASP.NET Core catalog-and-ordering sample. This implementation deliberately stays smaller: no payments, shipping, tax calculation, promotions, or customer self-registration.

## C4 context

```mermaid
C4Context
  title Northstar Supply — system context
  Person(operator, "Store operator", "Signs in and maintains customers, products, and orders")
  System(store, "Northstar Supply", "ASP.NET Core API and React storefront")
  System_Ext(identity, "OIDC identity provider", "Keycloak locally; Cognito or Microsoft Entra in cloud")
  System_Ext(database, "Relational database", "One selected provider: PostgreSQL or SQL Server")
  Rel(operator, store, "Uses", "HTTPS / React SPA")
  Rel(store, identity, "Authorization Code + PKCE; validates JWTs", "OIDC / HTTPS")
  Rel(store, database, "Persists customers, products, order snapshots and stock", "EF Core provider")
```

## C4 container view

```mermaid
C4Container
  title Northstar Supply — deployable containers
  Person(operator, "Store operator")
  System_Boundary(app, "Northstar Supply deployment") {
    Container(spa, "Storefront", "React, TypeScript, MUI", "Responsive same-origin SPA; OIDC PKCE")
    Container(api, "API", "ASP.NET Core 10, MediatR", "HTTP contracts, scope authorization, use-case dispatch")
    ContainerDb(db, "Operational store", "PostgreSQL or SQL Server", "Customer, product, order, inventory reservation")
  }
  System_Ext(idp, "OIDC provider", "Keycloak / Cognito / Entra")
  Rel(operator, spa, "Uses", "HTTPS")
  Rel(spa, idp, "Signs in and obtains access token", "OIDC Authorization Code + PKCE")
  Rel(spa, api, "Calls /api with Bearer access token", "Same-origin HTTPS + JSON")
  Rel(api, idp, "Loads issuer metadata and signing keys")
  Rel(api, db, "Uses EF Core and provider-specific migrations")
```

## Component view

```mermaid
flowchart LR
  subgraph Api[CleanArchitecture API]
    C[Controllers and HTTP DTOs] --> M[MediatR commands and queries]
    M --> D[Domain aggregates and repository ports]
    D --> R[Infrastructure repositories]
    R --> EF[EF Core AppDbContext]
  end
  EF --> DB[(Selected relational database)]
  SPA[React storefront] -->|HTTPS JSON + access token| C
  IDP[OIDC issuer] -->|JWT signing keys, OAuth scopes| C
  MTR[One-time migration runner] -->|Provider-specific migration bundle| DB
```

### Boundary rules

- Domain contains business rules and repository contracts; it does not depend on ASP.NET Core, EF Core, or a cloud SDK.
- Application contains use cases/handlers and passes cancellation tokens to persistence ports.
- Infrastructure owns EF Core, SQL Server/Npgsql configuration, transaction operations, and independent migration assemblies.
- API owns HTTP contracts, authentication/scope policies, ProblemDetails, health endpoints, and runtime configuration.
- The React project is independently testable and uses only public runtime OIDC settings. Tokens are sent as Bearer headers; the API does not accept Domain entities as request bodies.
- Cloud-specific identity, secret, network, ingress, and managed-database wiring remains in `deploy/aws` and `deploy/azure`; the application reads the same configuration keys on either platform.

## Key use cases

| Actor | Goal | Main path | Observable result |
| --- | --- | --- | --- |
| Store operator | Maintain a customer | `POST /api/customers` | `201 Created`; validated customer contract and resource location |
| Store operator | Publish a product | `POST /api/products` | `201 Created`; unique SKU, positive price, nonnegative starting stock |
| Store operator | Place an order | `POST /api/orders` | `201 Created`; price/name snapshots, total, inventory reserved atomically |
| Store operator | Cancel an order | `POST /api/orders/{id}/cancel` | `204`; order transitions once and reserved stock is restored once |
| Store operator | Inspect a resource | `GET` customer/product/order route | DTO response, read-only database query, `404` when absent |

## Checkout sequence

```mermaid
sequenceDiagram
  actor Operator
  participant UI as React storefront
  participant IdP as OIDC provider
  participant API as ASP.NET Core API
  participant Handler as PlaceOrder handler
  participant Repo as OrderRepository
  participant DB as PostgreSQL or SQL Server
  Operator->>UI: Sign in
  UI->>IdP: Authorization Code + PKCE
  IdP-->>UI: Access token with orders.write scope
  Operator->>UI: Select customer and cart items
  UI->>API: POST /api/orders + Bearer token
  API->>IdP: Validate signature, issuer, audience
  API->>API: Require orders.write scope
  API->>Handler: Dispatch command + CancellationToken
  Handler->>Repo: PlaceOrderAsync(customer, lines, token)
  Repo->>DB: Begin transaction; verify customer and load products
  loop Each product, deterministic ID order
    Repo->>DB: Conditional decrement where available >= requested
  end
  Repo->>DB: Insert order and immutable price/name lines
  Repo->>DB: Commit
  DB-->>UI: 201 order snapshot and total
  Note over Repo,DB: Any missing item, stock conflict, or write failure rolls back every decrement and insert.
```

```mermaid
sequenceDiagram
    actor Operator
    participant UI as React storefront
    participant IdP as OIDC provider
    participant API as ASP.NET Core API
    participant Handler as PlaceOrder handler
    participant Repo as OrderRepository
    participant DB as PostgreSQL or SQL Server

    Operator->>UI: Sign in
    UI->>IdP: Authorization Code + PKCE
    IdP-->>UI: Access token with orders.write scope
    Operator->>UI: Select customer and cart items
    UI->>API: POST /api/orders + Bearer token
    API->>IdP: Validate signature, issuer, audience
    API->>API: Require orders.write scope
    API->>Handler: Dispatch command + CancellationToken
    Handler->>Repo: PlaceOrderAsync(customer, lines, token)
    Repo->>DB: Begin transaction, verify customer, and load products

    loop Each product (deterministic ID order)
        Repo->>DB: Conditional decrement (available at least requested)
    end

    alt All items in stock
        Repo->>DB: Insert order and immutable price/name lines
        Repo->>DB: Commit transaction
        DB-->>Repo: Transaction committed
        Repo-->>Handler: Return created order
        Handler-->>API: Return order result
        API-->>UI: 201 Created (order snapshot and total)
    else Missing item or insufficient stock
        Repo->>DB: Rollback transaction
        DB-->>Repo: All decrements reverted
        Repo-->>Handler: Throw StockConflictException
        Handler-->>API: Map to ProblemDetails
        API-->>UI: 409 Conflict (out-of-stock details)
    end

```

## Deployment and service boundaries

The current deployment packages React static assets and the API into one container image, served from one HTTPS origin. A separate one-shot migration command selects the provider-specific bundle before the API becomes healthy. This avoids browser CORS configuration and prevents application startup from mutating a production schema.

If the team later chooses microservices, use the separate `microservices/` reference solution: define service data ownership, event contracts, and consistency guarantees before splitting code. The key change is not the number of projects; it is replacing the single ACID order/inventory boundary with an explicit reservation/saga and projections. See [data-store tradeoffs](../data-store-tradeoffs.md) and the [order knowledge base](../knowledge-base/order-fulfillment.md).
