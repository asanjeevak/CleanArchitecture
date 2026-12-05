# Azure integration

## Regional template contents

`deploy/azure` is a regional Azure Container Apps + Microsoft Entra template. It creates API/SPA app registrations and delegated scopes, a system-assigned managed identity, an API Container App with external HTTPS ingress and health probes, and a manual Container Apps Job for provider-selected EF migrations. The runtime references a Key Vault connection-string secret and an existing Container Registry image.

The template expects an existing resource group, Container Apps environment (preferably VNet-integrated), ACR, Key Vault, managed database, TLS/custom domain/edge, and network policy. It intentionally does not create an Azure SQL or PostgreSQL server, VNet, Front Door/WAF, Event Grid/Service Bus, email sender/domain, SMS sender, or cost/alert plan.

## Prerequisites and identity

- Azure subscription and tenant with permission to create Container Apps resources, Entra app registrations/service principals/scopes, and narrowly scoped role assignments. Tenant admin consent may be required before delegated scopes are usable.
- Terraform 1.6+, `az` CLI for non-production authentication, encrypted/locked `azurerm` state storage, and GitHub Actions OIDC federated credentials for production CI.
- Existing region-specific VNet-integrated Container Apps environment, ACR, Key Vault, and private SQL Server/PostgreSQL endpoint. Ensure the container app/job subnet can reach DB/Key Vault/registry/monitoring using private endpoints or approved egress.
- Store only the full database connection string in Key Vault; Terraform receives the versionless secret URI, never the secret value.

Entra resources separate an API app registration (audience + delegated scopes) and a public SPA registration (authorization-code redirect URIs, no client secret). Validate the API audience, client ID, issuer/tenant, scope consent, and exact production callback/logout URLs with the tenant owner. Assign API permissions to approved user/group identities; do not make a public registration equivalent to business authorization.

## First regional deployment

1. Provision the private data service: Azure Database for PostgreSQL or Azure SQL, networking/firewall/private endpoint, encrypted backups, HA/failover and an application database user with only DML access. Keep schema-owner permissions for the migration job alone.
2. Push a versioned immutable image to ACR. Configure a separate remote Terraform state per environment/region and supply the environment, registry server, Key Vault IDs/secret URIs, database provider, OIDC tenant, audience/API scopes, and web origin via private CI variables.
3. Run `terraform fmt -check`, initialize the secured backend, validate, and review the plan. Apply through an approved protected environment using OIDC; review Entra app permissions/consent before accepting them.
4. Run the Container Apps migration Job with `Database__Provider=SqlServer` or `PostgreSql`; inspect exit status/logs and database migration history. Run this before routing the new API revision.
5. Deploy the API revision. Verify ingress is HTTPS-only, `/health/live` and `/health/ready`, Entra PKCE login, audience and scopes, DB connectivity, authorization failures, provider webhooks, and rollback.

The Container App's managed identity needs only ACR pull and Key Vault secret-read rights. Keep the database private and restrict inbound traffic to the app/job network. Avoid broad Contributor/Owner roles for the runtime. Use log redaction and retention that comply with customer/payment data policy.

## Payments and notifications

For Stripe/Razorpay, store distinct test/live API and webhook secrets in Key Vault. Configure provider webhook endpoints to the active global edge, verify each endpoint's raw-body signature, and keep webhook idempotency/reconciliation state in the Payment service database. UPI availability depends on the provider account, currency/region, supported client flow, and merchant configuration; do not enable it from a generic feature toggle alone.

Use a separate Notification service/worker with Azure Service Bus queue + DLQ. Configure Azure Communication Services Email custom domain/SPF/DKIM verification, SMS sender/region/legal registration, current quota, opt-in/opt-out, and delivery/bounce reporting. ACS limits can be low initially and may require a reviewed quota increase; queue and rate-limit rather than assuming unlimited throughput.

## Global deployment and disaster recovery

The current Azure deployment template is one regional stamp. For global traffic, deploy a second regional stamp, add Azure Front Door/WAF origin group with health probes and only-Front-Door ingress, and choose active-passive or active-active routing based on state consistency. For payment writes, keep one active database writer: Azure SQL Failover Groups or a PostgreSQL cross-region replica/backup plan require explicit RPO and promotion behavior. Do not route writes to a lagging read replica.

Zone-redundant PostgreSQL HA protects a regional zone failure; cross-region replication/geo-restore addresses a different outage scope and can have lag/data-loss tradeoffs. Test replica promotion, managed identity/secret reachability, webhook delivery, queue replay, Front Door health detection, DNS/certificate coverage, failback, and restore. Front Door alone does not make the database or third-party gateways globally available.

See [Azure Container Apps Well-Architected guidance](https://learn.microsoft.com/en-us/azure/well-architected/service-guides/azure-container-apps), [Azure Front Door multi-region design](https://learn.microsoft.com/en-us/azure/architecture/web-apps/guides/multi-region-app-service/multi-region-app-service), [PostgreSQL HA](https://learn.microsoft.com/en-us/azure/postgresql/high-availability/concepts-high-availability), and [payments/global resilience](../architecture/payments-notifications-global.md).