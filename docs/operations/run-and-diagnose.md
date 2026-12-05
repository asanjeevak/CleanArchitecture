# Run, persist, diagnose, and reclaim local resources

## Shared identity stack (start once)

The monolith and microservices use the same PostgreSQL-backed Keycloak realm. Start this separate Compose project before either business stack; it creates the shared `cleanarchitecture-identity` network and preserves Keycloak state in an external volume. Do not run a second Keycloak container against the same PostgreSQL volume.

There is no universal repository-shipped Keycloak username/password. On first initialization, choose the local bootstrap username and enter its password privately at the prompt; Keycloak stores it in the `master` realm. Portal sign-in is a separate user in the `cleanarchitecture` realm with the required `identity.*` role(s). Never assume `admin/admin`, read passwords from logs, or use the master bootstrap account as the portal user.

```powershell
function Set-LocalSecret {
    param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string]$Prompt)
    $secure = Read-Host $Prompt -AsSecureString
    $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { [Environment]::SetEnvironmentVariable($Name, [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer), 'Process') }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer); $secure.Dispose() }
}

$env:KEYCLOAK_ADMIN_USERNAME = 'admin'
Set-LocalSecret 'KEYCLOAK_ADMIN_PASSWORD' 'Enter a local-only Keycloak bootstrap password'
Set-LocalSecret 'KEYCLOAK_POSTGRES_PASSWORD' 'Enter the existing Keycloak PostgreSQL password (or choose one for a new volume)'
Set-LocalSecret 'KEYCLOAK_PROVISIONER_CLIENT_SECRET' 'Enter the stable provisioner secret from your local secret manager'
$env:KEYCLOAK_ALLOW_ADMIN_PASSWORD_GRANT = 'true' # Local first-bootstrap fallback only.
$env:KEYCLOAK_HOST_PORT = '8280'
$env:KEYCLOAK_POSTGRES_VOLUME_NAME = 'cleanarchitecture-microservices_keycloak_postgres'
docker volume inspect $env:KEYCLOAK_POSTGRES_VOLUME_NAME
docker compose -f compose.identity.yml up -d
docker compose -f compose.identity.yml ps
docker compose -f compose.identity.yml logs --tail 100 keycloak keycloak-postgres
```

If the volume does not exist, stop and confirm that there is no prior identity state to preserve before creating it with `docker volume create $env:KEYCLOAK_POSTGRES_VOLUME_NAME`. On an existing volume, the database password must match the one used at initialization; changing the environment value does not rotate it. Likewise, Keycloak bootstrap environment variables do not reset an administrator password already stored in the database. Reuse the same provisioner secret on repeat runs; changing it is a credential rotation and requires the Admin API container to be restarted with the new value.

When Keycloak is healthy, seed/reconcile the realm through its supported Admin REST API:

```powershell
.\deploy\keycloak\bootstrap-admin.ps1
Remove-Item Env:KEYCLOAK_ALLOW_ADMIN_PASSWORD_GRANT -ErrorAction SilentlyContinue
Invoke-RestMethod -Uri 'http://localhost:8280/realms/cleanarchitecture/.well-known/openid-configuration'
```

This initializes the default clients, audiences, roles, scopes and catalog Authorization Services model in Keycloak PostgreSQL. The bootstrap prefers the existing provisioner client-credentials grant; password grant is allowed only when the explicit local-only flag is set for first bootstrap. `deploy/keycloak/realm.json` is not imported. The bootstrap admin belongs to the `master` realm; a portal operator is a separate `cleanarchitecture` user with explicitly granted `identity.*` roles. Confidential service-client creation is disabled in local Compose because `SecretStore:Provider=None`.

## Start the original monolith

The original monolith keeps its relational customer/catalog/order workflow; it does not call Stripe/Razorpay. Start the shared identity project above once, then select exactly one relational provider (both publish API port `8080`):

```powershell
Set-LocalSecret 'MSSQL_PASSWORD' 'Enter a local-only SQL Server password'
docker compose -f compose.yml --profile sqlserver up --build -d
docker compose -f compose.yml --profile sqlserver ps
```

For PostgreSQL, stop the first monolith profile before starting the other:

```powershell
docker compose -f compose.yml --profile sqlserver down
Set-LocalSecret 'POSTGRES_PASSWORD' 'Enter a local-only PostgreSQL password'
docker compose -f compose.yml --profile postgresql up --build -d
docker compose -f compose.yml --profile postgresql ps
```

The monolith uses `cleanarchitecture-monolith-ui` and `cleanarchitecture-monolith-api`; its routes continue to enforce OIDC scopes and do not claim Catalog Authorization Services enforcement. For a Vite dev server, use another terminal: `Set-Location frontend; npm ci; npm run dev` (port `5173`, proxies API/config to `8080`).

## Start the decomposed services

With the shared identity stack already started and bootstrapped, use local-only microservice credentials. The HMAC key must be at least 32 characters and must not be reused outside this compose stack.

```powershell
Set-LocalSecret 'MICROSERVICES_POSTGRES_PASSWORD' 'Enter a local-only microservices PostgreSQL password'
Set-LocalSecret 'MICROSERVICES_RABBITMQ_PASSWORD' 'Enter a local-only RabbitMQ password'
$env:MICROSERVICES_RABBITMQ_PASSWORD_URIENCODED = [uri]::EscapeDataString($env:MICROSERVICES_RABBITMQ_PASSWORD)
Set-LocalSecret 'MICROSERVICES_HMAC_KEY' 'Enter the stable local microservices HMAC key'
docker compose -f compose.microservices.yml up --build -d
docker compose -f compose.microservices.yml ps
```

Endpoints: Identity Portal `5174`, Keycloak `8280`, Catalog `8081`, Order `8082`, Payment `8083`, Notification health `8084`, Analytics `8085`, Customer `8086`, Identity Admin API `8087`, RabbitMQ UI `15673`, PostgreSQL `5433`, MongoDB `27018`. Open `microservices/Microservices.http` and use short-lived, user-supplied tokens. Catalog enforces `TokenPermissions` (default) or `RemoteDecision`; set `$env:CATALOG_AUTHORIZATION_MODE = 'RemoteDecision'` before starting Compose to select the second mode. For provider test mode, supply the `STRIPE_TEST_*` or `RAZORPAY_TEST_*` variables before starting; Demo mode needs no merchant credentials.

Create the first portal administrator through the Keycloak Admin Console in the `cleanarchitecture` realm and grant only the needed `identity.*` roles. Open `http://localhost:5174/`; the portal does not have a seeded username/password. For an optional non-admin demo user, create the account through the portal/API and assign only the required business roles such as `catalog-reader`; new accounts require `UPDATE_PASSWORD`, and the password-setup email action works only after SMTP is configured. Without SMTP, set a temporary local-only password through Keycloak Admin Console and require a change at first sign-in; never put it in a file, token, or log, and disable/delete the disposable account after use. For the Admin API, user lifecycle, Authorization Services CRUD, and shared monolith authentication journey, run `microservices/scripts/smoke-identity-admin.ps1` with both the Admin API and monolith API profile running.

## Initialize every local service in one command

After setting the local-only environment variables shown above (including the selected monolith password, microservices PostgreSQL/RabbitMQ passwords, HMAC key, and Keycloak values), use the orchestrator instead of manually starting each project:

```powershell
.\deploy\initialize-local-environment.ps1 -MonolithDatabaseProvider SqlServer -CatalogAuthorizationMode TokenPermissions
```

For the PostgreSQL monolith, select `-MonolithDatabaseProvider PostgreSql`. Only for a verified first-ever identity database, include `-CreateKeycloakVolume -ConfirmNewIdentityVolume`; reruns against an existing volume must omit these switches. The script starts shared Keycloak/PostgreSQL, reconciles the realm through Admin REST, starts the selected monolith provider and all microservices/data stores, then checks health/readiness. It seeds the default identity model but no business/sample user data and never deletes volumes. Reuse stable secrets and the same volume name across reruns; changing secrets is an intentional rotation.

To configure a separate, already-deployed Keycloak environment after infrastructure is provisioned, use the parameterized realm initializer. On the first run, inject a short-lived `KEYCLOAK_BOOTSTRAP_ACCESS_TOKEN` from an approved bootstrap path and the provisioner secret through the protected deployment job environment (for example after workload-identity access to an approved secret manager). Subsequent runs use the provisioner's client-credentials grant. Do not put tokens/secrets in command-line arguments, repository files, or logs. Supply exact redirect and web-origin URLs for each frontend:

```powershell
.\deploy\keycloak\initialize-environment.ps1 `
  -EnvironmentName Staging `
  -KeycloakUrl 'https://identity.example.test' `
  -MicroservicesRedirectUris @('https://store.example.test') `
  -MicroservicesWebOrigins @('https://store.example.test') `
  -MonolithRedirectUris @('https://monolith.example.test') `
  -MonolithWebOrigins @('https://monolith.example.test') `
  -AdminPortalRedirectUris @('https://identity-admin.example.test/') `
  -AdminPortalWebOrigins @('https://identity-admin.example.test') `
  -WhatIf
```

Review the preflight, then rerun without `-WhatIf`; Production also requires `-ConfirmApply`. This script initializes the Keycloak realm after Keycloak is reachable and discovery reports the expected issuer. It does **not** create AWS/Azure infrastructure, deploy monolith/microservice containers, create managed databases, or implement a production secret-store adapter; apply and review Terraform and deployment/migration jobs separately first.

To stop containers but preserve local state:

```powershell
docker compose -f compose.microservices.yml down
```

Repeat `up` to resume the same named volumes. Do not run `down -v` when you need the databases or queues to persist.

Stop the monolith before stopping the shared identity project; the shared network must remain until all API containers detach:

```powershell
docker compose -f compose.yml --profile postgresql down
# Or use --profile sqlserver when that profile is active.
docker compose -f compose.identity.yml down
```

`compose.identity.yml down` stops Keycloak/PostgreSQL and removes its network, but the external Keycloak database volume is retained. The next startup must use the same `KEYCLOAK_POSTGRES_VOLUME_NAME` and original database password. Never use `down -v` or `docker volume prune` for routine stopping.

## Factory-reset only Keycloak (destructive)

This removes realm users, clients, roles, policies, and all other Keycloak state from its PostgreSQL volume; it does not reset monolith or microservice databases. Stop every consumer first and inspect the exact volume name:

```powershell
docker compose -f compose.microservices.yml down
docker compose -f compose.yml --profile sqlserver down
# Use --profile postgresql instead when that monolith provider was selected.
docker compose -f compose.identity.yml down
$volume = if ($env:KEYCLOAK_POSTGRES_VOLUME_NAME) { $env:KEYCLOAK_POSTGRES_VOLUME_NAME } else { 'cleanarchitecture-microservices_keycloak_postgres' }
docker volume inspect $volume
```

Only after confirming that this exact identity volume is disposable and any required backup exists, remove it:

```powershell
docker volume rm $volume
```

Then choose new local admin/database/provisioner secrets and run the complete initializer with `-CreateKeycloakVolume -ConfirmNewIdentityVolume`. There is no built-in default password; credentials are the values you enter at initialization. Never use `down -v` or a broad prune to perform this reset.

## Verify the stack and data path

```powershell
docker compose -f compose.identity.yml ps
docker compose -f compose.yml --profile postgresql ps
docker compose -f compose.microservices.yml ps
$urls = @('http://localhost:8080/health/ready','http://localhost:8081/health/ready','http://localhost:8082/health/ready','http://localhost:8083/health/ready','http://localhost:8084/health/ready','http://localhost:8085/health/ready','http://localhost:8086/health/ready','http://localhost:8087/health/ready')
foreach ($url in $urls) { $r = Invoke-WebRequest -Uri $url -TimeoutSec 10 -UseBasicParsing; [pscustomobject]@{ Url = $url; Status = [int]$r.StatusCode } }
Invoke-RestMethod -Uri 'http://localhost:8280/realms/cleanarchitecture/.well-known/openid-configuration' -TimeoutSec 10
dotnet test CleanArchitecture.slnx
dotnet test microservices/CleanArchitecture.Microservices.slnx
Push-Location frontend
npm ci
npm run lint
npm test
npm run build
Pop-Location
Push-Location identity-admin-portal
npm ci
npm run lint
npm test
npm run build
Pop-Location
```

Then run each smoke explicitly:

```powershell
.\microservices\scripts\smoke-local.ps1
.\microservices\scripts\smoke-identity-admin.ps1
```

Smoke scripts create uniquely named disposable users/clients and business data; they are verification tools, not idempotent seed scripts. Re-running them can add additional order/payment/notification sample records even though temporary Keycloak users/clients are cleaned up.

The first script exercises the customer/catalog/order/Demo payment/refund/notification/analytics journey and checks Catalog role-based allow/deny in the configured authorization mode. The second requires both the Identity Admin API and monolith API; it tests admin operations, Keycloak clients/policies, and verifies a user created by the Admin API receives a token accepted by the monolith. `microservices/Microservices.http` provides individual requests with representative credential-free JSON bodies. A payment return page is never proof of settlement; query PaymentService through OrderService and verify signed events/reconciliation.

Provider-backed tests use disposable databases. Run these from the repository root in the same PowerShell session as the `Set-LocalSecret` helper above; enter the full connection string privately so its password is not echoed:

```powershell
$env:RUN_DATABASE_INTEGRATION_TESTS = 'true'
$env:DATABASE_PROVIDER = 'SqlServer'
Set-LocalSecret 'DATABASE_TEST_CONNECTION' 'Enter a disposable SQL Server admin connection string (use 127.0.0.1,1433 from Windows)'
dotnet test CleanArchitecture.Tests\CleanArchitecture.Tests.csproj

$env:DATABASE_PROVIDER = 'PostgreSql'
Set-LocalSecret 'DATABASE_TEST_CONNECTION' 'Enter a disposable PostgreSQL admin connection string'
dotnet test CleanArchitecture.Tests\CleanArchitecture.Tests.csproj

Set-LocalSecret 'MICROSERVICES_TEST_POSTGRES_CONNECTION' 'Enter a disposable microservices PostgreSQL connection string'
dotnet test microservices\Microservices.Tests\Microservices.Tests.csproj
foreach ($name in @('DATABASE_TEST_CONNECTION','MICROSERVICES_TEST_POSTGRES_CONNECTION','DATABASE_PROVIDER','RUN_DATABASE_INTEGRATION_TESTS')) { Remove-Item "Env:$name" -ErrorAction SilentlyContinue }
```

Never point provider tests at production/shared state. The SQL Server integration test should use `127.0.0.1,1433` from Windows; `localhost` timed out in the verified local run even though SQL Server's in-container health check passed.

## Diagnose common failures

| Symptom | Check | Safe response |
| --- | --- | --- |
| Container unhealthy/restarting | `docker compose -f compose.microservices.yml ps` and `logs --tail 200 <service>` | Fix configuration/startup errors; do not delete volumes or recreate databases as a first step. |
| Keycloak unavailable or bootstrap fails | `docker compose -f compose.identity.yml ps`, Keycloak/PostgreSQL logs, exact external volume name and original DB password | Start the identity project first; never delete the external volume to work around an unknown password. Run the supported Admin REST bootstrap only after Keycloak is healthy. |
| Keycloak `invalid_issuer` / signing key unavailable | `Authentication:Authority` must equal token `iss`; container discovery uses `http://keycloak:8080` over `cleanarchitecture-identity` but preserves the browser issuer `http://localhost:8280`. | Check `KEYCLOAK_HOST_PORT`, shared network membership and `MetadataAddress`; do not revert to importing `realm.json`. Sign in again after issuer/audience/scope correction. |
| API `401` | JWT signature/issuer/audience, expiry, auth header, clock skew | Request a fresh token with the required resource scopes; never relax issuer/audience validation to make a local token pass. |
| Identity Admin API `403` | Admin user’s `identity.*` realm roles and the API’s per-operation authorization policy | Grant only the role required for the intended action in the same realm; do not hide the denial by changing UI checks. |
| Catalog API `403` in `TokenPermissions` | Token audience/expiry plus `authorization.permissions` resource/scope; a plain access token is not necessarily an RPT | Request a short-lived UMA RPT for `catalog/products#read` or `#update`. Refresh after policy changes. |
| Catalog API `403`/timeout in `RemoteDecision` | Catalog logs, Keycloak token endpoint/network, `Authorization:TokenEndpoint` and bounded 2-second decision timeout | Remote mode intentionally fails closed on denial/provider error; restore Keycloak and retry. Do not silently fall back to token permissions. |
| Order/Analytics service exits with URI/invalid-port error | `RabbitMQ__ConnectionString` must contain the URL-encoded password component; Compose uses `MICROSERVICES_RABBITMQ_PASSWORD_URIENCODED` | Re-enter the raw local RabbitMQ password, compute `[uri]::EscapeDataString(...)`, then recreate the affected services; never weaken the password to avoid URI parsing. |
| SQL/PostgreSQL connection refused | Database service health, port, Compose DNS name, connection string TLS/SSL mode | Use `sqlserver`/`postgres` from a container and loopback from the host; for the SQL Server Windows integration test prefer `127.0.0.1,1433` over `localhost`. Verify provider and port. |
| Password authentication failed after changing `.env` | The database volume keeps the password from first initialization; environment updates do not reset an existing DB user. | Use the existing credential or rotate it using the DB's supported procedure. For disposable local data, create a new explicitly named volume after verifying the old data is no longer needed. |
| Table missing / migration failure | Selected provider and its migration history; migration service/job logs | Use the matching SQL Server/PostgreSQL bundle. Do not call `EnsureCreated` in production and do not point at a shared DB to “test” migrations. |
| Checkout returns `409` | Current product inventory, catalog version, currency, idempotency key reuse | Refresh product quote/stock and use the same idempotency key only for the same payment/order request. |
| Payment returns `PendingReconciliation` | Gateway timeout, webhook inbox, provider dashboard/API, webhook signing secret | Do not create a new payment attempt with a new key. Reconcile provider state, then replay signed events through the controlled process. |
| Payment event not in analytics/notification | Outbox age, RabbitMQ queue depth/DLQ, consumer logs, Mongo projection | Keep source DB authoritative, inspect event ID and replay only through idempotent consumers. Do not repair by editing projection Mongo documents manually. |
| Email/SMS not sent | Consent flags, `Notification:Provider`, sender verification, quotas, outbox/DLQ | Local Console mode only logs masked destinations. Cloud sender registration/consent/quotas are prerequisites; a notification failure must not change payment state. |

## Inspect queue/database state without dumping personal data

```powershell
docker compose -f compose.microservices.yml logs --since 10m orderservice paymentservice notificationservice analyticsservice
docker compose -f compose.microservices.yml exec -T postgres pg_isready -U microservices -d ca_microservices_order
docker compose -f compose.microservices.yml exec -T rabbitmq rabbitmq-diagnostics -q ping
docker compose -f compose.microservices.yml exec -T mongo mongosh --quiet --eval "db.adminCommand('ping').ok"
```

Use the RabbitMQ UI on loopback to inspect queue depth and dead-letter routing. Avoid printing connection strings, bearer tokens, notification recipients, webhook payloads, or database rows into issue reports.

## Safe Docker disk cleanup

First inspect usage and exact resources:

```powershell
docker system df
docker volume ls
docker volume inspect cleanarchitecture-microservices-postgres-sample-v8
docker volume inspect cleanarchitecture-microservices_keycloak_postgres
docker image ls
```

The current microservices PostgreSQL volume is explicitly named `cleanarchitecture-microservices-postgres-sample-v8`; the shared Keycloak PostgreSQL volume defaults to `cleanarchitecture-microservices_keycloak_postgres`. Preserve both, as well as every MongoDB, RabbitMQ, and unrecognized volume. Older `cleanarchitecture-microservices-postgres-sample-v1` through `-v7` names are historical candidates only: inspect/backup each exact volume and confirm its contents are disposable before removal.

After all tests are complete, stop each stack and remove only Compose-local build images while preserving database/queue volumes:

```powershell
docker compose -f compose.microservices.yml down --rmi local
docker compose -f compose.yml --profile sqlserver down --rmi local
# Use --profile postgresql instead when that monolith provider was selected.
docker compose -f compose.identity.yml down --rmi local
docker system df
```

`docker compose down --rmi local` removes the selected Compose project's containers/networks and its local-only images, not named volumes or tagged base images. Repeat `up --build` to recreate them from source. `docker image prune` without `-a` removes dangling images only; adding `-a` removes any image not referenced by a container in the current Docker context. If you intentionally factory-reset Keycloak, stop all consumers and the identity stack first, inspect the exact value of `$env:KEYCLOAK_POSTGRES_VOLUME_NAME`, then remove only that named volume after deciding its identity data is disposable; the next initialization requires newly chosen admin credentials and a new provisioner secret. Do **not** use `docker system prune -a --volumes`, wildcard deletion, broad `docker volume prune`, or `docker compose down -v` as routine cleanup.

For a deliberate cleanup of **all unused images and builder cache** in the currently selected Docker context, inspect the impact first; these commands are broader than Compose-local cleanup and may remove images/cache used by other stopped projects. They do not remove volumes or images referenced by existing containers, but the next run may need to download images and rebuild from source:

```powershell
docker ps -a
docker image ls
docker system df
docker image prune --all --force
docker builder prune --all --force
docker system df
```

Never add `--volumes` to a global prune command. The two Kind volumes and any other unrecognized volume must be preserved unless their owner and contents are independently confirmed disposable.

## Verification snapshot and open checks — 2026-12-05 22:52 +05:30

**Observed on this run:** Docker Engine `29.10.1` was available. A fresh shared Keycloak/PostgreSQL environment was initialized using runtime-only test credentials; the Admin REST bootstrap was run twice, shared-realm discovery and all readiness URLs were checked, and `smoke-identity-admin.ps1` passed user/role and Authorization Services CRUD, client-template behavior, and shared monolith token acceptance. `smoke-local.ps1` passed in both `TokenPermissions` and `RemoteDecision` modes, including Catalog allow/deny, stored order lines/totals, `Paid`→`Refunded` state, payment-event fan-out, consent-aware notification, and Analytics projection. The full-stack test data and containers were removed after verification; no operator or production credentials were used or retained. An initial disposable PostgreSQL attempt exposed a weak test-only placeholder in the session status before tests ran; that container and volume were removed immediately, and the placeholder must not be reused.

**Automated tests:** Monolith suite passed `14/14` against disposable PostgreSQL and `14/14` against disposable SQL Server. Microservices suite passed `24/24` with its PostgreSQL connectivity test enabled. Storefront lint/test/build passed (`5` tests); Identity Admin portal lint/test/build passed (`7` tests); each `npm ci` audit reported zero vulnerabilities. `terraform fmt -check -recursive deploy`, backend-free init, and `validate` passed for `aws-foundation`, `aws`, `aws-global`, `azure`, and `azure-global`. Terraform `1.9.8` printed an update-available notice; no cloud plan or apply was run.

The first SQL Server connectivity attempt used `localhost` and timed out despite the container health check; rerunning the disposable provider test with `127.0.0.1,1433` passed. This is a local host-address resolution detail; no source-code workaround was added.

**Docker disk cleanup:** after stopping the project stacks, `docker image prune --all --force` reclaimed `3.51 GB` of unused images and `docker builder prune --all --force` reclaimed `19.04 GB` of build cache. Final `docker system df` reported `1.188 GB` of images, `0 B` reclaimable images, and `0 B` build cache; the only containers left running were the unrelated Kind control plane/provider/registry mirror. The two remaining Docker volumes (`1.292 GB` total, one active) were preserved. The removed Keycloak and application images will be pulled/rebuilt on the next startup.

**Still open:**
- The full initializer was verified with the SQL Server monolith profile; a full-stack run using the PostgreSQL monolith profile and browser-driven PKCE sign-in remain unverified. No human portal account or fixed bootstrap credential was retained; create one locally after initializing with operator-chosen secrets.
- Inspect RabbitMQ queue depth and DLQ state explicitly; smoke tests verified event fan-out and final projections, but do not replace dedicated MongoDB/RabbitMQ service-contract/integration suites.
- Complete signed webhook/raw-body, duplicate, amount-mismatch, Razorpay mapping, refund, and settlement-reconciliation tests. Demo payment verification is not a substitute for authorized real provider test accounts.
- Review `__EFMigrationsHistory` and Data Protection warnings against the latest service logs; generate/review production migration jobs per microservice database.
- Cloud deployment/workload identity/private managed services, DR/SLO and backup/migration rehearsals, notification compliance, data-pipeline replay/lineage/retention, consent revocation, payment dispute/reconciliation, and any MCP/RAG use case remain open. No production readiness is claimed.

The local stacks are currently stopped. Follow the secure environment setup above and run `.\deploy\initialize-local-environment.ps1` to start them again; there is no repository-shipped/default Keycloak password.