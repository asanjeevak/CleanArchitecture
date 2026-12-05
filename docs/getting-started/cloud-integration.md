# Cloud integration guide

## Shared application contract

AWS/Azure do not change Domain or Application. Regional stamps supply the same runtime keys:

| Setting | Meaning | Secret? |
| --- | --- | --- |
| `Database__Provider` | `SqlServer` or `PostgreSql`; one engine per deployment | No |
| `ConnectionStrings__DefaultConnection` | Full managed database connection string | **Yes** |
| `Authentication__Authority` | HTTPS issuer URL | No |
| `Authentication__Audience` | API resource audience | No |
| `Authentication__ClientId` | Public SPA client ID | No |
| `Authentication__Scopes` | Space-delimited OIDC and API scopes | No |
| `Authentication__Resource` | Optional resource-binding parameter for Cognito | No |

Never put credentials in `appsettings.json`, Terraform variables/state outputs, build args, browser bundles, logs, screenshots, or sample `.tfvars`. Use provider-managed secret references/workload identity. The SPA `/app-config.json` intentionally contains public settings only.

## Before applying IaC

1. Select the DB engine and cloud service based on query/consistency, regional footprint, HA/backup, licensing, restore objectives, team capability, cost, and exit plan. See [data-store tradeoffs](../data-store-tradeoffs.md).
2. Provision/validate private VPC/VNet, private database networking, NAT/service endpoints, allowed egress, regional app subnets/environment, registry, logs, key vault/secret, custom DNS, TLS certificate, and data residency.
3. Configure CI OIDC federation and least-privilege deploy roles; protect production environments with required approvals. Avoid long-lived cloud access keys.
4. Configure identity callback/logout origins and API audience/scopes. Identity setup must be reviewed by the tenant/account owner.
5. Use encrypted remote Terraform state with locking and a separate state/key per environment/region. Run `terraform fmt -check`, `terraform validate`, policy scan, and a reviewed plan. Do not apply a plan from a developer workstation to production.
6. Publish an immutable image digest; apply reviewed provider migrations as a one-shot job; deploy API/worker; validate readiness, payment/webhook and notification probes; then shift traffic.

## Availability model

The current AWS/Azure Terraform folders are **regional deployment templates**, not a claim that one region is globally available. Add a global traffic edge (AWS Route 53/ARC or Global Accelerator; Azure Front Door/WAF) only after at least two regional stamps, database replication/promotion, identity reachability, queues, webhook ingress, keys/secrets, DNS/TLS, alerts, and failback have been tested. Multi-region billing and duplicated managed resources are significant.

For checkout/payment data, use active-passive or warm standby with one fenced write leader. A global DNS/edge failover does not promote or reconcile the database, and it cannot make Stripe/Razorpay/UPI available. Choose and publish SLO/RTO/RPO; fail closed on ambiguous payment state and reconcile from the provider. See [payments, notifications, and global resilience](../architecture/payments-notifications-global.md).

## Provider-specific guides

- [AWS ECS, Cognito, database, and regional DR](aws.md)
- [Azure Container Apps, Entra ID, database, and regional DR](azure.md)

## Cost and production safety

The examples expect an existing database, network, registry, and some logging/secret resources to avoid silently creating expensive stateful services. Managed SQL, load balancers, Container Apps environments, NAT, Front Door, inter-region replication, SMS, and email all incur cost/quotas. Use a disposable non-production account/subscription, budget alerts, retention limits, and teardown runbooks. Never run `terraform destroy` against a shared/prod state without explicit owner approval and a recovery plan.