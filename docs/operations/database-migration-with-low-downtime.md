# Runbook: migrate a database server with minimal downtime

## First clarify what “zero downtime” means

There is no safe universal command that moves a live database with literally zero downtime. Define the allowed write pause, read degradation, RPO (permitted data loss), RTO, consistency requirement, and rollback window with the service/data owner. A read replica, cross-region replica, and server migration are different operations.

This procedure assumes the application remains available while data is copied and change data is continuously replicated. It applies most directly to a same-engine move (PostgreSQL→PostgreSQL or SQL Server→SQL Server). Cross-engine SQL Server↔PostgreSQL requires schema/type/query conversion, not just replication; expect provider-specific validation and a potentially longer dual-read/maintenance window.

## Select a migration method

| Situation | Typical approach | Tradeoff / caveat |
| --- | --- | --- |
| Same engine, compatible versions, manageable size | Native replication or managed online migration (for example logical/physical replication, SQL Server AG/replication, or a cloud database migration service) | Feature/version, extension, collation, identity/sequence, DDL and network compatibility must be proven. |
| Cross-engine or managed target | Assessment + full load + CDC from a migration service/tool, followed by application compatibility work | Some DDL, procedures, triggers, large objects, sequence state, collations, and transaction ordering need manual conversion/reconciliation. |
| Small data set / low change rate | Consistent backup/restore plus a short write freeze and DNS/config cutover | Simpler and safer but has a planned maintenance window proportional to restore/validation duration. |
| Payment/order ledger | Same engine, single writer, replayable outbox, strict reconciliation, explicit write fence | Prefer a controlled write pause and exact reconciliation over accepting split-brain writes or duplicate payments. |

Potential tools include native database replication and managed migration products such as AWS Database Migration Service or Azure’s supported migration tooling. Verify current engine/version/features, service availability, cutover semantics, and deprecation status before selecting a tool. EF migrations describe schema evolution; they are **not** a live data replication or server-migration tool.

## Prepare (weeks/days before)

1. **Inventory:** source/target engine+version, schema, extensions, collations/time zones, roles, grants, jobs, triggers, sequences, large objects, CDC, encryption, network paths, size, growth, write rate, long transactions, and consumers.
2. **Classify and protect:** data owner, PII/payment scope, residency, retention, encryption/key access, audit, backup retention, and who can view/move data. Use a non-production copy with redacted/synthetic data for rehearsal.
3. **Choose compatibility:** define target schema and provider-specific migration. Deploy an expand change that old and new code can both read/write; avoid a destructive rename/drop while old binaries or replicas still exist.
4. **Capacity-test target:** storage/IOPS, CPU/memory, connection limits, replica lag under peak load, index build time, network throughput, query plans, pool sizing, HA/failover limits, and cost.
5. **Backup/restore:** take a protected source backup and restore it to a disposable environment. Verify encryption, checksums, point-in-time recovery, roles, and measured restore time.
6. **Access:** create a least-privilege migration principal; keep migration/owner credentials separate from the application DML principal. Store connection data in the platform secret manager; do not put it in tickets, shell history, Terraform outputs, or logs.
7. **Observability/runbook:** capture baseline latency/error/throughput and replication lag; predefine abort thresholds, owner/approver, command operator, communication, rollback conditions, and final verification queries.
8. **Rehearse:** run the complete process with representative volume/change rate, including pauses, partial failure, cutover, rollback, and cleanup. Record actual durations and adjust the maintenance window.

## Migration execution (full load + CDC)

### A. Prepare target

- Provision target in the intended region/network/HA configuration; private endpoint/firewall rules should allow only migration and application subnets.
- Create schema/indexes using reviewed provider-specific migration scripts or the migration bundle. Validate target constraints before full load; handle duplicate/invalid source rows before adding unique indexes.
- Create target principals/roles/secrets and validate TLS/certificate verification. Do not copy source superuser credentials.
- Configure CDC/replication from a consistent snapshot/LSN/SCN position before starting the full load. Record that position and source timezone/sequence state.

### B. Full load and change capture

- Start a transactionally consistent full copy with source change capture at the same snapshot point. For large objects, copy blobs separately and verify checksums.
- Keep the source as the **only writer**. Do not dual-write from two application versions unless a proven idempotent reconciliation design explicitly requires it.
- Monitor source impact, target capacity, error/reject tables, task/replication lag, long transactions, skipped tables, and data-type conversions.
- Validate counts, key ranges, per-table aggregates, sampled row hashes, orphan/duplicate checks, sequence/identity high-water marks, and critical query outputs. Compare business totals (orders/payment minor units, balances, inventory) rather than only row counts.

### C. Compatibility deployment

- Deploy code that can run against the compatible old/new schema without switching authority yet.
- Test reads against target in shadow mode using redacted results; do not make both copies authoritative or expose shadow data to customers.
- Pause/hold schema changes and batch jobs that create unreplicated side effects. Reduce connection pools and pre-warm the new target.

### D. Cutover

1. Announce the change and enter the agreed write-fence/maintenance state. Queue or reject new commands with a clear retry response; drain in-flight transactions and message consumers.
2. Record the final source log position and wait until target replication lag reaches the approved threshold (normally zero for a strict cutover). Check CDC errors/rejected rows.
3. Reconcile critical totals/unique keys and sequence state one last time. If any mismatch exceeds the preapproved threshold, **abort before enabling target writes**.
4. Fence the old source writer (network/role revoke/application write flag). Promote the target exactly once; verify the former writer cannot accept writes.
5. Update the secret/connection endpoint via managed configuration, restart/roll the application to refresh pools, and enable writes only on the new primary. Keep health checks aware of the active writer.
6. Smoke-test create/read/update with synthetic canary data, domain invariants, authorization, jobs/outbox, and latency. Confirm CDC stopped only after all consumer offsets are recorded.
7. Reconcile a second time and observe errors, saturation, connection counts, replication, payment/outbox delays, and SLOs through the agreed observation window.

## Rollback and recovery

- Before target writes are enabled, rollback is normally traffic back to the source after validating it is still current.
- After target writes begin, switching back to the source without reverse replication loses target writes. Either keep the target primary and forward-fix, or use tested reverse CDC/reconciliation with a second controlled cutover. Never “just change DNS back.”
- If replication lag/data checks fail, keep writes fenced, retain source and logs, repair or restore the target, and communicate the revised RTO. Do not discard the only authoritative copy.
- Preserve source backups/replicas for the approved rollback period, then retire only after owner/compliance approval and secure data-retention procedures.
- A regional disaster failover additionally requires writer fencing, region promotion, traffic and identity/secret reachability, webhook/event replay, and failback; it is not identical to a planned migration.

## Provider-specific checks

- **PostgreSQL:** extensions/versions, collation/ICU/locale, `search_path`, roles/grants, sequences, generated/identity columns, large objects, logical replication limits, DDL changes during CDC, timezone, vacuum/analyze and indexes after load.
- **SQL Server:** compatibility level, collation, SQL Agent jobs, logins/SIDs, linked servers, CDC/replication/AG support, identity values, temporal/ledger features, encryption/TDE keys, stored procedures and edition/licensing.
- **Cross-engine:** decimal/money and integer-minor-unit conversions, UUID/GUID representation, timestamp/time zone semantics, case sensitivity/unique indexes, JSON operators, null/default semantics, reserved words, query plan differences, and migration ordering.
- **Cloud:** private endpoint DNS, subnet/NSG/security-group rules, TLS trust, managed identity/secret access, connection pool/egress, quotas, backups/PITR, replica endpoint behavior, region availability, and provider-specific failover automation.

## Acceptance checklist

- [ ] Approved source/target, window, RPO/RTO, consistency/abort thresholds, and accountable operator.
- [ ] Tested backup restore, migration/backfill, CDC lag and stop, reconciliation, target HA, rollback/forward-fix, and data cleanup.
- [ ] One fenced writer throughout; all writes and outbox/consumer offsets accounted for.
- [ ] Critical totals, constraints, sequences, sampled hashes, PII access, and TLS checked.
- [ ] Application pools refreshed, health/SLO checks green, error/latency/lag dashboards watched, and customer/ops communication complete.
- [ ] Runbook, audit evidence, new secret rotation, source retention, and decommission approval recorded.

## References

- [AWS DMS best practices](https://docs.aws.amazon.com/dms/latest/userguide/CHAP_BestPractices.html)
- [Azure Database Migration Service](https://learn.microsoft.com/en-us/azure/dms/)
- [PostgreSQL logical replication](https://www.postgresql.org/docs/current/logical-replication.html)
- [SQL Server migration guidance](https://learn.microsoft.com/en-us/data-migration/sql-server/overview)
- [Expand/contract database changes](https://martinfowler.com/bliki/ParallelChange.html)