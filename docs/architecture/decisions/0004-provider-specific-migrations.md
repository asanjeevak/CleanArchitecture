# ADR 0004: Ship provider-specific migration histories and run them as a deployment step

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

EF Core migrations encode provider-specific SQL and metadata. The SQL Server history already exists, while PostgreSQL uses a separate migration assembly. Automatically calling `Migrate()` during API startup would couple application availability to schema mutation, amplify replica races, and require elevated runtime privileges.

## Decision

Keep SQL Server migrations in `CleanArchitecture.Infrastructure` and PostgreSQL migrations in `CleanArchitecture.Infrastructure.PostgreSql`. Build an independent migration bundle for each provider into the container image. Run `deploy/run-migrations.sh` as an explicit one-shot task/job before API rollout; the normal API identity gets no schema-owner privilege.

## Consequences and tradeoffs

- **Benefit:** Each schema is reviewable and deployable in order, rollback/forward-fix is an explicit release action, and the long-running API can use a least-privilege application login.
- **Cost:** Two histories and two integration runs must be maintained; schema changes require provider-specific migration review.
- **Release rule:** Apply backward-compatible expand changes first, deploy code compatible with old/new schema, backfill explicitly, and contract only after old code is gone. Keep backups/restore plans and take a production snapshot before risky data migrations.
- **Not chosen:** Runtime startup migrations because they hide destructive changes in application deployment and make multi-replica rollout harder to control.