# Knowledge base: customer, catalog, and order fulfillment

## Use case and boundaries

This example follows the catalog/checkout shape of the public [eShopOnWeb reference application](https://github.com/NimblePros/eShopOnWeb), adapted to exercise a clean-layered ASP.NET API and React storefront. A store operator signs in, maintains customers and products, places an order for one customer, and may cancel a placed order. It is intentionally not a production e-commerce platform: payments, tax, shipping, coupons, returns, customer self-service, and fulfillment events are out of scope.

The core business invariant is: **a successful order has a known customer, distinct products, immutable purchase-price/name snapshots, and reserved stock; if any stock reservation or insert fails, neither the order nor any stock decrement remains committed.**

## User journey

1. The operator signs in with OIDC Authorization Code + PKCE.
2. They add a customer or select an existing one.
3. They create products with a unique SKU, positive price, and starting stock.
4. They build a cart; client-side checks improve feedback but are not trusted as inventory authority.
5. They submit one customer ID and 1–50 distinct product/quantity lines.
6. The API validates the access token and `orders.write` scope, begins a transaction, validates customer/products, conditionally reserves stock, writes the order and line snapshots, and commits.
7. The API responds with `201 Created`, a resource location, order lines, total, status, and timestamp.
8. A placed order can be cancelled once. Cancellation changes state and restores every line quantity atomically; repeating cancellation returns `409` and does not restock again.

## Rules and rationale

| Rule | Enforcement | Why |
| --- | --- | --- |
| API accepts contracts, not Domain entities | `CustomerRequest`, `ProductRequest`, `OrderRequest` | HTTP representation changes should not leak into persistence/domain internals. |
| Validate bounded input before persistence | Data annotations, Zod UI schemas, Domain validation | Browser validation is convenience; server/domain checks protect every caller. Database lengths/checks protect direct writes too. |
| Order requires a customer and 1–50 distinct product IDs | Application port/repository validation and `OrderEntity.Place` | A duplicate line can make stock and pricing ambiguous; aggregate intent is explicit. |
| Quantity is 1–1,000 per line; price is positive and bounded to 2 decimals | API contract and domain constructor | Bounds prevent invalid money/quantity inputs and keep line totals within the supported decimal domain. |
| Persist product name/price on each order line | `OrderItemEntity` snapshot | Future catalog edits must not rewrite what the customer bought or historical totals. |
| Decrement only if stock is still sufficient | `UPDATE Products SET AvailableQuantity = AvailableQuantity - @q WHERE Id = @id AND AvailableQuantity >= @q` | Concurrent requests serialize at the database row and the losing update affects zero rows. No read-then-write race and no provider-specific `rowversion` requirement. |
| Reserve stock and add order in one relational transaction | `OrderRepository.PlaceOrderAsync` | A conflict or failed insert rolls back every prior line reservation. Products are updated in deterministic ID order to reduce multi-item deadlocks. |
| Cancel only from `Placed` | Conditional state update and Domain rule | The database transition and the stock restoration are one transaction; concurrent/repeated cancels cannot duplicate inventory. |
| Do not delete a customer with order history | Repository check plus restrictive FK | Preserves order references/history. Return `409` rather than silently cascading financial records. |
| Read queries are no-tracking and every async call accepts a token | Infrastructure repositories | Reduces change-tracker work and makes request cancellation propagate to database work. |
| Only the API authorizes access | JWT issuer/audience/signature validation and scope policy | UI visibility is not an authorization boundary; callers can invoke HTTP directly. |

## End-to-end request map

`POST /api/orders`

1. `OrdersController` binds an `OrderRequest`, converts it to the Application command, and passes `CancellationToken` to MediatR.
2. `PlaceOrderCommandHandler` delegates to the Domain `IOrderRepository` port; it does not know EF Core or SQL.
3. `OrderRepository` validates the request, opens a transaction, checks customer existence, reads the requested products, and captures their current name and price into order-line snapshots.
4. It runs conditional stock updates in deterministic product-ID order. A zero affected-row count means stock was depleted or changed; it raises a domain conflict before writing the order.
5. EF inserts the order and lines, then commits. Any exception disposes/rolls back the transaction.
6. `DomainExceptionHandler` maps expected domain validation/not-found/conflict errors to `400`/`404`/`409` ProblemDetails. It does not expose database exception messages.
7. The controller maps the Domain aggregate to an API response DTO and returns `201`.

`POST /api/orders/{id}/cancel` loads the tracked order and lines, runs the Domain state transition, conditionally updates the database state from `Placed` to `Cancelled`, restores each product quantity using a bounded atomic update, and commits. Any missing product or update failure rolls the entire transaction back.

## Alternatives and tradeoffs

- **Reserve in memory, then save:** rejected because concurrent requests can both see the same stock and oversell.
- **Use an EF concurrency token:** SQL Server `rowversion` is useful but provider-specific; PostgreSQL uses different mechanisms. Conditional updates express the stock invariant portably and work for both configured providers.
- **Use a distributed lock:** rejected because the relational database already owns authoritative stock and conditional writes provide the needed serialization without another service.
- **Use a document database for the current order write:** rejected because the order touches customer/product references and stock atomically. A document database cannot transparently replace the relational transaction/constraints.
- **Use an event/saga immediately:** rejected in the monolith because one ACID transaction is simpler. Required if order/inventory/catalog are split into independent services.
- **Store a price in the browser/cart:** rejected; client totals are display-only and can be altered. The order total is calculated from persisted server-side snapshots.
- **Apply EF migrations at API startup:** rejected; deployments run a reviewed provider-specific migration bundle as a one-shot step.

## Provider behavior and testing

- `Database:Provider=SqlServer` selects EF Core SQL Server and the SQL Server migration history.
- `Database:Provider=PostgreSql` selects Npgsql and the `CleanArchitecture.Infrastructure.PostgreSql` migration assembly.
- These are alternative deployment modes, not a simultaneous two-store polyglot implementation. Provider-specific SQL, migrations, uniqueness codes, and operational settings stay in Infrastructure/deployment boundaries.
- Unit tests cover aggregate snapshots, duplicates, cancellation state, stock reservation, and currency arithmetic.
- The SQL Server/PostgreSQL HTTP integration test creates a disposable database, applies migrations, creates a customer/product through HTTP, races two checkouts against stock 3 for quantity 2, expects one `201` and one `409`, verifies stock 1, cancels the winner, then verifies stock 3 and repeated cancellation conflict.
- Integration tests require `DATABASE_PROVIDER` and `DATABASE_TEST_CONNECTION`; CI supplies disposable SQL Server and PostgreSQL services. No test points at a developer or production database.

## Moving this workflow to AWS or Azure

Keep the Domain/Application request shape, API DTOs, policies, and repository port. Replace configuration and platform resources at the edges:

| Concern | AWS | Azure |
| --- | --- | --- |
| API hosting | ECS Fargate service behind an HTTPS ALB | Azure Container Apps with external HTTPS ingress |
| Database | Existing private RDS/Aurora PostgreSQL or RDS SQL Server; set matching `Database:Provider`, port, and secret connection string | Existing private Azure Database for PostgreSQL or Azure SQL; set matching provider and Key Vault connection-string secret |
| Secrets | Secrets Manager value is exposed only to ECS tasks through task execution role | Container App/Job managed identity reads a Key Vault secret reference |
| Identity | Cognito user pool + public SPA client + resource server; request resource binding for API audience | Microsoft Entra API registration + delegated scopes + public SPA registration |
| Schema changes | Run `/app/run-migrations.sh` as an ECS one-shot task before changing service task definition | Run the same command in an Azure Container Apps Job before API revision rollout |
| Logs/health | CloudWatch logs, ALB readiness on `/health/ready` | Log Analytics/Container Apps probes on `/health/live` and `/health/ready` |

The order service must not receive database-owner credentials at runtime. Edge TLS terminates at the ALB/Container Apps ingress; only the load balancer/ingress can reach the API container port. Keep DB networking private and allow only the app/job security identity/network on the selected engine port.

If the domain is later split into microservices, move order + inventory ownership together first or introduce a reservation saga. Do not split stock from order persistence and assume the old database transaction still spans the services. See [C4 and sequence diagrams](../architecture/overview.md), [cloud onboarding](../getting-started/cloud-integration.md), and [persistence tradeoffs](../data-store-tradeoffs.md).