# Polyglot persistence: selection and tradeoffs

## Decision in this repository

The current API is a modular monolith with one transactional write model. It can run on **either** SQL Server or PostgreSQL through `Database:Provider`; those are alternative providers for the same relational schema, not two databases used at once. The existing order workflow decrements stock and writes order snapshots in one database transaction. A relational engine is the smallest reliable fit because it supplies constraints, unique keys, atomic conditional updates, and joins without introducing distributed consistency work.

There is no current access pattern that justifies a NoSQL system. Adding one to the monolith would create synchronization, retries, recovery, and deployment costs without solving a demonstrated problem. The separate microservice sample will illustrate database ownership and a document read model; it is not the source of truth for the monolith.

## Choose by shape and access pattern

| Data/workload | Open-source choices | AWS-managed choices | Azure-managed choices | Good fit and main tradeoff |
| --- | --- | --- | --- | --- |
| Transactional relational records | PostgreSQL, MariaDB; SQL Server is commercial | RDS/Aurora PostgreSQL, RDS SQL Server | Azure Database for PostgreSQL, Azure SQL Database | ACID transactions, foreign keys, ad-hoc queries, and constraints. Requires schema migrations and deliberate connection/HA sizing. PostgreSQL is the default portable choice; SQL Server is appropriate when T-SQL, licensing, or existing operations require it. |
| Document aggregates / flexible JSON | MongoDB Community, Couchbase Community | Amazon DocumentDB (MongoDB-compatible subset), DynamoDB for known key-based access | Azure DocumentDB (MongoDB-compatible), Cosmos DB for NoSQL or MongoDB API | Useful when an aggregate is read/written as a document and its shape varies. Denormalization shifts consistency and query design to the application. MongoDB wire/API compatibility does not guarantee feature parity across managed products. |
| High-volume key-value lookups | Valkey, FoundationDB | DynamoDB, ElastiCache/MemoryDB for Valkey | Cosmos DB for NoSQL, Azure Managed Redis | Effective when partition keys and point-read patterns are known. Partition-key mistakes, hot partitions, request-unit/capacity tuning, and limited cross-record transactions are real design costs. |
| Cache / short-lived coordination | Valkey | ElastiCache or MemoryDB for Valkey | Azure Managed Redis | Low-latency derived state, rate limits, or short-lived coordination. Cache loss must not lose authoritative orders or inventory; TTLs and invalidation are mandatory. |
| Full-text search / facets | OpenSearch, Elasticsearch, Meilisearch | Amazon OpenSearch Service | Azure AI Search | Secondary indexes for text relevance, filters, and facets. Treat the index as rebuildable and eventually consistent; do not use it to authorize or settle a transaction. |
| Time-series events and telemetry | TimescaleDB, InfluxDB | Amazon Timestream | Azure Data Explorer | Append-heavy timestamped measurements and retention/aggregation queries. Keep business transactions and telemetry retention policies separate. |
| Binary objects / large files | MinIO | Amazon S3 | Azure Blob Storage / Data Lake Storage | Store blobs outside SQL/document records; persist object keys, checksums, and access metadata. Adds IAM, lifecycle, encryption, and URL-expiration decisions. |
| Relationship traversal / graph | Neo4j Community, JanusGraph | Amazon Neptune | Cosmos DB Gremlin API | Use for graph-shaped traversal that dominates access patterns; avoid adopting it merely to represent ordinary foreign keys. |

Managed product names and compatibility change. Before selecting a cloud service, validate its supported protocol/version, transaction scope, indexing, backup/restore, region availability, private networking, service limits, and cost model against the application’s actual query profile.

## Service-level ownership target

Polyglot persistence means **a service owns a store suited to its data**, not that every table gets a new product or that services query each other’s databases.

| Capability | Authoritative data shape | Start here | Add another store only when |
| --- | --- | --- | --- |
| Orders and inventory reservation | Small, strongly consistent aggregate; order lines preserve charged price/name snapshots | SQL Server or PostgreSQL transaction | Cross-service reporting/search demand requires an asynchronous read projection; the relational write model remains authoritative. |
| Product/catalog maintenance | Constrained product records, unique SKU, bounded fields | SQL Server or PostgreSQL | Merchandising adds highly variable attributes or catalog text/faceting has measured latency/scale needs. Add a document/search projection, not a second write authority. |
| Customer identity/contact | Validated contact fields, unique email, references from orders | Relational records; identity credentials stay in OIDC provider | A profile becomes genuinely sparse/document-shaped and independent of order identity; keep PII retention/erasure requirements explicit. |
| Product images and attachments | Large immutable binary objects | Object storage | When binary payloads are added; do not store them as SQL blobs or duplicate them in product documents. |
| Search, analytics, cache | Rebuildable derived data | No additional store in the current solution | Search, event analytics, or repeated expensive reads become an observed bottleneck with a measurable SLO/cost benefit. |

### Consistency contract

- Commands that must agree immediately (reserve stock + record an order, cancel + restore stock) stay inside one relational transaction in this solution.
- A separate microservice cannot share that ACID transaction. It must use an explicit saga/reservation protocol, idempotency, timeout handling, compensation, and reconciliation; an HTTP call followed by a database write is not atomic.
- Document/search/cache projections are read models. Publish changes through a transactional outbox and make consumers idempotent; expect propagation delay and provide a rebuild path.
- Never let a second service read another service’s tables directly. Use APIs/events and accept that cross-service reports are eventually consistent or use a dedicated analytical pipeline.

## Cloud portability tradeoffs

| Choice | Portability upside | Cost/lock-in to acknowledge |
| --- | --- | --- |
| PostgreSQL with EF Core | Open-source engine and common SQL tooling; supported by RDS/Aurora and Azure Database for PostgreSQL | EF migrations are provider-specific; extensions, collation, JSON operators, identity generation, isolation, and managed failover are not identical. Keep SQL inside Infrastructure and run provider-specific integration tests. |
| SQL Server | Existing .NET/T-SQL skills and mature constraints/tooling | Commercial licensing and engine-specific behavior; moving to PostgreSQL requires schema/data/query and operational migration, not only swapping a connection string. |
| AWS/Azure managed database | Managed backups, patches, HA, and monitoring reduce operations toil | Different network, IAM, failover, backup, billing, and service-limit semantics. Keep provider-specific IaC at deployment boundaries and rehearse restore/failover. |
| Mongo-compatible cloud service | Familiar document client/query API | API compatibility is a subset, not portability. Check operators, transactions, aggregation, change streams, indexes, consistency, and MongoDB version support before migration. |
| DynamoDB / Cosmos DB NoSQL | Globally distributed, partitioned key/value and document access | Very different partition, consistency, query, transaction, capacity, and pricing models. A migration is a data-model redesign; it is not an EF provider change. |

### Practical rule

Start with the least number of stores that satisfy correctness and measured performance. Add a second store when a bounded service owns a distinct access pattern and the benefit outweighs duplicate data, asynchronous consistency, observability, backup, and on-call costs. Do not select a database by “NoSQL is faster” or by cloud brand.

## References

- [Azure Architecture Center: choose a data store](https://learn.microsoft.com/en-us/azure/architecture/guide/technology-choices/data-stores-getting-started)
- [Azure Architecture Center: understand data store models](https://learn.microsoft.com/en-us/azure/architecture/data-guide/technology-choices/understand-data-store-models)
- [AWS database selection guidance](https://aws.amazon.com/blogs/database/which-aws-database-should-you-use/)
- [Microsoft: data sovereignty per microservice](https://learn.microsoft.com/en-us/dotnet/architecture/microservices/architect-microservice-container-applications/data-sovereignty-per-microservice)
- [Microsoft: data considerations for microservices](https://learn.microsoft.com/en-us/azure/architecture/microservices/design/data-considerations)