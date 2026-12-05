[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [ValidateSet('SqlServer', 'PostgreSql')][string]$MonolithDatabaseProvider = 'SqlServer',
    [ValidateSet('TokenPermissions', 'RemoteDecision')][string]$CatalogAuthorizationMode = 'TokenPermissions',
    [switch]$CreateKeycloakVolume,
    [switch]$ConfirmNewIdentityVolume,
    [ValidateRange(60, 1800)][int]$ReadinessTimeoutSeconds = 600
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Push-Location $repositoryRoot

function Invoke-DockerCompose {
    param([Parameter(Mandatory)][string[]]$Arguments)
    & docker compose @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "docker compose $($Arguments -join ' ') failed with exit code $LASTEXITCODE. No volumes were removed."
    }
}

function Wait-ForContainerHealth {
    param(
        [Parameter(Mandatory)][string[]]$ComposeFiles,
        [Parameter(Mandatory)][string]$ServiceName,
        [Parameter(Mandatory)][datetime]$Deadline,
        [string]$Profile
    )

    do {
        $composeArguments = @('compose')
        foreach ($file in $ComposeFiles) { $composeArguments += @('-f', $file) }
        if ($Profile) { $composeArguments += @('--profile', $Profile) }
        $composeArguments += @('ps', '-q', $ServiceName)
        $containerIdOutput = & docker @composeArguments
        if ($LASTEXITCODE -ne 0) { throw "Could not inspect Compose service '$ServiceName'." }
        $containerId = if ($containerIdOutput) { ([string]($containerIdOutput | Select-Object -First 1)).Trim() } else { '' }
        if ($containerId) {
            $health = & docker inspect --format '{{if .State.Health}}{{.State.Health.Status}}{{else}}{{.State.Status}}{{end}}' $containerId
            if ($LASTEXITCODE -ne 0) { throw "Could not read health state for '$ServiceName'." }
            if ($health -eq 'healthy') { return }
            if ($health -in @('unhealthy', 'exited', 'dead')) { throw "Compose service '$ServiceName' entered state '$health'. Review its logs; persistent data was not removed." }
        }
        Start-Sleep -Seconds 3
    } while ((Get-Date) -lt $Deadline)

    throw "Timed out waiting for Compose service '$ServiceName' to become healthy."
}

function Wait-ForHttpEndpoint {
    param([Parameter(Mandatory)][uri]$Uri, [Parameter(Mandatory)][datetime]$Deadline)
    do {
        try {
            $response = Invoke-WebRequest -Uri $Uri -TimeoutSec 5 -UseBasicParsing
            if ([int]$response.StatusCode -eq 200) { return }
        }
        catch { }
        Start-Sleep -Seconds 3
    } while ((Get-Date) -lt $Deadline)
    throw "Timed out waiting for HTTP readiness at $Uri."
}

try {
    $requiredSecretNames = @(
        'KEYCLOAK_ADMIN_USERNAME', 'KEYCLOAK_ADMIN_PASSWORD', 'KEYCLOAK_POSTGRES_PASSWORD',
        'KEYCLOAK_PROVISIONER_CLIENT_SECRET', 'MICROSERVICES_POSTGRES_PASSWORD',
        'MICROSERVICES_RABBITMQ_PASSWORD', 'MICROSERVICES_HMAC_KEY'
    )
    if ($MonolithDatabaseProvider -eq 'SqlServer') { $requiredSecretNames += 'MSSQL_PASSWORD' }
    else { $requiredSecretNames += 'POSTGRES_PASSWORD' }
    foreach ($name in $requiredSecretNames) {
        if ([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($name))) {
            throw "Required local-only setting '$name' is missing. Set it in the current PowerShell process through the secure prompts in the operator guide."
        }
    }
    if ($env:MICROSERVICES_HMAC_KEY.Length -lt 32) {
        throw 'MICROSERVICES_HMAC_KEY must contain at least 32 characters.'
    }
    $env:MICROSERVICES_RABBITMQ_PASSWORD_URIENCODED = [uri]::EscapeDataString($env:MICROSERVICES_RABBITMQ_PASSWORD)

    if ([string]::IsNullOrWhiteSpace($env:KEYCLOAK_HOST_PORT)) { $env:KEYCLOAK_HOST_PORT = '8280' }
    if ([string]::IsNullOrWhiteSpace($env:KEYCLOAK_POSTGRES_VOLUME_NAME)) {
        $env:KEYCLOAK_POSTGRES_VOLUME_NAME = 'cleanarchitecture-microservices_keycloak_postgres'
    }
    if ([string]::IsNullOrWhiteSpace($env:IDENTITY_ADMIN_HOST_PORT)) { $env:IDENTITY_ADMIN_HOST_PORT = '8087' }
    $env:KEYCLOAK_URL = "http://localhost:$($env:KEYCLOAK_HOST_PORT)"
    $env:KEYCLOAK_ALLOW_ADMIN_PASSWORD_GRANT = 'true'
    $env:CATALOG_AUTHORIZATION_MODE = $CatalogAuthorizationMode
    $monolithProfile = if ($MonolithDatabaseProvider -eq 'SqlServer') { 'sqlserver' } else { 'postgresql' }

    if ($WhatIfPreference) {
        Write-Output "Would start shared Keycloak/PostgreSQL, initialize the cleanarchitecture realm, start the $MonolithDatabaseProvider ($monolithProfile) monolith and all microservices/data stores using $CatalogAuthorizationMode, then check health. No command was executed by -WhatIf."
        return
    }

    & docker info --format '{{.ServerVersion}}'
    if ($LASTEXITCODE -ne 0) { throw 'Docker Desktop Linux engine is not available. Start Docker Desktop and retry; no services were changed.' }

    $runningContainers = & docker ps --format '{{.ID}}|{{.Image}}|{{.Names}}'
    if ($LASTEXITCODE -ne 0) { throw 'Could not inspect running containers before starting the shared identity service.' }
    foreach ($container in $runningContainers) {
        $parts = $container.Split('|', 3)
        if ($parts.Count -eq 3 -and ($parts[1] -match 'keycloak' -or $parts[2] -match 'keycloak')) {
            $labelsJson = & docker inspect --format '{{json .Config.Labels}}' $parts[0]
            if ($LASTEXITCODE -ne 0) { throw "Could not inspect existing Keycloak container '$($parts[2])'." }
            $labels = $labelsJson | ConvertFrom-Json
            $composeProject = $labels.PSObject.Properties['com.docker.compose.project'].Value
            if ($composeProject -ne 'cleanarchitecture-identity') {
                throw "A Keycloak container '$($parts[2])' is already running in project '$composeProject'. Stop it or use its existing stack; this initializer will not start a second Keycloak against a potentially shared database."
            }
        }
    }

    & docker volume inspect $env:KEYCLOAK_POSTGRES_VOLUME_NAME | Out-Null
    $identityVolumeExists = $LASTEXITCODE -eq 0
    if (-not $identityVolumeExists) {
        if (-not $CreateKeycloakVolume -or -not $ConfirmNewIdentityVolume) {
            throw "External Keycloak volume '$($env:KEYCLOAK_POSTGRES_VOLUME_NAME)' was not found. Confirm there is no prior identity data, then rerun with -CreateKeycloakVolume -ConfirmNewIdentityVolume."
        }
        & docker volume create $env:KEYCLOAK_POSTGRES_VOLUME_NAME | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Could not create the explicitly requested new Keycloak volume.' }
    }
    elseif ($CreateKeycloakVolume -or $ConfirmNewIdentityVolume) {
        throw 'The Keycloak volume already exists; remove the new-volume switches and preserve the existing realm state.'
    }

    Invoke-DockerCompose -Arguments @('-f', 'compose.identity.yml', 'up', '-d')
    $deadline = (Get-Date).AddSeconds($ReadinessTimeoutSeconds)
    Wait-ForContainerHealth -ComposeFiles @('compose.identity.yml') -ServiceName 'keycloak-postgres' -Deadline $deadline
    Wait-ForContainerHealth -ComposeFiles @('compose.identity.yml') -ServiceName 'keycloak' -Deadline $deadline
    $keycloakUrl = [uri]"http://localhost:$($env:KEYCLOAK_HOST_PORT)"
    Wait-ForHttpEndpoint -Uri ([uri]"$($keycloakUrl.AbsoluteUri.TrimEnd('/'))/realms/master/.well-known/openid-configuration") -Deadline $deadline

    & (Join-Path $PSScriptRoot 'keycloak\initialize-environment.ps1') `
        -EnvironmentName Development `
        -KeycloakUrl $keycloakUrl
    Wait-ForHttpEndpoint -Uri ([uri]"$($keycloakUrl.AbsoluteUri.TrimEnd('/'))/realms/cleanarchitecture/.well-known/openid-configuration") -Deadline $deadline

    Invoke-DockerCompose -Arguments @('-f', 'compose.yml', '--profile', $monolithProfile, 'up', '--build', '-d')
    Invoke-DockerCompose -Arguments @('-f', 'compose.microservices.yml', 'up', '--build', '-d')
    $deadline = (Get-Date).AddSeconds($ReadinessTimeoutSeconds)

    $storeHealthTargets = @(
        @{ Files = @('compose.yml'); Service = if ($MonolithDatabaseProvider -eq 'SqlServer') { 'sqlserver' } else { 'postgres' }; Profile = $monolithProfile }
        @{ Files = @('compose.microservices.yml'); Service = 'postgres' }
        @{ Files = @('compose.microservices.yml'); Service = 'mongo' }
        @{ Files = @('compose.microservices.yml'); Service = 'rabbitmq' }
    )
    foreach ($target in $storeHealthTargets) {
        Wait-ForContainerHealth -ComposeFiles $target.Files -ServiceName $target.Service -Profile $target.Profile -Deadline $deadline
    }

    $readyUrls = @(
        'http://localhost:8080/health/ready',
        'http://localhost:8081/health/ready',
        'http://localhost:8082/health/ready',
        'http://localhost:8083/health/ready',
        'http://localhost:8084/health/ready',
        'http://localhost:8085/health/ready',
        'http://localhost:8086/health/ready',
        'http://localhost:8087/health/ready',
        'http://localhost:5174/'
    )
    foreach ($url in $readyUrls) { Wait-ForHttpEndpoint -Uri ([uri]$url) -Deadline $deadline }

    Invoke-DockerCompose -Arguments @('-f', 'compose.identity.yml', 'ps')
    Invoke-DockerCompose -Arguments @('-f', 'compose.yml', '--profile', $monolithProfile, 'ps')
    Invoke-DockerCompose -Arguments @('-f', 'compose.microservices.yml', 'ps')
    Write-Output "Local environment is ready: shared Keycloak, $MonolithDatabaseProvider monolith, microservices and local datastores responded to health checks. No test business data was seeded."

}
finally {
    Pop-Location
}