$ErrorActionPreference = 'Stop'

$requiredVariables = @('KEYCLOAK_PROVISIONER_CLIENT_SECRET')
foreach ($name in $requiredVariables) {
    if ([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($name))) {
        throw "Inject $name from a protected secret source before bootstrapping Keycloak."
    }
}

$keycloakPort = if ([string]::IsNullOrWhiteSpace($env:KEYCLOAK_HOST_PORT)) { '8280' } else { $env:KEYCLOAK_HOST_PORT }
$baseUrl = if ([string]::IsNullOrWhiteSpace($env:KEYCLOAK_URL)) { "http://localhost:$keycloakPort" } else { $env:KEYCLOAK_URL.TrimEnd('/') }
$realm = 'cleanarchitecture'
$accessToken = $null
try {
    $provisionerToken = Invoke-RestMethod -Method Post `
        -Uri "$baseUrl/realms/$realm/protocol/openid-connect/token" `
        -ContentType 'application/x-www-form-urlencoded' `
        -Body @{ grant_type = 'client_credentials'; client_id = 'cleanarchitecture-provisioner'; client_secret = $env:KEYCLOAK_PROVISIONER_CLIENT_SECRET }
    $accessToken = $provisionerToken.access_token
}
catch {
    if (-not [string]::IsNullOrWhiteSpace($env:KEYCLOAK_BOOTSTRAP_ACCESS_TOKEN)) {
        $accessToken = $env:KEYCLOAK_BOOTSTRAP_ACCESS_TOKEN
    }
    elseif ($env:KEYCLOAK_ALLOW_ADMIN_PASSWORD_GRANT -eq 'true' -and
        -not [string]::IsNullOrWhiteSpace($env:KEYCLOAK_ADMIN_USERNAME) -and
        -not [string]::IsNullOrWhiteSpace($env:KEYCLOAK_ADMIN_PASSWORD)) {
        $adminToken = Invoke-RestMethod -Method Post `
            -Uri "$baseUrl/realms/master/protocol/openid-connect/token" `
            -ContentType 'application/x-www-form-urlencoded' `
            -Body @{
                grant_type = 'password'
                client_id = 'admin-cli'
                username = $env:KEYCLOAK_ADMIN_USERNAME
                password = $env:KEYCLOAK_ADMIN_PASSWORD
            }
        $accessToken = $adminToken.access_token
    }
    else {
        throw 'Could not obtain a provisioner token. Supply a protected KEYCLOAK_BOOTSTRAP_ACCESS_TOKEN for first initialization; password-grant bootstrap is local-only and must be explicitly enabled.'
    }
}
if ([string]::IsNullOrWhiteSpace($accessToken)) { throw 'Keycloak did not issue an administrative or provisioner access token.' }
$headers = @{ Authorization = "Bearer $accessToken" }
$apiRoot = "/admin/realms/$realm"

function Invoke-KeycloakAdminApi {
    param(
        [Parameter(Mandatory)][string]$Method,
        [Parameter(Mandatory)][string]$Path,
        [AllowNull()][object]$Body,
        [switch]$AllowNotFound
    )

    $request = @{
        Method = $Method
        Uri = "$baseUrl$Path"
        Headers = $headers
    }
    if ($null -ne $Body) {
        $request.ContentType = 'application/json'
        $request.Body = ConvertTo-Json -InputObject $Body -Depth 30 -Compress
    }

    try {
        $response = Invoke-RestMethod @request
        Write-Output $response
    }
    catch {
        $statusCode = 0
        if ($_.Exception.Response -and $_.Exception.Response.StatusCode) {
            $statusCode = [int]$_.Exception.Response.StatusCode
        }
        if ($AllowNotFound -and $statusCode -eq 404) { return $null }
        throw "Keycloak Admin REST request failed with HTTP $statusCode ($Method $Path)."
    }
}

function Ensure-KeycloakRealm {
    $realmRepresentation = Invoke-KeycloakAdminApi -Method Get -Path "/admin/realms/$realm" -AllowNotFound
    if (-not $realmRepresentation) {
        Invoke-KeycloakAdminApi -Method Post -Path '/admin/realms' -Body @{ realm = $realm; enabled = $true } | Out-Null
    }
    elseif (-not $realmRepresentation.enabled) {
        $realmRepresentation.enabled = $true
        Invoke-KeycloakAdminApi -Method Put -Path "/admin/realms/$realm" -Body $realmRepresentation | Out-Null
    }
}

Ensure-KeycloakRealm

function Get-KeycloakClient {
    param([Parameter(Mandatory)][string]$ClientId)
    $matches = @(Invoke-KeycloakAdminApi -Method Get -Path "$apiRoot/clients?clientId=$([Uri]::EscapeDataString($ClientId))")
    if ($matches.Count -ne 1) { throw "Expected exactly one Keycloak client named $ClientId." }
    return $matches[0]
}

function Ensure-RealmRole {
    param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string]$Description)
    $path = "$apiRoot/roles/$([Uri]::EscapeDataString($Name))"
    $role = Invoke-KeycloakAdminApi -Method Get -Path $path -AllowNotFound
    $body = @{ name = $Name; description = $Description }
    if ($role) {
        Invoke-KeycloakAdminApi -Method Put -Path $path -Body $body | Out-Null
    }
    else {
        Invoke-KeycloakAdminApi -Method Post -Path "$apiRoot/roles" -Body $body | Out-Null
    }
    $resolvedRole = Invoke-KeycloakAdminApi -Method Get -Path $path
    if ([string]::IsNullOrWhiteSpace($resolvedRole.id)) { throw "Could not resolve Keycloak role '$Name' identifier." }
    return $resolvedRole
}

function Get-KeycloakClientScopes {
    return @(Invoke-KeycloakAdminApi -Method Get -Path "$apiRoot/client-scopes")
}

function Get-KeycloakClientScope {
    param([Parameter(Mandatory)][string]$Name)
    $matches = @(Get-KeycloakClientScopes | Where-Object name -eq $Name)
    if ($matches.Count -gt 1) { throw "Found multiple Keycloak client scopes named '$Name'." }
    if ($matches.Count -eq 1) { return $matches[0] }
    return $null
}

function Ensure-KeycloakClientScope {
    param([Parameter(Mandatory)][string]$Name, [hashtable]$Attributes = @{})
    $scope = Get-KeycloakClientScope -Name $Name
    if (-not $scope) {
        Invoke-KeycloakAdminApi -Method Post -Path "$apiRoot/client-scopes" -Body @{
            name = $Name
            protocol = 'openid-connect'
            attributes = $Attributes
        } | Out-Null
        $scope = Get-KeycloakClientScope -Name $Name
    }
    if (-not $scope) { throw "Could not create or resolve Keycloak client scope '$Name'." }
    if ([string]::IsNullOrWhiteSpace($scope.id)) { throw "Keycloak client scope '$Name' has no identifier." }
    $scopeRepresentation = Invoke-KeycloakAdminApi -Method Get -Path "$apiRoot/client-scopes/$($scope.id)"
    $currentAttributes = @{}
    if ($scopeRepresentation.attributes -is [System.Collections.IDictionary]) {
        foreach ($attributeName in $scopeRepresentation.attributes.Keys) {
            $currentAttributes[$attributeName] = $scopeRepresentation.attributes[$attributeName]
        }
    }
    elseif ($scopeRepresentation.attributes) {
        foreach ($attribute in $scopeRepresentation.attributes.PSObject.Properties) {
            $currentAttributes[$attribute.Name] = $attribute.Value
        }
    }
    $attributesChanged = $false
    foreach ($attributeName in $Attributes.Keys) {
        if ([string]$currentAttributes[$attributeName] -ne [string]$Attributes[$attributeName]) {
            $currentAttributes[$attributeName] = $Attributes[$attributeName]
            $attributesChanged = $true
        }
    }
    if ($attributesChanged) {
        if ($scopeRepresentation.PSObject.Properties['attributes']) {
            $scopeRepresentation.attributes = $currentAttributes
        }
        else {
            $scopeRepresentation | Add-Member -NotePropertyName attributes -NotePropertyValue $currentAttributes
        }
        Invoke-KeycloakAdminApi -Method Put -Path "$apiRoot/client-scopes/$($scope.id)" -Body $scopeRepresentation | Out-Null
    }
    if ([string]::IsNullOrWhiteSpace($scopeRepresentation.id)) { throw "Keycloak client scope '$Name' has no identifier." }
    return $scopeRepresentation
}

function Ensure-ProtocolMapper {
    param(
        [Parameter(Mandatory)][object]$ClientScope,
        [Parameter(Mandatory)][hashtable]$Representation
    )
    $path = "$apiRoot/client-scopes/$($ClientScope.id)/protocol-mappers/models"
    $mappers = @(Invoke-KeycloakAdminApi -Method Get -Path $path)
    $mapper = $mappers | Where-Object name -eq $Representation.name | Select-Object -First 1
    if ($mapper) {
        $Representation.id = $mapper.id
        Invoke-KeycloakAdminApi -Method Put -Path "$path/$($mapper.id)" -Body $Representation | Out-Null
    }
    else {
        Invoke-KeycloakAdminApi -Method Post -Path $path -Body $Representation | Out-Null
    }
}

function Sync-ClientScopeMappings {
    param(
        [Parameter(Mandatory)][string]$ClientId,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$DefaultScopeNames,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$OptionalScopeNames,
        [Parameter(Mandatory)][string[]]$ManagedScopeNames
    )
    $desiredScopes = @{
        default = @(
            foreach ($name in $DefaultScopeNames) {
                $scope = Get-KeycloakClientScope -Name $name
                if (-not $scope) { throw "Required Keycloak client scope '$name' is unavailable." }
                $scope
            }
        )
        optional = @(
            foreach ($name in $OptionalScopeNames) {
                $scope = Get-KeycloakClientScope -Name $name
                if (-not $scope) { throw "Required Keycloak client scope '$name' is unavailable." }
                $scope
            }
        )
    }

    foreach ($mappingType in @('default', 'optional')) {
        $path = "$apiRoot/clients/$ClientId/$mappingType-client-scopes"
        $currentScopes = @(Invoke-KeycloakAdminApi -Method Get -Path $path)
        $desiredIds = @($desiredScopes[$mappingType] | ForEach-Object id)
        $staleManagedScopes = @($currentScopes | Where-Object { $_.name -in $ManagedScopeNames -and $_.id -notin $desiredIds })
        foreach ($scope in $staleManagedScopes) {
            Invoke-KeycloakAdminApi -Method Delete -Path "$path/$($scope.id)" | Out-Null
        }

        $currentIds = @($currentScopes | Where-Object { $_.id -notin @($staleManagedScopes | ForEach-Object id) } | ForEach-Object id)
        foreach ($scope in $desiredScopes[$mappingType]) {
            if ($scope.id -notin $currentIds) {
                Invoke-KeycloakAdminApi -Method Put -Path "$path/$($scope.id)" | Out-Null
            }
        }
    }
}

function Ensure-ClientRoleScopeMappings {
    param(
        [Parameter(Mandatory)][string]$ClientId,
        [Parameter(Mandatory)][string]$RoleClientId,
        [Parameter(Mandatory)][object[]]$Roles
    )
    $path = "$apiRoot/clients/$ClientId/scope-mappings/clients/$RoleClientId"
    $mappings = @(Invoke-KeycloakAdminApi -Method Get -Path $path)
    $requiredRoleIds = @($Roles | ForEach-Object id)
    $extraRoles = @($mappings | Where-Object { $_.id -notin $requiredRoleIds })
    if ($extraRoles.Count -gt 0) {
        Invoke-KeycloakAdminApi -Method Delete -Path $path -Body $extraRoles | Out-Null
    }
    $missingRoles = @(
        foreach ($role in $Roles) {
            if (-not ($mappings | Where-Object id -eq $role.id)) { $role }
        }
    )
    if ($missingRoles.Count -gt 0) {
        Invoke-KeycloakAdminApi -Method Post -Path $path -Body $missingRoles | Out-Null
    }
}

function Ensure-KeycloakClient {
    param([Parameter(Mandatory)][string]$ClientId, [Parameter(Mandatory)][hashtable]$Representation)
    $matches = @(Invoke-KeycloakAdminApi -Method Get -Path "$apiRoot/clients?clientId=$([Uri]::EscapeDataString($ClientId))")
    if ($matches.Count -gt 1) { throw "Found multiple Keycloak clients named $ClientId." }
    if ($matches.Count -eq 0) {
        Invoke-KeycloakAdminApi -Method Post -Path "$apiRoot/clients" -Body $Representation | Out-Null
    }
    else {
        $client = Invoke-KeycloakAdminApi -Method Get -Path "$apiRoot/clients/$($matches[0].id)"
        foreach ($property in $Representation.Keys) {
            $client | Add-Member -MemberType NoteProperty -Name $property -Value $Representation[$property] -Force
        }
        Invoke-KeycloakAdminApi -Method Put -Path "$apiRoot/clients/$($client.id)" -Body $client | Out-Null
    }
    return Get-KeycloakClient -ClientId $ClientId
}

function Get-AuthorizationItems {
    param([Parameter(Mandatory)][string]$Path)
    return @(Invoke-KeycloakAdminApi -Method Get -Path $Path)
}

function Get-AuthorizationResource {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Name)
    $matches = @(Get-AuthorizationItems -Path $Path | Where-Object name -eq $Name)
    if ($matches.Count -gt 1) { throw "Found multiple Authorization Services resources named '$Name'." }
    $resource = if ($matches.Count -eq 1) { $matches[0] } else { $null }
    if ($resource -and [string]::IsNullOrWhiteSpace($resource.id) -and -not [string]::IsNullOrWhiteSpace($resource._id)) {
        $resource | Add-Member -NotePropertyName id -NotePropertyValue $resource._id
    }
    return $resource
}

function Ensure-AuthorizationScope {
    param([Parameter(Mandatory)][string]$Name)
    $path = "$script:authorizationRoot/scope"
    $items = Get-AuthorizationItems -Path $path
    $matches = @($items | Where-Object name -eq $Name)
    if ($matches.Count -gt 1) { throw "Found multiple Authorization Services scopes named '$Name'." }
    $scope = if ($matches.Count -eq 1) { $matches[0] } else { $null }
    if (-not $scope) {
        Invoke-KeycloakAdminApi -Method Post -Path $path -Body @{ name = $Name } | Out-Null
        $items = Get-AuthorizationItems -Path $path
        $scope = $items | Where-Object name -eq $Name | Select-Object -First 1
    }
    if (-not $scope -or [string]::IsNullOrWhiteSpace($scope.id)) { throw "Could not create or resolve catalog scope $Name with an identifier." }
    return $scope
}

function Ensure-RolePolicy {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][object]$Role
    )
    $path = "$script:authorizationRoot/policy"
    $matches = @(Get-AuthorizationItems -Path $path | Where-Object name -eq $Name)
    if ($matches.Count -gt 1) { throw "Found multiple Authorization Services policies named '$Name'." }
    $policy = if ($matches.Count -eq 1) { $matches[0] } else { $null }
    $body = @{
        name = $Name
        type = 'role'
        logic = 'POSITIVE'
        decisionStrategy = 'UNANIMOUS'
        roles = @(@{ id = $Role.id; required = $true })
    }
    if ($policy) {
        if ([string]::IsNullOrWhiteSpace($policy.id)) { throw "Authorization Services policy '$Name' has no identifier." }
        $body.id = $policy.id
        Invoke-KeycloakAdminApi -Method Put -Path "$path/role/$($policy.id)" -Body $body | Out-Null
        return $policy
    }
    Invoke-KeycloakAdminApi -Method Post -Path "$path/role" -Body $body | Out-Null
    $created = @(Get-AuthorizationItems -Path $path | Where-Object name -eq $Name)
    if ($created.Count -ne 1 -or [string]::IsNullOrWhiteSpace($created[0].id)) {
        throw "Could not create or resolve Authorization Services policy '$Name'."
    }
    return $created[0]
}

function Ensure-ScopePermission {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][object]$Resource,
        [Parameter(Mandatory)][object]$Scope,
        [Parameter(Mandatory)][object]$Policy
    )
    $path = "$script:authorizationRoot/permission"
    foreach ($reference in @($Resource.id, $Scope.name, $Policy.id)) {
        if ([string]::IsNullOrWhiteSpace([string]$reference)) { throw "Permission '$Name' has an incomplete resource, scope, or policy reference." }
    }
    $matches = @(Get-AuthorizationItems -Path $path | Where-Object name -eq $Name)
    if ($matches.Count -gt 1) { throw "Found multiple Authorization Services permissions named '$Name'." }
    $permission = if ($matches.Count -eq 1) { $matches[0] } else { $null }
    $body = @{
        name = $Name
        type = 'scope'
        logic = 'POSITIVE'
        decisionStrategy = 'UNANIMOUS'
        resources = @($Resource.id)
        scopes = @($Scope.name)
        policies = @($Policy.id)
    }
    if ($permission) {
        if ([string]::IsNullOrWhiteSpace($permission.id)) { throw "Authorization Services permission '$Name' has no identifier." }
        $body.id = $permission.id
        Invoke-KeycloakAdminApi -Method Put -Path "$path/scope/$($permission.id)" -Body $body | Out-Null
        return
    }
    Invoke-KeycloakAdminApi -Method Post -Path "$path/scope" -Body $body | Out-Null
    $created = @(Get-AuthorizationItems -Path $path | Where-Object name -eq $Name)
    if ($created.Count -ne 1 -or [string]::IsNullOrWhiteSpace($created[0].id)) {
        throw "Could not create or resolve Authorization Services permission '$Name'."
    }
}

$realmRoles = @(
    @{ name = 'identity.users.read'; description = 'Read users in the Identity Admin API.' }
    @{ name = 'identity.users.write'; description = 'Create, update, disable, and assign permitted roles to users.' }
    @{ name = 'identity.roles.read'; description = 'Read realm roles in the Identity Admin API.' }
    @{ name = 'identity.roles.write'; description = 'Manage non-administrative realm roles.' }
    @{ name = 'identity.clients.read'; description = 'Read clients in the Identity Admin API.' }
    @{ name = 'identity.clients.write'; description = 'Create approved OIDC client templates.' }
    @{ name = 'identity.authorization.read'; description = 'Read Authorization Services resources, scopes, policies, and permissions.' }
    @{ name = 'identity.authorization.write'; description = 'Manage Authorization Services resources, scopes, policies, and permissions.' }
    @{ name = 'catalog-reader'; description = 'May read catalog products through the catalog authorization policy.' }
    @{ name = 'catalog-editor'; description = 'May update catalog products through the catalog authorization policy.' }
)
foreach ($roleDefinition in $realmRoles) {
    Ensure-RealmRole -Name $roleDefinition.name -Description $roleDefinition.description | Out-Null
}

$rolesScope = Get-KeycloakClientScope -Name 'roles'
$profileScope = Get-KeycloakClientScope -Name 'profile'
$emailScope = Get-KeycloakClientScope -Name 'email'
$adminApiScope = Get-KeycloakClientScope -Name 'kc-admin-api'
foreach ($builtInScope in @($rolesScope, $profileScope, $emailScope, $adminApiScope)) {
    if (-not $builtInScope) { throw 'A required built-in Keycloak client scope is unavailable.' }
}

$apiAudienceScope = Ensure-KeycloakClientScope -Name 'api-audience'
Ensure-ProtocolMapper -ClientScope $apiAudienceScope -Representation @{
    name = 'cleanarchitecture-api-audience'
    protocol = 'openid-connect'
    protocolMapper = 'oidc-audience-mapper'
    consentRequired = $false
    config = @{
        'included.client.audience' = 'cleanarchitecture-api'
        'id.token.claim' = 'false'
        'access.token.claim' = 'true'
    }
}
$adminApiAudienceScope = Ensure-KeycloakClientScope -Name 'admin-api-audience'
Ensure-ProtocolMapper -ClientScope $adminApiAudienceScope -Representation @{
    name = 'cleanarchitecture-admin-api-audience'
    protocol = 'openid-connect'
    protocolMapper = 'oidc-audience-mapper'
    consentRequired = $false
    config = @{
        'included.client.audience' = 'cleanarchitecture-admin-api'
        'id.token.claim' = 'false'
        'access.token.claim' = 'true'
    }
}
$monolithApiAudienceScope = Ensure-KeycloakClientScope -Name 'monolith-api-audience'
Ensure-ProtocolMapper -ClientScope $monolithApiAudienceScope -Representation @{
    name = 'cleanarchitecture-monolith-api-audience'
    protocol = 'openid-connect'
    protocolMapper = 'oidc-audience-mapper'
    consentRequired = $false
    config = @{
        'included.client.audience' = 'cleanarchitecture-monolith-api'
        'id.token.claim' = 'false'
        'access.token.claim' = 'true'
    }
}

$businessScopes = @('customers.read', 'customers.write', 'catalog.read', 'catalog.write', 'orders.read', 'orders.write')
foreach ($scopeName in $businessScopes) {
    Ensure-KeycloakClientScope -Name $scopeName -Attributes @{
        'include.in.token.scope' = 'true'
        'display.on.consent.screen' = 'false'
    } | Out-Null
}

function Get-ConfiguredUriList {
    param([Parameter(Mandatory)][string]$EnvironmentVariableName, [Parameter(Mandatory)][string[]]$DefaultValues)
    $rawValue = [Environment]::GetEnvironmentVariable($EnvironmentVariableName)
    if ([string]::IsNullOrWhiteSpace($rawValue)) { return $DefaultValues }

    try { $parsedValues = ConvertFrom-Json -InputObject $rawValue }
    catch { throw "Environment setting $EnvironmentVariableName must be a JSON string array." }
    if ($null -eq $parsedValues -or $parsedValues -is [string]) {
        throw "Environment setting $EnvironmentVariableName must be a JSON string array."
    }
    return @($parsedValues)
}

$microservicesRedirectUris = @(Get-ConfiguredUriList -EnvironmentVariableName 'KEYCLOAK_MICROSERVICES_REDIRECT_URIS' -DefaultValues @('http://localhost:5173', 'http://localhost:8080'))
$microservicesWebOrigins = @(Get-ConfiguredUriList -EnvironmentVariableName 'KEYCLOAK_MICROSERVICES_WEB_ORIGINS' -DefaultValues @('http://localhost:5173', 'http://localhost:8080'))
$monolithRedirectUris = @(Get-ConfiguredUriList -EnvironmentVariableName 'KEYCLOAK_MONOLITH_REDIRECT_URIS' -DefaultValues @('http://localhost:5173', 'http://localhost:8080'))
$monolithWebOrigins = @(Get-ConfiguredUriList -EnvironmentVariableName 'KEYCLOAK_MONOLITH_WEB_ORIGINS' -DefaultValues @('http://localhost:5173', 'http://localhost:8080'))
$adminPortalRedirectUris = @(Get-ConfiguredUriList -EnvironmentVariableName 'KEYCLOAK_ADMIN_PORTAL_REDIRECT_URIS' -DefaultValues @('http://localhost:5174/'))
$adminPortalWebOrigins = @(Get-ConfiguredUriList -EnvironmentVariableName 'KEYCLOAK_ADMIN_PORTAL_WEB_ORIGINS' -DefaultValues @('http://localhost:5174'))

$clientDefinitions = @(
    @{
        ClientId = 'cleanarchitecture-api'
        Representation = @{
            clientId = 'cleanarchitecture-api'
            name = 'Clean Architecture API resource'
            enabled = $true
            protocol = 'openid-connect'
            publicClient = $false
            bearerOnly = $false
            standardFlowEnabled = $false
            directAccessGrantsEnabled = $false
            serviceAccountsEnabled = $true
            authorizationServicesEnabled = $true
        }
        DefaultScopes = @()
        OptionalScopes = @()
    }
    @{
        ClientId = 'cleanarchitecture-admin-api'
        Representation = @{
            clientId = 'cleanarchitecture-admin-api'
            name = 'Identity Admin API audience'
            enabled = $true
            protocol = 'openid-connect'
            publicClient = $false
            bearerOnly = $true
            standardFlowEnabled = $false
            directAccessGrantsEnabled = $false
            serviceAccountsEnabled = $false
        }
        DefaultScopes = @()
        OptionalScopes = @()
    }
    @{
        ClientId = 'cleanarchitecture-provisioner'
        Representation = @{
            clientId = 'cleanarchitecture-provisioner'
            name = 'Identity Admin server-side Keycloak provisioning'
            enabled = $true
            protocol = 'openid-connect'
            publicClient = $false
            bearerOnly = $false
            standardFlowEnabled = $false
            directAccessGrantsEnabled = $false
            serviceAccountsEnabled = $true
            fullScopeAllowed = $false
        }
        DefaultScopes = @('roles', 'kc-admin-api')
        OptionalScopes = @()
    }
    @{
        ClientId = 'cleanarchitecture-ui'
        Representation = @{
            clientId = 'cleanarchitecture-ui'
            name = 'Clean Architecture Storefront'
            enabled = $true
            protocol = 'openid-connect'
            publicClient = $true
            standardFlowEnabled = $true
            directAccessGrantsEnabled = $false
            serviceAccountsEnabled = $false
            redirectUris = $microservicesRedirectUris
            webOrigins = $microservicesWebOrigins
            attributes = @{
                'pkce.code.challenge.method' = 'S256'
                'post.logout.redirect.uris' = $microservicesRedirectUris -join '##'
            }
        }
        DefaultScopes = @('profile', 'email', 'roles', 'api-audience')
        OptionalScopes = $businessScopes
    }
    @{
        ClientId = 'cleanarchitecture-monolith-api'
        Representation = @{
            clientId = 'cleanarchitecture-monolith-api'
            name = 'Clean Architecture Monolith API resource'
            enabled = $true
            protocol = 'openid-connect'
            publicClient = $false
            bearerOnly = $true
            standardFlowEnabled = $false
            directAccessGrantsEnabled = $false
            serviceAccountsEnabled = $false
        }
        DefaultScopes = @()
        OptionalScopes = @()
    }
    @{
        ClientId = 'cleanarchitecture-monolith-ui'
        Representation = @{
            clientId = 'cleanarchitecture-monolith-ui'
            name = 'Clean Architecture Monolith Storefront'
            enabled = $true
            protocol = 'openid-connect'
            publicClient = $true
            standardFlowEnabled = $true
            directAccessGrantsEnabled = $false
            serviceAccountsEnabled = $false
            redirectUris = $monolithRedirectUris
            webOrigins = $monolithWebOrigins
            attributes = @{
                'pkce.code.challenge.method' = 'S256'
                'post.logout.redirect.uris' = $monolithRedirectUris -join '##'
            }
        }
        DefaultScopes = @('profile', 'email', 'roles', 'monolith-api-audience')
        OptionalScopes = $businessScopes
    }
    @{
        ClientId = 'cleanarchitecture-admin-ui'
        Representation = @{
            clientId = 'cleanarchitecture-admin-ui'
            name = 'Identity Admin Portal'
            enabled = $true
            protocol = 'openid-connect'
            publicClient = $true
            standardFlowEnabled = $true
            directAccessGrantsEnabled = $false
            serviceAccountsEnabled = $false
            redirectUris = $adminPortalRedirectUris
            webOrigins = $adminPortalWebOrigins
            attributes = @{
                'pkce.code.challenge.method' = 'S256'
                'post.logout.redirect.uris' = $adminPortalRedirectUris -join '##'
            }
        }
        DefaultScopes = @('profile', 'email', 'roles', 'admin-api-audience')
        OptionalScopes = @()
    }
)
$managedClientScopeNames = @('profile', 'email', 'roles', 'api-audience', 'admin-api-audience', 'monolith-api-audience', 'kc-admin-api') + $businessScopes

foreach ($clientDefinition in $clientDefinitions) {
    $client = Ensure-KeycloakClient -ClientId $clientDefinition.ClientId -Representation $clientDefinition.Representation
    Sync-ClientScopeMappings `
        -ClientId $client.id `
        -DefaultScopeNames $clientDefinition.DefaultScopes `
        -OptionalScopeNames $clientDefinition.OptionalScopes `
        -ManagedScopeNames $managedClientScopeNames
}

$provisioner = Get-KeycloakClient -ClientId 'cleanarchitecture-provisioner'
$provisionerRepresentation = Invoke-KeycloakAdminApi -Method Get -Path "$apiRoot/clients/$($provisioner.id)"
$provisionerRepresentation.secret = $env:KEYCLOAK_PROVISIONER_CLIENT_SECRET
Invoke-KeycloakAdminApi -Method Put -Path "$apiRoot/clients/$($provisioner.id)" -Body $provisionerRepresentation | Out-Null

$realmManagement = Get-KeycloakClient -ClientId 'realm-management'
$serviceAccount = Invoke-KeycloakAdminApi -Method Get -Path "$apiRoot/clients/$($provisioner.id)/service-account-user"
$requiredManagementRoles = @(
    'query-users', 'manage-users', 'view-realm', 'manage-realm',
    'query-clients', 'view-clients', 'manage-clients', 'view-authorization', 'manage-authorization'
)
$assignedRoles = @(Invoke-KeycloakAdminApi -Method Get -Path "$apiRoot/users/$($serviceAccount.id)/role-mappings/clients/$($realmManagement.id)")
$requiredManagementRoleRepresentations = @(
    foreach ($roleName in $requiredManagementRoles) {
        $role = Invoke-KeycloakAdminApi -Method Get -Path "$apiRoot/clients/$($realmManagement.id)/roles/$([Uri]::EscapeDataString($roleName))" -AllowNotFound
        if (-not $role) { throw "Required Keycloak realm-management role '$roleName' is unavailable." }
        $role
    }
)
$requiredManagementRoleIds = @($requiredManagementRoleRepresentations | ForEach-Object id)
$extraManagementRoles = @($assignedRoles | Where-Object { $_.id -notin $requiredManagementRoleIds })
if ($extraManagementRoles.Count -gt 0) {
    Invoke-KeycloakAdminApi -Method Delete `
        -Path "$apiRoot/users/$($serviceAccount.id)/role-mappings/clients/$($realmManagement.id)" `
        -Body $extraManagementRoles | Out-Null
}
$rolesToAssign = @($requiredManagementRoleRepresentations | Where-Object { -not ($assignedRoles | Where-Object id -eq $_.id) })
if ($rolesToAssign.Count -gt 0) {
    Invoke-KeycloakAdminApi -Method Post `
        -Path "$apiRoot/users/$($serviceAccount.id)/role-mappings/clients/$($realmManagement.id)" `
        -Body $rolesToAssign | Out-Null
}
Ensure-ClientRoleScopeMappings -ClientId $provisioner.id -RoleClientId $realmManagement.id -Roles $requiredManagementRoleRepresentations

$apiClient = Get-KeycloakClient -ClientId 'cleanarchitecture-api'
$script:authorizationRoot = "$apiRoot/clients/$($apiClient.id)/authz/resource-server"
$readScope = Ensure-AuthorizationScope -Name 'read'
$updateScope = Ensure-AuthorizationScope -Name 'update'
$catalogResource = Get-AuthorizationResource -Path "$authorizationRoot/resource" -Name 'catalog/products'
if ($catalogResource) {
    if ([string]::IsNullOrWhiteSpace($catalogResource.id)) { throw 'The existing catalog/products resource has no identifier.' }
    $resourceRepresentation = Invoke-KeycloakAdminApi -Method Get -Path "$authorizationRoot/resource/$($catalogResource.id)"
    $resourceRepresentation.name = 'catalog/products'
    $resourceRepresentation.displayName = 'Catalog products'
    $resourceRepresentation.type = 'urn:cleanarchitecture:resources:catalog-products'
    $resourceRepresentation.uris = @('/api/catalog/products', '/api/catalog/products/*')
    $resourceRepresentation.scopes = @(
        @{ id = $readScope.id; name = $readScope.name }
        @{ id = $updateScope.id; name = $updateScope.name }
    )
    Invoke-KeycloakAdminApi -Method Put -Path "$authorizationRoot/resource/$($catalogResource.id)" -Body $resourceRepresentation | Out-Null
}
else {
    Invoke-KeycloakAdminApi -Method Post -Path "$authorizationRoot/resource" -Body @{
        name = 'catalog/products'
        displayName = 'Catalog products'
        type = 'urn:cleanarchitecture:resources:catalog-products'
        uris = @('/api/catalog/products', '/api/catalog/products/*')
        scopes = @(@{ name = 'read' }, @{ name = 'update' })
    } | Out-Null
}
$catalogResource = Get-AuthorizationResource -Path "$authorizationRoot/resource" -Name 'catalog/products'
if ([string]::IsNullOrWhiteSpace($catalogResource.id)) { throw 'Could not create or resolve the catalog/products authorization resource identifier.' }

$readerRole = Invoke-KeycloakAdminApi -Method Get -Path "$apiRoot/roles/catalog-reader"
$editorRole = Invoke-KeycloakAdminApi -Method Get -Path "$apiRoot/roles/catalog-editor"
$readerPolicy = Ensure-RolePolicy -Name 'catalog-reader-policy' -Role $readerRole
$editorPolicy = Ensure-RolePolicy -Name 'catalog-editor-policy' -Role $editorRole
Ensure-ScopePermission -Name 'catalog-read-permission' -Resource $catalogResource -Scope $readScope -Policy $readerPolicy
Ensure-ScopePermission -Name 'catalog-update-permission' -Resource $catalogResource -Scope $updateScope -Policy $editorPolicy

Write-Output 'Keycloak admin bootstrap complete: provisioner roles and catalog Authorization Services are configured.'