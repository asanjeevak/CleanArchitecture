# AWS integration

## Regional template contents

`deploy/aws-foundation` provisions a regional multi-AZ VPC, public/private subnets, NAT gateways, interface/S3 VPC endpoints, and an ingress-closed database security group. `deploy/aws` provisions a regional ECS Fargate API service behind an HTTPS ALB, target-group readiness probe, task security group, log group, scaling target, least-privilege task execution policy for a Secrets Manager connection string, Cognito user pool/resource server/public SPA client, and a separate migration task definition. `deploy/aws-global` adds CloudFront, a CloudFront-scope WAF, TLS/security headers, Route 53 aliases, and A/AAAA failover records across two regional ALBs.

The foundation creates the VPC/subnets but **expects** the account owner to supply a managed SQL Server/PostgreSQL database, Secrets Manager secret with the full connection string, container image/registry, public Route 53 zone, ACM certificates, and organization-specific budgets/alerts. It does not create an RDS database, ECR repository, multi-region database replication, Cognito user records, or merchant accounts.

## Prerequisites and inputs

- AWS CLI/credentials for a disposable non-production account; production should use GitHub Actions OIDC and protected environments rather than local keys.
- Terraform 1.6+ and an encrypted, locked remote S3 state bucket managed outside this stack.
- VPC with at least two public ALB subnets and two private Fargate subnets, routes/NAT or required VPC endpoints for ECR, CloudWatch Logs, and Secrets Manager.
- Existing managed database in private subnets. Permit the task security group to access only port `1433` for SQL Server or `5432` for PostgreSQL. Provide an ARN for a Secrets Manager secret whose value is the connection string.
- An ECR image URI, regional ACM certificate for the ALB origin hostname, a second regional certificate/ALB for standby, a us-east-1 ACM certificate for CloudFront, unique Cognito hosted-domain prefix, HTTPS API resource identifier URI, storefront HTTPS origin, and Route 53 public zone.

Required regional variables: `aws_region`, `image_uri`, `vpc_id`, `public_subnet_ids`, `private_subnet_ids`, `certificate_arn`, `database_security_group_id`, `database_secret_arn`, `cognito_domain_prefix`, `api_identifier_uri`, and `web_origin`. Choose `database_provider=SqlServer`/port `1433` or `PostgreSql`/port `5432`. Keep the `.tfstate` remote, encrypted, access-controlled, and separate per environment/region. The ALB security group allows CloudFront origin-facing prefix-list traffic by default; `public_cidrs` is an explicit exception, not the public default.

## First regional deployment

1. Apply `deploy/aws-foundation` in each region; record its VPC, public/private subnet, and database security-group outputs. Create/validate the private database and secret, ECR repository, public hosted zone, and remote state. For PostgreSQL, set `database_provider=PostgreSql` and `database_port=5432`.
2. Push a versioned immutable API image to ECR (or an image registry ECS can authenticate to); do not point production at `latest`.
3. Use a private `terraform.tfvars`/CI variables outside source control. Configure Terraform state backend and AWS credentials using OIDC where available.
4. Run `terraform fmt -check`, `terraform init`, `terraform validate`, review `terraform plan`, then apply through a protected deployment environment.
5. Create or update Cognito users through the approved identity-admin process. The Terraform template deliberately sets admin-only user creation; no shared default user is installed.
6. Run the migration task with the intended image and `Database__Provider` before promoting the new API task definition. Confirm migration exit code/logs and database backups first.
7. Verify `/health/live`, `/health/ready`, HTTPS ALB origin, Cognito Authorization Code + PKCE, API scope enforcement, checkout sandbox flow, signed provider webhook, DLQ/alerts, and rollback.
8. Apply `deploy/aws-global` only after both regional ALBs, certificates, Cognito config, DB promotion plan, and DNS have been reviewed. The CloudFront origin is the Route 53 failover name; `/assets/*` is cacheable because Vite emits content-hashed assets, while API, auth/config, and other paths use a caching-disabled policy and forward authorization headers.

The API tasks are private; the ALB accepts HTTPS only from CloudFront's managed origin-facing prefix list (unless an explicitly reviewed exception is added) and terminates origin TLS. Task SG ingress is limited to the ALB SG; database ingress is limited to the task SG. Ensure private task egress to registry/log/secret and approved gateway endpoints is available. If a custom KMS key encrypts the connection secret, add narrowly scoped decrypt permission and key policy.

## Cognito and payments

Terraform creates a public SPA OAuth client (`generate_secret=false`), API resource server, and customer/catalog/order scopes. The API validates the Cognito issuer and `api_identifier_uri` audience. Cognito resource binding is exposed as `Authentication:Resource`; the browser never receives an AWS secret. Cognito user-pool hosted login URLs, callback/logout URLs, supported regions, MFA policy, account recovery, abuse/rate controls, and user lifecycle must be reviewed before production.

For payment work, use a separate payment task/service and its own database/Secrets Manager secret. Use test-mode Stripe/Razorpay accounts first; verify exact webhook secret for each endpoint/environment. Use provider webhooks and reconciliation; do not treat Cognito sign-in, a browser return, or an API `200` from a gateway as settlement. UPI is enabled only when the merchant account/product/currency/region is eligible.

For notifications, provision SES sender/domain and production access, SNS/AWS End User Messaging registration/limits for SMS, SQS queues/DLQs, and CloudWatch alarms. Add consent, email bounce/complaint events, regional/country sender requirements, quotas, and cost alarms.

## Global deployment and disaster recovery

The regional stack is a **single-region stamp**; `deploy/aws-global` provides the CloudFront/Route 53 edge and failover wiring. Deploy the regional stamp in a second region with its own image rollout, VPC/subnets, secrets, database endpoint, and logs; apply global routing only after both ALBs/certificates and the data promotion runbook are ready. Route 53 evaluates ALB target health; the secondary must remain write-fenced (`write_enabled=false`) until its database is promoted, secrets/endpoint updated, and the operator enables writes. The API returns `503` and fails readiness while fenced. This prevents a healthy but read-only replica from receiving mutations.

CloudFront is not an API write failover mechanism by itself; the origin is a Route 53 failover hostname, and API responses are not cached. Route 53/ALB health transitions and CloudFront DNS/origin connection reuse have propagation delay, so callers must retry idempotently and the operator must confirm the new writer. Use an approved cross-region data plan such as Aurora Global Database or supported engine replication/restore; set/measure RPO/RTO and fence the former writer before promotion. Webhooks must resolve to the active writer, with event IDs and reconciliation durable across region changes.

Global edge routing by itself does not replicate the payment ledger or guarantee availability of Stripe/Razorpay, SMS, or email. See [payments/global resilience](../architecture/payments-notifications-global.md) and [AWS cross-region failover guidance](https://docs.aws.amazon.com/solutions/cross-region-failover-and-graceful-failback-on-aws).