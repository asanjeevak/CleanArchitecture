# ADR 0001: Keep the initial product as a modular monolith

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

The requested example combines customer, catalog, stock reservation, and order snapshots. Checkout needs an immediate all-or-nothing result for inventory and the order record. The team has not supplied independent team ownership, distinct availability targets, or scale measurements that require separate processes.

## Decision

Ship one API/container with inward dependency boundaries and module-owned use cases. Keep Domain/Application free of cloud SDKs and transport concerns. Maintain a separate microservice reference solution under `microservices/` only after the architecture knowledge base is complete; it is an exploration of service boundaries, not a claim that the deployed monolith should immediately be decomposed.

## Consequences and tradeoffs

- **Benefit:** One process and one relational transaction make checkout, cancellation, local debugging, and deployment easier to reason about.
- **Cost:** API modules scale and release together; module boundaries rely on code review and dependency rules rather than network isolation.
- **Not chosen:** Starting with distributed services would require remote failure handling, identity propagation, service discovery, cross-service consistency, observability, and multiple deployables before a measured need exists.
- **Migration trigger:** A bounded capability has independent team ownership, materially different SLO/scale, or a separately governed data lifecycle. Split only that capability and define its API/events, outbox, idempotency, saga/compensation, ownership, and operations before moving tables.