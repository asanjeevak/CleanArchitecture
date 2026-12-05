[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory)][ValidateSet('Development', 'Staging', 'Production')][string]$EnvironmentName,
    [Parameter(Mandatory)][uri]$KeycloakUrl,
    [string[]]$MicroservicesRedirectUris = @('http://localhost:5173', 'http://localhost:8080'),
    [string[]]$MicroservicesWebOrigins = @('http://localhost:5173', 'http://localhost:8080'),
    [string[]]$MonolithRedirectUris = @('http://localhost:5173', 'http://localhost:8080'),
    [string[]]$MonolithWebOrigins = @('http://localhost:5173', 'http://localhost:8080'),
    [string[]]$AdminPortalRedirectUris = @('http://localhost:5174/'),
    [string[]]$AdminPortalWebOrigins = @('http://localhost:5174'),
    [switch]$ConfirmApply
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($env:KEYCLOAK_PROVISIONER_CLIENT_SECRET)) {
    throw 'Inject KEYCLOAK_PROVISIONER_CLIENT_SECRET from a protected local or deployment secret source.'
}
if ($EnvironmentName -ne 'Development' -and $env:KEYCLOAK_ALLOW_ADMIN_PASSWORD_GRANT -eq 'true') {
    throw 'Password-grant bootstrap is prohibited outside Development; use a short-lived KEYCLOAK_BOOTSTRAP_ACCESS_TOKEN for first initialization or the provisioner client credentials on later runs.'
}

if ($KeycloakUrl.UserInfo -or $KeycloakUrl.Query -or $KeycloakUrl.Fragment -or $KeycloakUrl.AbsolutePath -ne '/') {
    throw 'KeycloakUrl must be an origin URL without credentials, path, query, or fragment.'
}

if ($EnvironmentName -ne 'Development' -and $KeycloakUrl.Scheme -ne 'https') {
    throw 'Staging and Production Keycloak URLs must use HTTPS.'
}
if ($KeycloakUrl.Scheme -eq 'http' -and ($EnvironmentName -ne 'Development' -or -not $KeycloakUrl.IsLoopback)) {
    throw 'HTTP is allowed only for a loopback Development Keycloak instance.'
}
if ($EnvironmentName -eq 'Production' -and -not $ConfirmApply -and -not $WhatIfPreference) {
    throw 'Production realm changes require the explicit -ConfirmApply acknowledgement.'
}

function Assert-AllowedUriList {
    param(
        [Parameter(Mandatory)][string]$SettingName,
        [Parameter(Mandatory)][string[]]$Values,
        [switch]$OriginOnly
    )

    if ($Values.Count -eq 0) { throw "$SettingName must contain at least one exact URL." }
    foreach ($value in $Values) {
        if ($value.Contains('*')) { throw "$SettingName must not contain wildcard URLs." }
        $parsed = $null
        if (-not [uri]::TryCreate($value, [UriKind]::Absolute, [ref]$parsed) -or
            $parsed.UserInfo -or $parsed.Fragment -or $parsed.Query) {
            throw "$SettingName contains an invalid URL or embedded credentials."
        }
        if ($EnvironmentName -ne 'Development' -and $parsed.Scheme -ne 'https') {
            throw "$SettingName must use HTTPS outside Development."
        }
        if ($parsed.Scheme -eq 'http' -and ($EnvironmentName -ne 'Development' -or -not $parsed.IsLoopback)) {
            throw "$SettingName may use HTTP only for loopback Development URLs."
        }
        if ($OriginOnly -and $parsed.AbsolutePath -ne '/') {
            throw "$SettingName must contain origins only, without paths."
        }
    }
}

Assert-AllowedUriList -SettingName 'MicroservicesRedirectUris' -Values $MicroservicesRedirectUris
Assert-AllowedUriList -SettingName 'MicroservicesWebOrigins' -Values $MicroservicesWebOrigins -OriginOnly
Assert-AllowedUriList -SettingName 'MonolithRedirectUris' -Values $MonolithRedirectUris
Assert-AllowedUriList -SettingName 'MonolithWebOrigins' -Values $MonolithWebOrigins -OriginOnly
Assert-AllowedUriList -SettingName 'AdminPortalRedirectUris' -Values $AdminPortalRedirectUris
Assert-AllowedUriList -SettingName 'AdminPortalWebOrigins' -Values $AdminPortalWebOrigins -OriginOnly

foreach ($redirectConfiguration in @(
    @{ RedirectUris = $MicroservicesRedirectUris; WebOrigins = $MicroservicesWebOrigins }
    @{ RedirectUris = $MonolithRedirectUris; WebOrigins = $MonolithWebOrigins }
    @{ RedirectUris = $AdminPortalRedirectUris; WebOrigins = $AdminPortalWebOrigins }
)) {
    $allowedOrigins = @($redirectConfiguration.WebOrigins | ForEach-Object { ([uri]$_).GetLeftPart([UriPartial]::Authority) })
    foreach ($redirectUri in $redirectConfiguration.RedirectUris) {
        $uri = [uri]$redirectUri
        if ($uri.GetLeftPart([UriPartial]::Authority) -notin $allowedOrigins) {
            throw "Redirect URI '$redirectUri' does not match its explicitly configured web origin."
        }
    }
}

$baseUrl = $KeycloakUrl.AbsoluteUri.TrimEnd('/')
$masterDiscovery = Invoke-RestMethod -Uri "$baseUrl/realms/master/.well-known/openid-configuration" -TimeoutSec 15
$expectedMasterIssuer = "$baseUrl/realms/master"
if ($masterDiscovery.issuer -ne $expectedMasterIssuer) {
    throw "Keycloak master discovery issuer did not match the requested external issuer. Expected '$expectedMasterIssuer'."
}

$discoveryUrl = "$baseUrl/realms/cleanarchitecture/.well-known/openid-configuration"
$expectedIssuer = "$baseUrl/realms/cleanarchitecture"
$realmExists = $true
try {
    $discovery = Invoke-RestMethod -Uri $discoveryUrl -TimeoutSec 15
}
catch {
    $statusCode = 0
    if ($_.Exception.Response -and $_.Exception.Response.StatusCode) {
        $statusCode = [int]$_.Exception.Response.StatusCode
    }
    if ($statusCode -ne 404) { throw }
    $realmExists = $false
}

if ($realmExists) {
    if ($discovery.issuer -ne $expectedIssuer) {
        throw "Keycloak discovery issuer did not match the requested external issuer. Expected '$expectedIssuer'."
    }
}
else {
    $canBootstrapRealm = -not [string]::IsNullOrWhiteSpace($env:KEYCLOAK_BOOTSTRAP_ACCESS_TOKEN) -or
        ($EnvironmentName -eq 'Development' -and
            $env:KEYCLOAK_ALLOW_ADMIN_PASSWORD_GRANT -eq 'true' -and
            -not [string]::IsNullOrWhiteSpace($env:KEYCLOAK_ADMIN_USERNAME) -and
            -not [string]::IsNullOrWhiteSpace($env:KEYCLOAK_ADMIN_PASSWORD))
    if (-not $canBootstrapRealm) {
        throw 'The cleanarchitecture realm does not exist. First initialization requires a protected KEYCLOAK_BOOTSTRAP_ACCESS_TOKEN or the explicitly enabled Development-only admin password flow.'
    }
}

$hasProvisionerToken = $false
try {
    $probe = Invoke-RestMethod -Method Post `
        -Uri "$($KeycloakUrl.AbsoluteUri.TrimEnd('/'))/realms/cleanarchitecture/protocol/openid-connect/token" `
        -ContentType 'application/x-www-form-urlencoded' `
        -Body @{ grant_type = 'client_credentials'; client_id = 'cleanarchitecture-provisioner'; client_secret = $env:KEYCLOAK_PROVISIONER_CLIENT_SECRET } `
        -TimeoutSec 15
    $hasProvisionerToken = -not [string]::IsNullOrWhiteSpace($probe.access_token)
}
catch { }

if (-not $hasProvisionerToken -and [string]::IsNullOrWhiteSpace($env:KEYCLOAK_BOOTSTRAP_ACCESS_TOKEN)) {
    $localPasswordFallbackAvailable = $EnvironmentName -eq 'Development' -and
        $env:KEYCLOAK_ALLOW_ADMIN_PASSWORD_GRANT -eq 'true' -and
        -not [string]::IsNullOrWhiteSpace($env:KEYCLOAK_ADMIN_USERNAME) -and
        -not [string]::IsNullOrWhiteSpace($env:KEYCLOAK_ADMIN_PASSWORD)
    if (-not $localPasswordFallbackAvailable) {
        throw 'First-time realm initialization requires a protected short-lived KEYCLOAK_BOOTSTRAP_ACCESS_TOKEN; reruns use the provisioner client-credentials flow.'
    }
}

if ($PSCmdlet.ShouldProcess($expectedIssuer, "Initialize the $EnvironmentName realm model")) {
    $environmentSettings = [ordered]@{
        KEYCLOAK_URL = $KeycloakUrl.AbsoluteUri.TrimEnd('/')
        KEYCLOAK_MICROSERVICES_REDIRECT_URIS = ConvertTo-Json -InputObject @($MicroservicesRedirectUris) -Compress
        KEYCLOAK_MICROSERVICES_WEB_ORIGINS = ConvertTo-Json -InputObject @($MicroservicesWebOrigins) -Compress
        KEYCLOAK_MONOLITH_REDIRECT_URIS = ConvertTo-Json -InputObject @($MonolithRedirectUris) -Compress
        KEYCLOAK_MONOLITH_WEB_ORIGINS = ConvertTo-Json -InputObject @($MonolithWebOrigins) -Compress
        KEYCLOAK_ADMIN_PORTAL_REDIRECT_URIS = ConvertTo-Json -InputObject @($AdminPortalRedirectUris) -Compress
        KEYCLOAK_ADMIN_PORTAL_WEB_ORIGINS = ConvertTo-Json -InputObject @($AdminPortalWebOrigins) -Compress
    }
    $previousSettings = @{}
    foreach ($name in $environmentSettings.Keys) {
        $previousSettings[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $environmentSettings[$name], 'Process')
    }

    try {
        & (Join-Path $PSScriptRoot 'bootstrap-admin.ps1')
        $initializedDiscovery = Invoke-RestMethod -Uri $discoveryUrl -TimeoutSec 15
        if ($initializedDiscovery.issuer -ne $expectedIssuer) {
            throw "Initialized Keycloak realm issuer did not match the requested external issuer. Expected '$expectedIssuer'."
        }
    }
    finally {
        foreach ($name in $environmentSettings.Keys) {
            [Environment]::SetEnvironmentVariable($name, $previousSettings[$name], 'Process')
        }
    }

    Write-Output "Keycloak realm model initialized for $EnvironmentName. Secret values were not written to output or files."
}