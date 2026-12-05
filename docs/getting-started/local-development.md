# Getting started: local development

## Prerequisites

- .NET 10 SDK
- Node.js 22+ and npm
- Docker Compose v2 with enough memory for Keycloak and one database container
- Ports `5173`, `5174`, `8080`, `8280`, and either `1433` (SQL Server) or `5432` (PostgreSQL) available

Do not use production credentials or real customer data in this local stack. The database and Keycloak passwords are development-only shell environment values; never commit them to `.env`, `appsettings*.json`, shell history, or source control.

For a one-command local environment that starts the shared identity stack, one monolith provider, all microservices/data stores, and waits for readiness, see the [operator guide](../operations/run-and-diagnose.md#initialize-every-local-service-in-one-command). The component-by-component steps below explain each boundary and can be used when starting only part of the stack.

## Start the shared Keycloak identity service

The monolith and microservices use one PostgreSQL-backed Keycloak realm. The identity stack is a separate Compose project; it owns the persistent Keycloak database and the `cleanarchitecture-identity` network. Confirm the existing Keycloak volume before starting: the default name preserves the volume previously created by `compose.microservices.yml`. When reusing it, `KEYCLOAK_POSTGRES_PASSWORD` must match that database's existing password; changing the environment variable does not rotate a PostgreSQL role password or the existing Keycloak bootstrap admin password.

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
Set-LocalSecret 'KEYCLOAK_POSTGRES_PASSWORD' 'Enter the existing local Keycloak PostgreSQL password'
Set-LocalSecret 'KEYCLOAK_PROVISIONER_CLIENT_SECRET' 'Enter the stable provisioner secret from your local secret manager'
$env:KEYCLOAK_ALLOW_ADMIN_PASSWORD_GRANT = 'true' # Local first-bootstrap fallback only; subsequent runs use the provisioner client credentials.
$env:KEYCLOAK_HOST_PORT = '8280'
$env:KEYCLOAK_POSTGRES_VOLUME_NAME = 'cleanarchitecture-microservices_keycloak_postgres'
docker volume inspect $env:KEYCLOAK_POSTGRES_VOLUME_NAME
docker compose -f compose.identity.yml up -d
```

If and only if `docker volume inspect` confirms this is a genuinely new local environment with no prior Keycloak state to preserve, create the named volume once before `up`:

```powershell
docker volume create $env:KEYCLOAK_POSTGRES_VOLUME_NAME
docker compose -f compose.identity.yml up -d
```

After Keycloak reports healthy, seed or reconcile the realm through supported Admin REST calls (not SQL and not realm JSON import):

```powershell
.\deploy\keycloak\bootstrap-admin.ps1
Remove-Item Env:KEYCLOAK_ALLOW_ADMIN_PASSWORD_GRANT -ErrorAction SilentlyContinue
```

The script requires the bootstrap administrator and provisioner secret in the current shell, creates or updates the realm, separate monolith/microservices/admin clients, roles, scopes, and catalog Authorization Services model. It does not create a human portal administrator.

## Start SQL Server

Start the shared identity service first as above. Then, from PowerShell at the repository root, set the local-only SQL Server password and start the monolith profile:

```powershell
Set-LocalSecret 'MSSQL_PASSWORD' 'Enter a local-only SQL Server password'
docker compose -f compose.yml --profile sqlserver up --build -d
```

The profile starts SQL Server, a one-shot SQL Server migration task, and the API/storefront at `http://localhost:8080`. The API discovers the same Keycloak issuer over the shared Docker network; the browser redirects to `http://localhost:8280`.

## Start PostgreSQL instead

Stop the SQL Server monolith profile before starting the PostgreSQL monolith profile because both publish API port `8080`. Keep the separate identity project running:

```powershell
docker compose -f compose.yml --profile sqlserver down
Set-LocalSecret 'POSTGRES_PASSWORD' 'Enter a local-only PostgreSQL password'
docker compose -f compose.yml --profile postgresql up --build -d
```

The PostgreSQL profile selects `Database__Provider=PostgreSql`, runs the PostgreSQL migration bundle, and then starts the same API. To stop it, use `docker compose -f compose.yml --profile postgresql down`. Named volumes are preserved by default. `down -v` deletes local application database state; do not use it as an identity reset or password-recovery method.

## Sign in with Keycloak

1. Open `http://localhost:8280/admin/` and sign in to the Keycloak `master` realm with the bootstrap credentials entered for the identity stack.
2. Select the `cleanarchitecture` realm, create a local test user, set a password, and disable the temporary-password requirement for that user.
3. Open `http://localhost:8080`; choose **Sign in securely** and authenticate with the local user.
4. The monolith uses `cleanarchitecture-monolith-ui` (public PKCE) and `cleanarchitecture-monolith-api` (audience); microservices use distinct clients. The Admin REST bootstrap stores realm/client/role/policy state in Keycloak PostgreSQL. It contains no seeded human credentials.

The old `deploy/keycloak/realm.json` import is no longer used as a source of truth. Keycloak owns runtime state in PostgreSQL; update the desired default model through the idempotent Admin REST bootstrap, back up the database, and do not write Keycloak internal tables. This local `start-dev` profile is not a production/high-availability deployment.

For a step-by-step explanation of the separate admin clients, provisioner account, catalog authorization model, local Docker images, dependencies, and learning references, see the [repository stack and Keycloak learning guide](../knowledge-base/repository-stack-and-keycloak.md).

## Run the UI with Vite

Keep the Compose API and shared Keycloak identity service running, then open a second PowerShell session:

```powershell
Set-Location frontend
npm ci
npm run dev
```

Open `http://localhost:5173`. Vite proxies `/api`, `/app-config.json`, and `/health` to the Compose API on port `8080`; the Admin REST bootstrap registers the Vite callback URL for the monolith PKCE client. The production static bundle is served by the API image on one origin.

## Verify code and tests

From the repository root:

```powershell
dotnet restore CleanArchitecture.slnx
dotnet build CleanArchitecture.slnx --no-restore
dotnet test CleanArchitecture.slnx --no-build
Set-Location frontend
npm ci
npm run lint
npm test
npm run build
```

The provider integration test is opt-in and skips unless `RUN_DATABASE_INTEGRATION_TESTS=true`, `DATABASE_PROVIDER`, and `DATABASE_TEST_CONNECTION` are set. To run it against the active SQL Server container, from the repository root:

```powershell
$env:RUN_DATABASE_INTEGRATION_TESTS = 'true'
$env:DATABASE_PROVIDER = 'SqlServer'
$env:DATABASE_TEST_CONNECTION = 'Server=localhost,1433;Database=master;User Id=sa;Password=<local-only-sql-password>;Encrypt=True;TrustServerCertificate=True'
dotnet test CleanArchitecture.Tests/CleanArchitecture.Tests.csproj --filter FullyQualifiedName~OrderApiIntegrationTests
```

For PostgreSQL, keep `RUN_DATABASE_INTEGRATION_TESTS=true`, set `DATABASE_PROVIDER` to `PostgreSql`, and use a `DATABASE_TEST_CONNECTION` pointing at `postgres` with a role allowed to create and drop disposable databases. The test creates a unique database, applies migrations, exercises the full HTTP flow and concurrent checkout, and removes that database in `finally`.

## HTTP scratch file

Open [`CleanArchitecture/CleanArchitecture.http`](../../CleanArchitecture/CleanArchitecture.http) in Rider or another HTTP client. Set the `@token` placeholder to a short-lived access token from the local OIDC provider; never save a real bearer token in the file. The examples create/read customers and products, place/read/cancel an order, and include invalid/not-found cases.

Health endpoints are intentionally anonymous: `/health/live` is process liveness and `/health/ready` checks the selected database. The API does not apply schema migrations during normal startup.