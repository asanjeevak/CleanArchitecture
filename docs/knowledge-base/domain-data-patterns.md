# Domain patterns and data-store choices

This guide is intentionally broader than the Northstar store example. Select stores per bounded module/service and measured access pattern; do not copy this table as a technology shopping list. Every alternate store creates ownership, backup, access-control, quality, repair, and on-call obligations.

## Use-case patterns

| Domain/use case | Primary data shape and invariants | Reasonable source-of-truth choice | Optional derived/adjacent stores | Main tradeoff and failure case |
| --- | --- | --- | --- | --- |
| Online ordering/inventory | Order/lines, customer reference, product stock, unique checkout/idempotency key; immediate reserve + order consistency | PostgreSQL, SQL Server, or another transactional relational DB | Search index for catalog discovery; object store for product images; Valkey cache for popular read-only catalog data | Keep stock/order in one transaction. A cache or search index cannot decide whether a checkout succeeds. |
| Payment ledger/refund | Payment attempts, provider references, idempotency keys, signed webhook inbox, state transitions, currency/minor units | PostgreSQL/SQL Server with unique constraints and append-only audit/outbox | Queue for events, object storage for settlement reports, analytics warehouse | One active writer for idempotency; asynchronous provider responses, webhook duplicates, refunds and chargebacks need reconciliation. Do not put ledger authority in a cache/document store. |
| Banking/accounting | Double-entry journal, immutable postings, balances derived/verified; exact decimal/currency rules | Relational DB with serializable/appropriately locked ledger writes and audited reconciliation | Event stream/outbox, analytics lake, specialized fraud graph/search | Strong controls/audit/precision dominate. Event sourcing is not mandatory; posting corrections are compensating entries, not destructive edits. Regulatory review is required. |
| Insurance claims | Claim aggregate, policy/coverage snapshot, decisions, attachments, workflow history | Relational transaction for claim state and policy references; immutable snapshot/version | Object storage for documents, search index for case discovery, workflow engine when process complexity justifies | Documents and workflow may change independently. Preserve policy/version and audit provenance; protect highly sensitive PII and retention/erasure rules. |
| Healthcare/clinical records | Patient/encounter identity, consent, coded observations, FHIR resources, high-sensitivity access logs | Relational/FHIR server or document store selected against interoperability and query requirements | Encrypted object storage for imaging, search/analytics only with de-identification and governance | Strict patient/tenant ACLs, data residency, audit, consent, retention, and clinical safety. Never infer that flexible JSON removes schema/validation obligations. |
| Logistics/dispatch | Orders/routes, geospatial coordinates, assignment state, events ordered per shipment | PostgreSQL/PostGIS or a relational operational service | Time-series/stream for telemetry, graph for route/network traversal if measured, search for tracking | Geo/stream workloads can benefit from specialized indexes, but shipment state transitions need one authoritative owner and idempotent event handling. |
| Content/document management | Variable metadata, rich documents, revisions, ACLs, binary objects | Document DB or relational metadata, based on aggregation and query constraints | Object/blob storage, full-text search, cache | A document DB fits aggregate reads/writes; external ACLs, cross-document queries, and index freshness become application responsibilities. |
| SaaS workspace/preferences | Tenant/account membership, billing/roles, strong user relationships, variable user preferences | Relational DB for membership/roles/billing; document or JSON for truly variable preferences | Key-value for low-latency session/cache, search for admin/reporting | Keep authorization facts in a strongly consistent system. Partition keys must include tenant; prevent cross-tenant leaks and plan tenant moves/export/deletion. |
| IoT telemetry | Append-heavy timestamped measurements, device identity, retention/rollups | Time-series engine or cloud telemetry service | Object storage/lakehouse for raw archive; stream processing and warehouse for aggregates | Choose retention and downsampling by consumer. Late/out-of-order events and cost growth are expected; separate device control state from telemetry. |
| Fraud/risk graph | Identity/device/account relationship traversals and investigative exploration | Relational primary records plus an event-fed graph projection when traversal is dominant | Neo4j/Neptune/Cosmos Gremlin, search, feature store | A graph is usually a derived investigation/risk model, not the financial source of truth. Projection delay and false positives need review/appeals. |

## Open-source and managed-service examples

| Pattern | Open-source examples | AWS examples | Azure examples | Portability warning |
| --- | --- | --- | --- | --- |
| Relational | PostgreSQL, MariaDB | RDS/Aurora PostgreSQL, RDS SQL Server | Azure Database for PostgreSQL, Azure SQL | PostgreSQL-compatible does not mean identical extensions, failover, backup, or connection limits. SQL Server migration is a real schema/query/operations migration. |
| Document | MongoDB Community, Couchbase | DocumentDB (MongoDB-compatible subset), DynamoDB for known key access | Azure DocumentDB/Cosmos DB Mongo API or Cosmos NoSQL | Validate API/aggregation/transaction compatibility; API names can conceal different indexing, partition, and consistency behavior. |
| Key-value/cache | Valkey, FoundationDB | DynamoDB, ElastiCache/MemoryDB for Valkey | Cosmos DB NoSQL, Azure Managed Redis | Define partition/key access first; hot keys and cost/throughput limits dominate. Cache is never the durable authority. |
| Search | OpenSearch, Elasticsearch, Meilisearch | Amazon OpenSearch Service | Azure AI Search | Treat indexes as asynchronous, rebuildable projections; provider ranking/query DSLs differ. |
| Time-series/analytics | TimescaleDB, InfluxDB, Apache Iceberg/Spark | Timestream, S3/Glue/Athena/Redshift | Data Explorer, ADLS/Fabric/Synapse | The full pipeline needs catalog, lineage, access, quality, retention and replay—not merely a lake bucket. |
| Object storage | MinIO, S3 API tools | Amazon S3 | Azure Blob/ADLS | API compatibility does not equal IAM/lifecycle/consistency/replication parity. Keep object keys in an owned metadata model. |
| Event/queue | RabbitMQ, NATS, Kafka | SQS/SNS, EventBridge, MSK | Service Bus, Event Grid, Event Hubs | Ordering, delivery, deduplication, replay, retention, DLQ and throughput guarantees vary. Design consumers for at-least-once delivery. |

Cloud product availability and compatibility change. Verify current service region, version, private networking, feature/transaction limits, SLA, backup/restore, data residency, licensing, price and exit path before committing an ADR.

## How to decide whether to add another store

1. Capture the module's actual queries, consistency needs, data shape, throughput, growth, retention, and failure/recovery constraints.
2. Benchmark the current store against the required SLO before proposing an extra technology.
3. If one module owns multiple stores, define which is authoritative and which is a projection; identify source event, outbox, idempotency, replay/rebuild, ACL propagation, and deletion path.
4. Put each service's operational data behind its own service boundary. Other services use API/events, not direct cross-database queries.
5. Test failure (store unavailable, replication lag, duplicate/out-of-order event, poison record, reindex/backfill), capacity, backup restore, and cost.
6. Document why the complexity is worth paying and the conditions to remove/revisit it.

### Application to this repository

The deployed modular monolith uses exactly one relational provider at a time: PostgreSQL or SQL Server. Both support the order/inventory transaction, uniqueness, references, and immutable price snapshots. The current use case does not require NoSQL. A separate microservice example may pair a document-shaped catalog with relational order/stock ownership; that is the explicit place to demonstrate real polyglot persistence and its event/consistency cost.