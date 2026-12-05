# ADR 0002: Use one relational provider per deployment

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

Order placement changes inventory and creates immutable line snapshots as one command. Customer and product uniqueness, order foreign keys, bounded values, and cancellation constraints matter more than schema flexibility for this model. The same application must be deployable where SQL Server or PostgreSQL is the operational standard.

## Decision

Use a single provider per deployment selected by `Database:Provider` (`SqlServer` or `PostgreSql`). Keep EF Core and provider packages in Infrastructure. Keep conditional stock/state updates inside one relational transaction. Run a provider-specific migration history and provider-specific integration test against the actual engine.

## Consequences and tradeoffs

- **Benefit:** Relational constraints and ACID transactions protect the order/stock invariants; PostgreSQL provides an open-source option across AWS and Azure.
- **Cost:** The providers are alternatives, not a simultaneous polyglot deployment. Their SQL, migration histories, exception codes, collation, concurrency, and operational behavior differ. A single connection-string change does not make an arbitrary production schema portable.
- **Migration rule:** Keep each provider’s migration assembly independent. Generate, review, restore-test, and integration-test migrations separately. Never apply migrations automatically during normal API startup.
- **Not chosen:** No NoSQL write store is used by this monolith because current reads/writes require relational constraints and cross-row atomicity. A document/search projection may be added when a measured access pattern warrants asynchronous consistency; it must not become a second order/inventory authority.