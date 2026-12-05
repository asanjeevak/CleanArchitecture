# Cross-domain software delivery skills

This registry is a reusable starting point for software in any business domain. It favors evidence, tradeoffs, small validated changes, and operator ownership over architecture fashion. Follow the skill(s) relevant to the request; do not execute every checklist for a small change.

## On-demand skills

| Skill | Use for |
| --- | --- |
| [Requirements analysis](.claude/skills/requirements-analysis/SKILL.md) | Discovery, domain vocabulary, acceptance criteria, NFRs, assumptions, and estimate-ready vertical backlog. |
| [Architecture and capacity](.claude/skills/architecture-capacity/SKILL.md) | Architecture-kind selection, C4/HLD/LLD, ADRs, capacity, failure modes, and scale/recovery tradeoffs. |
| [Secure software delivery](.claude/skills/secure-software-delivery/SKILL.md) | Threat model, implementation/review, automated test pyramid, SAST/DAST/SCA, CI/CD, IaC, and release gates. |
| [Data engineering](.claude/skills/data-engineering/SKILL.md) | Data products, pipelines, contracts, quality, lineage, replay/backfill, privacy, and operations. |
| [AI, MCP, and RAG](.claude/skills/ai-mcp-rag/SKILL.md) | Decide whether AI is justified and safely design inference endpoints, retrieval, tools, evaluation, and governance. |

## Default delivery path

1. **Understand:** identify user, outcome, domain rules, current behavior, data owner/classification, integrations, and acceptance examples.
2. **Specify:** capture in-scope/out-of-scope, requirements, nonfunctional targets, assumptions, risks, dependencies, and open decisions. Define how success/failure will be observed.
3. **Explore:** inspect repository boundaries and existing patterns. For material decisions, compare viable options and record an ADR, quality-attribute tradeoff, and revisit trigger.
4. **Design:** choose the smallest suitable architecture. Write HLD (components, boundaries, protocols, deployment, trust/data flow), LLD (contracts, state/data model, failure paths, tests), C4 views, and sequence diagrams proportional to risk.
5. **Plan:** create epics → features → vertical user stories → engineering tasks. Each story has user value, acceptance criteria, dependencies, test evidence, security/data implications, and a clear completion definition.
6. **Estimate:** let the delivery team estimate relative size/uncertainty. Use a consistent small scale (for example 1, 2, 3, 5, 8, 13); split work that is too uncertain/large, spike unknowns, track confidence/dependencies, and do not convert points to person-hours or rank individuals by velocity.
7. **Implement:** make one thin, reviewable slice; follow local style; keep abstractions at genuine boundaries; validate inputs and errors; propagate cancellation/timeouts; protect data invariants; update docs/tests/IaC with the behavior.
8. **Review and verify:** inspect the diff; run unit/domain, integration/provider, API/component, UI, and end-to-end tests proportional to risk. Add negative, boundary, concurrency, retry, cancellation, and authorization tests where relevant.
9. **Ship:** build once, create a traceable immutable artifact/SBOM, run CI security gates, stage database migrations, use protected approvals/least privilege, health-check, smoke-test, and maintain rollback/forward-fix.
10. **Operate and learn:** define SLI/SLO/error budget, alerts/runbooks, ownership/on-call, cost, backups/restore, RTO/RPO, privacy retention, capacity forecasts, incident review, and a prioritized improvement backlog.

## Architecture selection map

| Architecture | Good pressure signal | Key tradeoff to state |
| --- | --- | --- |
| Layered / Clean / Hexagonal | Testable business rules and replaceable adapters | More structure/types; unnecessary if the code has no meaningful boundary. |
| Modular monolith | One product/team, shared transactions, evolving boundaries | Shared release/scale; enforce modules and ownership in code. |
| Microservices | Independent teams/SLOs/deployment/data lifecycle are proven | Network failure, eventual consistency, service contracts, observability and on-call tax. |
| Event-driven | Decoupling, fan-out, burst absorption, replay | Ordering/duplicates, schema evolution, DLQ/replay, and delayed visibility. |
| Serverless | Bursty short tasks and managed scaling reduce toil | Cold starts, execution limits, vendor coupling, and sustained-load cost. |
| CQRS | Read/write models or scale patterns diverge measurably | Duplicate state and projection consistency; command/query handlers alone are not CQRS. |
| Event sourcing | Reconstructable history is a hard product/audit need | Event evolution, replay/projections, and specialist operations. |
| Data lake / lakehouse | Governed analytics across many large sources | Data quality/catalog/lineage, privacy, and platform operating cost. |
| Global cells | Data sovereignty, latency, or blast-radius mandates regions | Replication, routing, upgrade/failover and reconciliation complexity. |

Architecture recommendations should compare correctness, latency, throughput, availability, recovery, security, cost, team capability, migration/exit path, and failure modes. A diagram without ownership, decisions, or tradeoffs is not an architecture decision.

## Requirement and backlog quality

- Use actor → goal → trigger → main flow → alternate/failure flows; define ambiguous business terms in a glossary.
- State functional acceptance examples and approved NFR values (latency percentiles, peak volume, uptime, RTO/RPO, privacy, retention, accessibility, localization, and cost). Do not invent targets; mark unknowns as owner decisions.
- Prefer vertical stories that produce observable user value. Add technical tasks for migrations, observability, security, data quality, runbooks, and IaC explicitly rather than hiding them.
- Estimate uncertainty honestly: size the unknown, run a time-boxed spike, list assumptions, split, and re-estimate when evidence changes. No point-to-hour conversion or cross-team velocity comparisons.

## Capacity, resilience, and global availability

- Measure workload shape (average/peak/bursty arrivals, payload, concurrency, read/write mix, background work, growth, regions, and dependency quotas).
- Estimate `peak rate = measured average × documented peak factor`; benchmark safe per-replica rate at the agreed p95/p99/error SLO; size with `ceil(peak / tested safe rate)` plus explicit zone/region failure headroom.
- Budget database connections, queue depth/lag, CPU/memory, I/O, network egress/NAT, identity/email/SMS/provider limits, and cost across autoscaled replicas and migration/worker jobs.
- Define dependency timeouts/deadlines, bounded retries with jitter, circuit breakers, backpressure, idempotency, graceful degradation, health semantics, and restore/replay.
- Global traffic routing is not global data correctness. Decide active-active vs warm/active-passive, read/write ownership, replication lag/RPO, conflict policy, DNS/Front Door health detection, failback, payment webhook idempotency across regions, and failover tests.
- Never promise 100% availability. Choose an attainable SLO, budget degraded dependencies, and publish recovery objectives. A third-party gateway can be unavailable even when the API is healthy.

## Data-store and pipeline design

Choose per module/service from actual access patterns and authority:

- Relational SQL for joins, constraints, transactions, and flexible querying.
- Documents for self-contained, variable-shape aggregates with bounded cross-document consistency.
- Key-value stores for known high-rate point lookups/partition keys.
- Search indexes for text/facets; caches for rebuildable low-latency values; object storage for large binary data; time-series/analytical systems for append-heavy measurement/query needs; graph stores for traversal-heavy relations.

Every pipeline names data producer/owner and consumer, contract/schema version, classification/residency/retention, freshness, idempotency key, event time/watermark, retry/DLQ/replay, quality/reconciliation checks, lineage, access controls, alerts, cost, and deletion/backfill process. Treat search/cache/vector projections as rebuildable derived data. See [data-store tradeoffs](docs/data-store-tradeoffs.md).

## Implementation, review, and verification

- Apply SOLID when it preserves a real responsibility boundary; DRY when duplicated knowledge is genuinely coupled; YAGNI when a hypothetical feature has no acceptance need. Keep validation, error handling, security, accessibility, and data-integrity requirements non-negotiable.
- Review interface contracts, authorization, data ownership, schema/indexes, concurrency, cancellation/timeouts, error mapping, observability/redaction, migration compatibility, dependency risk, and rollback.
- Test domain rules as unit tests; adapters/persistence against disposable real providers; service boundaries with contract/integration tests; UI components; and the smallest critical end-to-end journeys. Avoid test doubles for behavior that depends on a provider.
- CI should restore/build/lint/test, generate SBOM, audit dependencies (SCA), run SAST/secret scan, validate/plan IaC, scan built images, execute safe DAST against owned ephemeral deployments, and publish expiring reports.
- Failures are evidence to investigate, not gates to disable. Fix defects or record an owner-approved, time-limited exception with a recheck date.

## Release, deployment, and change management

Treat release as a controlled transition of code **and** data, not merely a successful build:

- Before release, freeze the scope and identify service/data owners, consumers, dependency versions, feature flags, privacy/security impact, migration sequence, maintenance constraints, and customer communications. Link every acceptance criterion to test or operational evidence.
- Build one immutable artifact per source revision. Record the commit and digest; generate an SBOM/provenance; scan source, dependencies, secrets, container images, and IaC; sign/attest artifacts when the organization supports it. Promote that artifact rather than rebuilding separately in each environment.
- Use protected CI environments, short-lived workload identity, least-privilege deploy roles, reviewed IaC plans, required approvals, concurrency controls, and audit trails. Never place production secrets in repository variables when a managed secret store/federated identity is available.
- Deploy schema changes as reviewed jobs with a dedicated identity and explicit target. Prefer expand → deploy compatible code → backfill/reconcile → observe → contract; bound lock time and batch size, make jobs restartable/idempotent where possible, and test restore/rollback on disposable data before production.
- State rollback versus roll-forward behavior before rollout. Revert code only when it remains compatible with the new schema and external side effects; use compensating actions/reconciliation for irreversible payments or data changes.
- Roll out progressively (canary, ring, or blue/green) when the platform supports it. Gate advancement on readiness, error rate, latency, saturation, business invariants, queue lag, and dependency health—not process liveness alone.
- Define abort thresholds, observation window, decision-maker, customer impact, and rollback command before starting. Ensure the previous artifact, configuration, and data-recovery path remain available for the agreed recovery window.
- After release, verify one representative end-to-end business flow and negative authorization/error paths; inspect structured logs, traces, metrics, queues/DLQs, and data reconciliation. Confirm alerts and on-call ownership, then communicate outcome and residual risk.
- Close the change with a release record (version, digest, commit, migration, approvals, tests, SLO observations, follow-up owner/date). Review incidents without blame and convert systemic causes into tracked actions.

### Release exit criteria

- Acceptance tests and required quality/security gates pass; unresolved findings have an explicit, time-limited risk acceptance from the accountable owner.
- Operational readiness is reviewed: runbook, dashboards/alerts, support ownership, quotas/capacity, backup/restore, RTO/RPO, dependency failure behavior, and incident/rollback procedure.
- Privacy, retention/deletion, data residency, accessibility, localization, and customer communications are approved for the target environment.
- Infrastructure and migration plans are reviewed against the intended account/subscription, region, environment, and cost envelope; production state is never inferred from local Compose success.
- Deployment can be stopped safely and its result is observable; post-deploy checks prove the business invariant, not only that containers returned HTTP 200.

## Payments, communication, and notification systems

- Use hosted/tokenized gateway UI; never receive/store PAN, CVV, UPI PIN, or online-banking credentials. Keep gateway API keys in server-side secret stores and scope them to the smallest role.
- Treat redirects as UX only. Verify provider webhooks over the **raw body**, check signature/timestamp or provider rules, enforce replay/idempotency using a durable event inbox, and reconcile indeterminate gateway timeouts from provider state.
- Model payment as a durable state machine (created, pending, authorized/captured, failed, refund pending/refunded, disputed/chargeback); store integer minor units, currency, gateway refs, order refs, event IDs, and audit timestamps. Do not equate API success with settlement.
- Stripe and Razorpay have different APIs, idempotency support windows, signature headers, UPI eligibility, refund/settlement/dispute behavior, and merchant/account rules. UPI is a rail/method through an eligible provider; it is not a new acquiring gateway. Verify current provider docs and local regulation.
- Write notification intents to an outbox in the same transaction as the business event; deliver asynchronously with bounded retries, dedupe, DLQ, templates, locale/consent/preferences, bounce/delivery telemetry, rate limits, and PII minimization. Notification failure must not undo a paid order.
- Use provider adapters: local console/test doubles, AWS SES/SNS or another approved provider, Azure Communication Services Email/SMS or another approved provider. Keep templates/events provider-neutral; manage sender/domain verification and country-specific SMS registration outside code.

## MCP, RAG, and inference endpoints

Use the [AI/MCP/RAG skill](.claude/skills/ai-mcp-rag/SKILL.md). Distinguish model inference from retrieval and tools:

- First compare deterministic code/search with an LLM; document user benefit, allowed data, model/region, latency/cost budget, acceptance/evaluation, human oversight, and rollback.
- For an inference endpoint, place a provider adapter behind an application interface; use workload identity where possible, HTTPS endpoint allowlist, short timeouts, token/size/concurrency quotas, bounded retries/circuit breaker, response schema validation, redacted telemetry, and a non-AI fallback. AWS Bedrock and Azure AI Foundry/Azure OpenAI are separate deployment adapters; never embed their keys in a browser.
- For RAG, ingest only approved documents, preserve source ACL/tenant metadata before retrieval, version parser/chunker/embedding/index, cite source IDs, support reindex/deletion/replay, and evaluate retrieval relevance, grounding, abstention, leakage, injection, and stale documents with a fixed set.
- For MCP, expose narrow allowlisted tools/resources with scoped OAuth, schema validation, rate/time limits, output sanitization, audit, and explicit human approval for writes or irreversible actions. Never expose raw shell, SQL, filesystem, or cloud-admin tools to an untrusted model.
- Do not connect this repository to a live model, vector DB, payment sandbox, or notification account without approved test data/credentials and explicit acceptance criteria.

## Agents, subagents, hooks, and human ownership

- Use the read-only agents in [`.claude/agents`](.claude/agents/) for requirements, architecture, security, test, data, and AI reviews. Delegate narrow questions; primary engineer owns edits, integration, test execution, and decision.
- Skills in [`.claude/skills`](.claude/skills/) are on-demand checklists, not mandatory ceremony. Use the smallest relevant subset.
- The committed Claude hook only runs `git diff --check` after edit/write tools; it is fast and non-destructive. Put expensive checks in CI, not every edit.
- Do not let hooks/delegated agents deploy, access production data/secrets, mutate cloud state, or auto-approve their own output. Require a human owner and protected CI deployment environment.

## Authoritative references

- [Anthropic Claude Code memory](https://docs.anthropic.com/en/docs/claude-code/memory), [subagents](https://docs.anthropic.com/en/docs/claude-code/sub-agents), [skills](https://docs.anthropic.com/en/docs/claude-code/skills), [hooks](https://docs.anthropic.com/en/docs/claude-code/hooks), [MCP](https://docs.anthropic.com/en/docs/claude-code/mcp)
- [C4 model](https://c4model.com/), [Architecture Decision Records](https://adr.github.io/), [Scrum Guide](https://scrumguides.org/scrum-guide.html)
- [NIST Secure Software Development Framework SP 800-218](https://csrc.nist.gov/pubs/sp/800/218/final), [OWASP ASVS](https://owasp.org/www-project-application-security-verification-standard/), [OWASP Top 10](https://owasp.org/www-project-top-ten/)
- [SLSA supply-chain levels](https://slsa.dev/spec/v1.1/), [OpenSSF Scorecard](https://scorecard.dev/), [GitHub Actions security hardening](https://docs.github.com/en/actions/security-for-github-actions/security-guides/security-hardening-for-github-actions)
- [Google SRE Workbook](https://sre.google/workbook/table-of-contents/), [Google SRE production readiness](https://sre.google/sre-book/reliable-product-launches/), [Kubernetes deployment strategies](https://kubernetes.io/docs/concepts/workloads/controllers/deployment/)
- [AWS Well-Architected Framework](https://docs.aws.amazon.com/wellarchitected/latest/framework/welcome.html), [Azure Well-Architected Framework](https://learn.microsoft.com/en-us/azure/well-architected/), [OpenTelemetry](https://opentelemetry.io/docs/what-is-opentelemetry/)
- [MCP security best practices](https://modelcontextprotocol.io/specification/draft/basic/security_best_practices), [AWS data store selection](https://aws.amazon.com/blogs/database/which-aws-database-should-you-use/), [Azure data-store decision guide](https://learn.microsoft.com/en-us/azure/architecture/guide/technology-choices/data-stores-getting-started)
- [Stripe webhooks](https://docs.stripe.com/webhooks), [Stripe idempotent requests](https://docs.stripe.com/api/idempotent_requests), [Stripe UPI](https://docs.stripe.com/payments/upi), [Razorpay webhook signature validation](https://razorpay.com/docs/webhooks/validate-test)