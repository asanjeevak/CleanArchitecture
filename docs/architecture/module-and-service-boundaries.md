# From domain modules to service boundaries

## The boundary test

A good module groups decisions that change together and hides its data/implementation behind an explicit interface. A good microservice boundary adds **independent** team ownership, deployment, scaling, failure/availability, security/regulatory, or data-lifecycle value that pays for network and operational complexity. A folder, database table, controller, CRUD noun, or team chart alone is not a service boundary.

Evaluate each candidate against:

1. **Business capability and vocabulary:** who owns the outcome/rules, and are terms/decisions internally cohesive?
2. **Data authority:** which component is the one writer/source of truth? Which data is an explicitly rebuildable projection?
3. **Transaction and consistency:** which changes must commit atomically? Which can be eventually consistent with a visible delay?
4. **Change coupling:** do changes deploy together, share invariants, or need independent versioning?
5. **Team/SLO/regulatory:** does an autonomous team need a distinct pager, availability, scale, data residency, or access boundary?
6. **Failure and operations:** can the business handle timeout, duplicate event, partial success, backlog, replay, outage, and reconciliation?
7. **Capacity/cost/exit:** is the independent scale demand measured, and can the team operate the new runtime/database/queue/backup?

If the answers show shared ACID invariants, one team and similar SLOs, keep the boundary as a module in one deployable. If a capability needs independent deployment/ownership and a feasible consistency contract, consider a service.

## Five use cases and boundary candidates

| Domain | Cohesive module/capability candidates | Strong split signal | Why not split immediately / primary concern |
| --- | --- | --- | --- |
| E-commerce/store | Catalog/merchandising, customer identity, checkout/order, inventory, payment, fulfillment/returns, notifications | Catalog/search scales independently; fulfillment owned by another group; payment has distinct PCI/security/SLO | Checkout + stock reservation share a transaction initially. Payment becomes asynchronous via a saga; inventory cannot be copied into every service. |
| Banking/fintech | Accounts/ledger, payments, fraud/risk, customer/KYC, statements/notifications | Separate regulatory boundary, independent fraud model/scale, isolated payment rail/team | Ledger postings and balance invariants need strong consistency/audit. A service split must preserve a single authoritative ledger and idempotent transfer protocol. |
| Healthcare/clinical | Patient identity, encounters/clinical records, scheduling, billing/claims, consent, terminology/integration | Different data access roles/residency, independent clinical subsystem, FHIR interoperability ownership | Patient/encounter references, consent revocation, audit, and availability are safety/privacy concerns. Eventual projection does not replace authorization on source records. |
| Logistics/travel | Booking/quote, dispatch/routing, shipment/vehicle telemetry, pricing, partner integrations, alerts | Dispatch has independent geographic scale/SLO; partner adapters change separately; telemetry volume overwhelms OLTP | Booking/seat/fleet capacity needs atomic reservation. Telemetry/search are derived and replayable; duplicate tracking events must not corrupt shipment state. |
| SaaS/content/workflow | Tenant/account/billing, content/document metadata, search, workflow automation, analytics, identity | Tenant data-residency/isolation, independent search/analytics scale, separate workflow platform ownership | Tenant membership/authorization remains strongly enforced. Search/RAG indexes lag; ACL/deletion propagation and billing records remain owned by their authoritative services. |

## How to evolve safely

### Stage 1 — Modular monolith

- Organize code around business capabilities/use cases; modules own their rules and tables even when one database is shared.
- Keep dependencies directed inward and expose application/domain ports; avoid shared mutable “common” entities and direct cross-module table queries.
- Define internal module API/event contracts, ownership, and dependency checks before service extraction.
- Keep one deployment, one observability stack, and a single DB transaction for invariants that require it.

### Stage 2 — Strengthen module seams

- Map events, commands, policies, aggregates, state transitions, data owners, and integration points (event storming/context maps are useful workshops, not mandatory ceremony).
- Add module-level tests and contract tests at intended seams; observe query coupling and change frequency.
- Extract long-running/rebuildable background jobs first when they have clear input/output, idempotency, and independent scaling. Keep authoritative writes in the owning module.
- Add an outbox/inbox before using events across process boundaries; establish schema versioning, correlation, idempotency, retention, replay, DLQ, and alerts.

### Stage 3 — Extract one capability (strangler approach)

1. Choose a boundary with an accountable team, explicit SLO, data owner, and rollback plan.
2. Define API/event contracts, identity propagation, object authorization, timeout/deadline, retry policy, rate limits, and compatibility before deployment.
3. Create service-owned storage; migrate data once using a controlled backfill/CDC process with checksums/count reconciliation. Never let both old and new services be unrestricted writers.
4. Route one command/read slice to the new service via a strangler façade/adapter. Shadow/compare reads if useful; do not dual-write without an idempotent replication design.
5. Use a saga for cross-service business steps: explicit states, command IDs, timeout, compensation, and operator repair. Prefer orchestration when visibility/compensation is important; choreography when reactions are independent and event contracts are stable. Both need replay/traceability.
6. Run failure and load tests, migration/rollback rehearsal, access-control review, dashboards/alerts/on-call, and cost review. Shift traffic gradually and retain a bounded rollback window.
7. Remove the old code/table only after ownership, data reconciliation, restore, consumer inventory, and rollback acceptance are complete.

## Patterns and tradeoffs

| Pattern | Use when | Avoid/guard against |
| --- | --- | --- |
| Bounded context/module | Rules/vocabulary/change reasons are cohesive | Mapping one table/controller to one module without a business boundary. |
| Database per service | Independent data ownership and release are real | Shared DB schemas across services, cross-service SQL joins, or splitting one transaction without a saga. |
| Transactional outbox/inbox | DB update + event publish must survive crashes | Publishing directly after `SaveChanges` and assuming exactly once. Delivery is generally at-least-once; dedupe and replay. |
| Saga/process manager | A workflow spans independent service transactions | Pretending distributed transactions are atomic; define compensation and stuck-state operations. |
| CQRS/read projection | Query shape/scale differs from authoritative writes | Duplicate data without a consumer/SLO; ACL, freshness, rebuild, and deletion must be explicit. |
| API composition | A UI needs a small number of bounded service responses | Fan-out chains, chatty calls, N+1, and coupling the frontend to every internal service. |
| Strangler façade | Replacing a monolith incrementally | Permanent proxy layers with no migration metrics/removal date. |
| Anti-corruption layer | Translating legacy/vendor models into an owned domain contract | Leaking provider DTOs into core domain logic. |

## Required design artifacts

- Context and container C4; component/runtime/deployment views for consequential boundaries.
- HLD with ownership, APIs/events, data stores, identity, network, failure and scaling model.
- LLD with contracts, schema/indexes, transaction/state machine, outbox/inbox, idempotency, retries, compensations, observability and test seams.
- ADR per consequential decision including alternatives, cost, migration/exit path, and revisit trigger.
- Use-case/sequence diagrams for critical synchronous and asynchronous paths; threat model and data classification.
- Epic/story/task decomposition, relative estimates with confidence/dependencies, rollout plan, migration/recovery/runbooks, SLI/SLO/RTO/RPO.

## Practical cohesion and decoupling tests

### A module is cohesive when

- Its rules explain one business capability in the language of the people who operate it.
- Its state changes together: the same commands, invariants, validation, and lifecycle transitions touch its model.
- Its data can be named/owned by one domain owner, with clear source-of-truth and retention rules.
- Its changes are reviewed and deployed together for a meaningful reason (shared transaction or common release), rather than because a folder happens to contain the files.
- Its tests can exercise its behavior without constructing unrelated modules or importing their persistence entities.

Example: in a store, an order and stock reservation belong together initially because the invariant says “either reserve all requested stock and create the order, or do neither.” Product description attributes and image metadata may change independently from that inventory invariant.

### A component is decoupled when

- The caller depends on a stable business contract, not the callee's entity, EF `DbContext`, table, SDK, or internal exception type.
- It can be replaced/tested behind a real port without rewriting callers or changing unrelated modules.
- It does not synchronously call through a chain of unrelated modules to answer a basic use case.
- Failure behavior is explicit: timeout/deadline, retry/idempotency, fallback/compensation, ownership of partial state, and observable result are defined.
- It has an accountable owner and a clear permission/data boundary. “Separate project” without those properties is only physical separation.

### Questions to place one class, rule, or data object

1. Which business decision does this code enforce? Put the rule next to the state and transitions it protects, not next to the library it happens to call.
2. Which actor/use case changes it, and what other rules must be true at the same commit? Keep those rules in one aggregate/transaction boundary.
3. Which module owns this data and may change its schema? Other modules receive a contract/event, not direct entity or table access.
4. Is this transport/persistence/infrastructure code? Put HTTP serialization/controllers in the API, use-case coordination in Application, invariants in Domain, and provider SDK/EF/API adapters in Infrastructure.
5. If it is moved, what contract, migration, test, dashboard, alert, runbook, and rollback changes are required? If there is no independent owner or observable benefit, keep it as an internal module.

Do not split solely because a file is long, a class is “large,” an endpoint has a different URL, or an external package is used. Refactor a class internally first when cohesion improves but runtime/data ownership does not change.

## Worked example: where Northstar code belongs

### In the current modular monolith

| Component | Owner | Reason |
| --- | --- | --- |
| `CustomerEntity`, customer validation and `ICustomerRepository` | Customer domain module | Contact data, uniqueness, update/delete policy are one customer capability. HTTP DTOs remain in the API. |
| `ProductEntity`, SKU uniqueness, bounded price, stock quantity | Catalog/inventory domain | The initial product create operation owns the product's saleable fields and initial stock; Infrastructure implements its persistence. |
| `OrderEntity.Place`, `OrderItemEntity`, total/currency snapshot, cancel transition | Order domain module | The aggregate owns what was sold, when, to whom, at what price/currency, and whether it is still cancellable. |
| `OrderRepository` atomic conditional stock update + order insert | Infrastructure adapter for the order/inventory boundary | EF transaction and provider SQL are persistence concerns, but the operation exists to enforce the order domain's all-or-nothing invariant. |
| `OrdersController` and `OrderRequest`/`OrderResponse` | API | HTTP paths, payload constraints, and status codes are not Domain entities. |
| Stripe/Razorpay signature parsing, REST payloads, and credentials | Future Payment service Infrastructure | Provider wire formats/secrets change independently; they must not enter the Order entity or controller. The payment state machine belongs to the Payment capability. |
| Email/SMS templates and send adapters | Future Notification service | Delivery retries/preferences are asynchronous concerns; a carrier outage must not roll back an order or captured payment. |

### What a purposeful split would change

**Catalog vs inventory:** If merchandising needs arbitrary category-specific attributes and its own search cadence, split a Catalog module/service that owns product descriptions/attributes/SKU. Keep stock as the write model next to order reservation (or move both to one Inventory service); do not duplicate `AvailableQuantity` as writable state in Mongo and Postgres. The order service obtains a versioned catalog quote, then persists its product name/price/currency snapshot with the reservation. Define what happens when the catalog changes between quote and checkout (quote expiry/version or accepted price-lock policy).

**Order vs payment:** Once payments have separate security/compliance/availability ownership, Order writes `PendingPayment` plus an outbox event in one transaction. Payment consumes the event idempotently and creates a hosted provider session. Signed gateway webhooks update the payment ledger/inbox and produce `PaymentCaptured`, `PaymentFailed`, `Refunded`, or `Disputed` events. Order consumes them idempotently and transitions its own state; no service updates another service's tables. A timeout is `Pending` until webhook/provider reconciliation resolves it.

**Order vs notifications:** Order/Payment publish a `NotificationRequested` event via their outbox. Notification owns preferences/consent, locale/templates, provider delivery IDs, retries, DLQ and bounce/STOP handling. The order/payment result remains valid even when email/SMS delivery is delayed.

### Safe “move logic to a module/service” sequence

1. Find the rule's authoritative state and existing caller graph; write the invariant and acceptance examples.
2. Move the rule and owned data access together behind a module contract. If it remains the same process, use a direct module interface and preserve one database transaction.
3. If crossing a process boundary, version the request/event contract, identity/tenant context, idempotency key, timeout and failure responses. Remove direct DB/entity references from the caller.
4. For state shared across services, choose an explicit owner and consistency model. Add transactional outbox/inbox, saga/compensation, reconciliation and a human repair path before moving writes.
5. Move data with a one-time migration/backfill, checksums/count reconciliation, read-shadowing where safe, and a controlled single-writer cutover. Avoid uncontrolled dual writes.
6. Add service-level contract, provider integration, duplicate/late-event, failure, load, authorization and recovery tests. Add logs/traces/metrics, alarms, SLO, on-call ownership, IaC, backup and rollback.
7. Release gradually, compare business outcomes, remove the old path only after the rollback window and data ownership are accepted.

### Signs the split is premature

- Two services must share one serializable transaction or update each other's tables.
- Every use case requires synchronous calls through multiple services.
- There is no independent team/SLO/deployment reason and no workload measurement.
- A “microservice” needs broad access to all shared database tables or all tenant data.
- The system has no retry/DLQ/replay, correlation, integration-test environment, on-call owner, or regional recovery plan.

## Application to this repository

The current modular monolith keeps order + inventory in one relational transaction and uses one selected SQL Server/PostgreSQL provider. The planned microservice reference pairs a document-shaped catalog with relational order/inventory/payment ledgers; that is an explicit polyglot sample, not the current production data path. Before any real extraction, add service ownership, outbox/saga/reconciliation, identity, fault tests, pipeline/IaC, and regional recovery.

## References

- [Domain-Driven Design Reference](https://www.domainlanguage.com/ddd/reference/)
- [Microsoft: data sovereignty per microservice](https://learn.microsoft.com/en-us/dotnet/architecture/microservices/architect-microservice-container-applications/data-sovereignty-per-microservice)
- [Microsoft: distributed data management](https://learn.microsoft.com/en-us/azure/architecture/microservices/design/data-considerations)
- [AWS: transactional outbox](https://docs.aws.amazon.com/prescriptive-guidance/latest/cloud-design-patterns/transactional-outbox.html)
- [AWS Prescriptive Guidance: strangler fig](https://docs.aws.amazon.com/prescriptive-guidance/latest/cloud-design-patterns/strangler-fig.html)