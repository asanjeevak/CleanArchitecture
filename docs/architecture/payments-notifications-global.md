# Payments, notifications, and global resilience

## Decision and availability contract

An application cannot promise literal 100% availability: regions, networks, identity providers, payment processors, banks/UPI apps, DNS, and email/SMS carriers are independent failure domains. Product owners must define SLOs, RTO/RPO, degraded-mode behavior, support ownership, and cost targets. The deployable examples are regional stamps; multi-region IaC composes those stamps and requires managed data replication and rehearsed promotion.

Use global HTTPS edge routing to nearby healthy regions, but keep **one active writer** for payment/order state. Start with active-passive or warm standby, not independent active-active ledgers. Promote a single secondary writer only after the primary is fenced, validate replication/RPO, then switch the database writer endpoint and traffic. This sacrifices some write availability during promotion to avoid duplicate charges, inconsistent refunds, or two regions accepting the same idempotency key.

| Component | Availability strategy | Failure behavior / tradeoff |
| --- | --- | --- |
| API/web storefront | Stateless regional replicas behind WAF/global edge, multi-zone per region | Fail traffic to warm secondary; keep static UI and health probes in each stamp. |
| Order/payment write store | One writable primary with cross-region replication and an explicit promotion/fencing runbook | Replica lag defines RPO; promotion has RTO. Do not write to a stale secondary during ambiguous failover. |
| Payment provider | Hosted checkout, durable payment attempt ID, provider idempotency when the endpoint supports it, webhook inbox, and reconciliation worker | If provider result is unknown, show `Pending` and reconcile; never assume a timeout means payment failed or create a fresh attempt blindly. |
| Webhooks | Public HTTPS edge routes to the active writer; verify signature before parsing, persist event ID/inbox before 2xx | At-least-once and out-of-order deliveries are expected; dedupe durably and apply monotonic state transitions. |
| Notifications | Transactional outbox → queue → channel workers, provider adapters, retries/DLQ | Delivery is at-least-once; dedupe by notification ID where possible. Email/SMS can be delayed/duplicated; they do not determine payment truth. |
| Identity | External OIDC issuer with supported availability/metadata, cached signing keys, short-lived JWT validation | Login may degrade if issuer is unavailable; existing access tokens remain usable only within expiry and API policy. |

## Payment service boundary

The payment service owns provider credentials, payment attempts, gateway references, webhook inbox, refunds, and payment audit state. It accepts a **server-authorized order reference and immutable amount/currency** from the Order service, not a price from a browser. The order/payment relationship uses durable IDs and events; services do not read each other's databases.

### State model

```mermaid
stateDiagram-v2
  [*] --> Creating
  Creating --> RequiresAction: hosted checkout created
  Creating --> Pending: provider result uncertain
  Creating --> Failed: definitive provider rejection
  RequiresAction --> Pending: customer returned / async method pending
  Pending --> Authorized: provider authorization event
  Pending --> Captured: provider captured/paid event
  Pending --> Failed: definitive failure/expiry
  Authorized --> Captured: capture confirmed
  Captured --> RefundPending: refund requested
  RefundPending --> Refunded: refund.processed / provider confirms
  RefundPending --> Captured: refund failed; reconcile and retain original payment
  Captured --> Disputed: chargeback/dispute event
  Disputed --> Captured: dispute won
  Disputed --> Reversed: dispute lost
```

Only a verified webhook or authoritative provider reconciliation changes a payment to captured/refunded. Browser return URLs are user experience and never evidence of payment. Keep money in integer minor units with an ISO currency and immutable order quote; use provider-specific amount/currency/eligibility validation.

### Checkout and event sequence

```mermaid
sequenceDiagram
  actor Buyer
  participant Order as Order service
  participant ODB as Order DB + outbox
  participant Bus as Durable queue/event bus
  participant Pay as Payment service
  participant PDB as Payment DB + webhook inbox/outbox
  participant Gateway as Stripe / Razorpay
  participant Notify as Notification service
  Buyer->>Order: Submit cart (no client-authoritative total)
  Order->>ODB: Save PendingPayment order + reserved stock + PaymentRequested outbox
  ODB-->>Order: Commit
  ODB->>Bus: Publish PaymentRequested (at least once)
  Bus->>Pay: Order ID, quote ID, amount minor, currency, idempotency key
  Pay->>PDB: Persist attempt and idempotency record
  Pay->>Gateway: Create hosted Checkout Session / Payment Link with stable reference
  Gateway-->>Pay: Hosted checkout URL and provider reference
  Pay->>PDB: Save provider reference + RequiresAction
  Pay-->>Buyer: Redirect URL through Order API
  Buyer->>Gateway: Complete card/UPI authentication on hosted page
  Gateway->>Pay: HTTPS webhook (possibly duplicate/out of order)
  Pay->>Pay: Verify raw-body signature, timestamp/provider event
  Pay->>PDB: Insert unique webhook inbox event + transition + outbox in transaction
  PDB-->>Gateway: 2xx after durable accept
  PDB->>Bus: Publish PaymentCaptured/Failed/Refunded
  Bus->>Order: Apply idempotent payment event and update order/stock
  Bus->>Notify: Publish notification intent
  Notify->>Buyer: Send email/SMS asynchronously
  Buyer->>Order: Return URL / GET order status
```

## Gateway-specific design notes

- **Stripe:** use hosted Checkout Sessions or another approved hosted/tokenized flow; keep secret key server-side. Create requests use a stable business idempotency key. Verify the raw request body and `Stripe-Signature` with the endpoint secret; store Stripe event IDs; handle checkout/payment-intent success/failure, refund, and dispute events. A connection timeout is indeterminate: retrieve/reconcile or await webhook with the same attempt identity.
- **Razorpay:** create a server-side Order or hosted Payment Link, store returned provider IDs, and reconcile using the provider API. For UPI, select an enabled eligible method/flow through the merchant account; Razorpay documents UPI Payment Links with regional/device/live-mode constraints, while standard links can offer UPI and other methods. Verify `X-Razorpay-Signature` against the exact raw body; dedupe event IDs; handle `payment_link.paid`, `payment.captured`, `payment.failed`, `refund.*`, and dispute events.
- **UPI:** treat it as a payment method/rail, not a standalone gateway/processor. Do not collect UPI PIN, VPA secrets, or bank credentials in this application. UPI intent/QR/mandate support, limits, refunds, settlement, country, currency, device, business eligibility, and regulations are provider/account-specific. UPI refunds can be asynchronous; keep `RefundPending` until confirmed.
- **PCI and compliance:** hosted/tokenized checkout reduces exposure but does not automatically certify an integration or remove all merchant obligations. Complete provider onboarding, PCI scope assessment, local payment regulations, refund/consumer policies, tax, fraud, KYC, and data-residency review with the business/compliance owner.

## Idempotency, transactional outbox, and reconciliation

- Store a unique `(merchant/tenant, operation, idempotency key)` with canonical request hash and durable result. Same key + same request returns prior result; same key + changed amount/order/provider is rejected.
- Insert outbox rows in the same DB transaction as an order/payment state transition. A relay publishes at least once; consumers keep a unique inbox/event key and acknowledge only after a committed transition.
- Webhook handlers authenticate raw bytes, validate timestamp/replay rules, insert the provider event ID with a unique constraint, and return 2xx only after durable acceptance. Do expensive calls/notifications after acknowledgement via queue/outbox.
- Webhooks can arrive before the synchronous create response, be duplicated, be delayed, or be out of order. Use state-transition rules and provider object retrieval/reconciliation rather than “last event wins.”
- Reconciliation compares internal pending attempts/refunds against provider API/export settlement reports; alerts on amount/currency mismatch, long-pending, duplicate external refs, and refund/dispute drift. Operations must have a reviewed manual repair process with audit trail.

## Notifications

The Notification service consumes business events, not direct HTTP requests in a payment transaction. It resolves user preferences/consent, locale, approved template, channel, and destination; stores a dedupe key; then dispatches email/SMS through adapters. Use transactional outbox, at-least-once queue, bounded exponential retry, DLQ, delivery/bounce/complaint telemetry, provider quota checks, STOP/unsubscribe/legal rules, and data minimization. A notification outage must not roll back a captured payment.

| Environment | Email | SMS | Queue / delivery |
| --- | --- | --- | --- |
| Local | Console/file sink with fake addresses | Console sink; no real phone delivery | Local RabbitMQ or database-backed development outbox; local-only adapter selected explicitly. |
| AWS | Amazon SES (verified sender/domain, production access) | Amazon SNS or AWS End User Messaging after country registration | SQS + DLQ; worker on ECS/Fargate/Lambda; CloudWatch alarms. |
| Azure | Azure Communication Services Email or approved provider (verified custom domain/quota) | Azure Communication Services SMS with sender/region/legal registration | Azure Service Bus queue + DLQ; worker on Container Apps/Functions; Azure Monitor. |

Provider-specific sender verification, country templates/registration, throughput quotas, opt-in/opt-out, price, deliverability and data residency must be completed before production. An email/SMS accepted by a provider is not guaranteed delivered to a human.

## Multi-region platform wiring

```mermaid
flowchart TB
  User[Global users] --> Edge[Global WAF and traffic manager]
  Edge -->|Normal| P[Primary region: API, Order, Payment, Notification workers]
  Edge -.->|Failover after promotion| S[Warm secondary region: deployed, health-checked]
  P --> DB[(Single payment/order writer)]
  DB -. async replication / tested RPO .-> DR[(Secondary replica)]
  P --> Q[(Durable queue / outbox relay)]
  S --> Q
  Q --> N[Notification workers]
  Pay[Stripe / Razorpay / banks] -->|Signed webhook retries| Edge
```

AWS option: Route 53/ARC or Global Accelerator/ALB for edge/routing; ECS regional stamps; Aurora Global Database or a supported RDS replication/restore strategy; SQS/DLQ; SES/SNS/End User Messaging; Secrets Manager; CloudWatch. Azure option: Front Door/WAF and regional Container Apps stamps; zone-redundant Azure Database for PostgreSQL and supported geo-replica/restore plan or Azure SQL failover groups; Service Bus/DLQ; Communication Services; Key Vault; Azure Monitor.

The provider services and database replication have different consistency/failover semantics. A failover procedure must: detect/declare region issue, fence the former writer, confirm replica lag/RPO, promote exactly one writer, update writer endpoint and webhooks, route traffic, validate payment/idempotency/reconciliation queues, and later perform controlled failback. Test this in a non-production environment. Do not route writes to both regions.

## Required production runbooks and metrics

- SLOs for checkout API, payment creation latency, webhook lag, order/payment consistency, notification delivery, and regional recovery.
- Alarms for gateway error/timeout/rate limiting, webhook signature failures/age/delivery, pending attempts, idempotency conflicts, reconciliation mismatch, outbox/DLQ growth, refund/dispute backlog, SMS/email throttling/bounces, database replication lag, and failover readiness.
- Runbooks for provider outage, credential rotation, webhook replay, duplicate/missing event, pending payment, refund/dispute, notification provider quota, DB failover/failback, and manual payment reconciliation.
- Restore drills for the payment ledger/inbox/outbox and notification templates/preferences; retention and access audit approved by security/compliance.

## References

- [Stripe webhooks](https://docs.stripe.com/webhooks), [Stripe idempotency](https://docs.stripe.com/api/idempotent_requests), [Stripe UPI availability](https://docs.stripe.com/payments/upi)
- [Razorpay Payment Links API](https://razorpay.com/docs/us/api/payments/payment-links), [Razorpay UPI Payment Links](https://razorpay.com/docs/payments/payment-links/upi), [webhook signature validation](https://razorpay.com/docs/webhooks/validate-test), [Payment Link webhook events](https://razorpay.com/docs/webhooks/payment-links)
- [AWS cross-region failover guidance](https://docs.aws.amazon.com/solutions/cross-region-failover-and-graceful-failback-on-aws), [Aurora Global Database](https://docs.aws.amazon.com/AmazonRDS/latest/AuroraUserGuide/aurora-global-database.html), [transactional outbox](https://docs.aws.amazon.com/prescriptive-guidance/latest/cloud-design-patterns/transactional-outbox.html)
- [Azure Container Apps Well-Architected guidance](https://learn.microsoft.com/en-us/azure/well-architected/service-guides/azure-container-apps), [Azure Front Door multi-region](https://learn.microsoft.com/en-us/azure/architecture/web-apps/guides/multi-region-app-service/multi-region-app-service), [PostgreSQL HA](https://learn.microsoft.com/en-us/azure/postgresql/high-availability/concepts-high-availability)
- [AWS SES/SNS notifications](https://docs.aws.amazon.com/ses/latest/dg/configure-sns-notifications.html), [Azure Communication Services limits](https://learn.microsoft.com/en-us/azure/communication-services/concepts/service-limits)