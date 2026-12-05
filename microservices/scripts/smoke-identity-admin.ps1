$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http

foreach ($name in @('KEYCLOAK_ADMIN_USERNAME', 'KEYCLOAK_ADMIN_PASSWORD')) {
    if ([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($name))) {
        throw "Set local-only $name to run the disposable Identity Admin smoke test."
    }
}

$keycloakPort = if ([string]::IsNullOrWhiteSpace($env:KEYCLOAK_HOST_PORT)) { '8280' } else { $env:KEYCLOAK_HOST_PORT }
$keycloakUrl = if ($env:KEYCLOAK_URL) { $env:KEYCLOAK_URL.TrimEnd('/') } else { "http://localhost:$keycloakPort" }
$apiUrl = if ($env:IDENTITY_ADMIN_API_URL) { $env:IDENTITY_ADMIN_API_URL.TrimEnd('/') } else { 'http://localhost:8087' }
$monolithApiUrl = if ($env:MONOLITH_API_URL) { $env:MONOLITH_API_URL.TrimEnd('/') } else { 'http://localhost:8080' }
foreach ($url in @($keycloakUrl, $apiUrl, $monolithApiUrl)) {
    $parsedUrl = $null
    if (-not [Uri]::TryCreate($url, [UriKind]::Absolute, [ref]$parsedUrl) -or -not $parsedUrl.IsLoopback) {
        throw 'The smoke test only permits loopback Keycloak and Identity Admin API URLs.'
    }
}

$http = [System.Net.Http.HttpClient]::new()
$realm = 'cleanarchitecture'
$realmRoot = "/admin/realms/$realm"
$testId = [guid]::NewGuid().ToString('N')
$testPassword = [guid]::NewGuid().ToString('N') + 'A1!'
$testClientId = "smoke-$testId"
$testAdminUsername = "smoke-admin-$testId"
$testBasicUsername = "smoke-basic-$testId"
$apiCreatedUsername = "smoke-api-$testId"
$smokeScopeName = "smoke-scope-$testId"
$createdApiClientId = "portal-$testId"
$createdScopeId = $null
$createdResourceId = $null
$createdPolicyId = $null
$createdPermissionId = $null
$smokeResourceName = "smoke-resource-$testId"
$smokePolicyName = "smoke-policy-$testId"
$smokePermissionName = "smoke-permission-$testId"
$adminToken = $null

function Invoke-KeycloakAdmin {
    param([Parameter(Mandatory)][string]$Method, [Parameter(Mandatory)][string]$Path, [object]$Body)
    $request = @{ Method = $Method; Uri = "$keycloakUrl$Path"; Headers = @{ Authorization = "Bearer $adminToken" } }
    if ($null -ne $Body) {
        $request.ContentType = 'application/json'
        $request.Body = ConvertTo-Json -InputObject $Body -Depth 20 -Compress
    }
    $response = Invoke-RestMethod @request
    Write-Output $response
}

function Invoke-Api {
    param(
        [Parameter(Mandatory)][string]$Method,
        [Parameter(Mandatory)][string]$Path,
        [string]$AccessToken,
        [object]$Body,
        [string]$BaseUrl = $apiUrl
    )
    $request = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::new($Method), "$BaseUrl$Path")
    if ($AccessToken) {
        $request.Headers.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $AccessToken)
    }
    if ($null -ne $Body) {
        $json = ConvertTo-Json -InputObject $Body -Depth 20 -Compress
        $request.Content = [System.Net.Http.StringContent]::new($json, [Text.Encoding]::UTF8, 'application/json')
    }
    $response = $http.SendAsync($request).GetAwaiter().GetResult()
    $result = [pscustomobject]@{
        StatusCode = [int]$response.StatusCode
        Body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    }
    $response.Dispose()
    $request.Dispose()
    return $result
}

function Get-TestToken {
    param([Parameter(Mandatory)][string]$Username, [Parameter(Mandatory)][string]$Password, [string]$Scope = 'openid')
    $token = Invoke-RestMethod -Method Post `
        -Uri "$keycloakUrl/realms/$realm/protocol/openid-connect/token" `
        -ContentType 'application/x-www-form-urlencoded' `
        -Body @{ grant_type = 'password'; client_id = $testClientId; username = $Username; password = $Password; scope = $Scope }
    return $token.access_token
}

try {
    $masterToken = Invoke-RestMethod -Method Post `
        -Uri "$keycloakUrl/realms/master/protocol/openid-connect/token" `
        -ContentType 'application/x-www-form-urlencoded' `
        -Body @{ grant_type = 'password'; client_id = 'admin-cli'; username = $env:KEYCLOAK_ADMIN_USERNAME; password = $env:KEYCLOAK_ADMIN_PASSWORD }
    $adminToken = $masterToken.access_token

    Invoke-KeycloakAdmin -Method Post -Path "$realmRoot/clients" -Body @{
        clientId = $testClientId
        name = 'Disposable Identity Admin smoke client'
        enabled = $true
        protocol = 'openid-connect'
        publicClient = $true
        fullScopeAllowed = $false
        standardFlowEnabled = $false
        directAccessGrantsEnabled = $true
        serviceAccountsEnabled = $false
    } | Out-Null
    $testClient = @(Invoke-KeycloakAdmin -Method Get -Path "$realmRoot/clients?clientId=$testClientId")
    if ($testClient.Count -ne 1) { throw 'Could not resolve the disposable test client.' }
    $clientScopes = @(Invoke-KeycloakAdmin -Method Get -Path "$realmRoot/client-scopes")
    foreach ($scopeName in @('roles', 'profile', 'email', 'admin-api-audience', 'monolith-api-audience')) {
        $scope = @($clientScopes | Where-Object name -eq $scopeName | Select-Object -First 1)
        if ($scope.Count -ne 1) { throw "Required client scope '$scopeName' was not found." }
        Invoke-KeycloakAdmin -Method Put -Path "$realmRoot/clients/$($testClient[0].id)/default-client-scopes/$($scope[0].id)" -Body $null | Out-Null
    }
    $identityAdminRoleNames = @(
        'identity.users.read', 'identity.users.write',
        'identity.roles.read', 'identity.roles.write',
        'identity.clients.read', 'identity.clients.write',
        'identity.authorization.read', 'identity.authorization.write'
    )
    $testClientRoleNames = @($identityAdminRoleNames + @('catalog-reader', 'catalog-editor'))
    $testClientRoleRepresentations = @(
        foreach ($roleName in $testClientRoleNames) {
            Invoke-KeycloakAdmin -Method Get -Path "$realmRoot/roles/$roleName"
        }
    )
    Invoke-KeycloakAdmin -Method Post -Path "$realmRoot/clients/$($testClient[0].id)/scope-mappings/realm" -Body $testClientRoleRepresentations | Out-Null
    $customerReadScope = @($clientScopes | Where-Object name -eq 'customers.read' | Select-Object -First 1)
    if ($customerReadScope.Count -ne 1) { throw 'Required customers.read client scope was not found.' }
    Invoke-KeycloakAdmin -Method Put -Path "$realmRoot/clients/$($testClient[0].id)/optional-client-scopes/$($customerReadScope[0].id)" -Body $null | Out-Null

    foreach ($username in @($testAdminUsername, $testBasicUsername)) {
        Invoke-KeycloakAdmin -Method Post -Path "$realmRoot/users" -Body @{
            username = $username
            email = "$username@example.test"
            firstName = 'Smoke'
            lastName = 'Admin'
            enabled = $true
            emailVerified = $true
            credentials = @(@{ type = 'password'; value = $testPassword; temporary = $false })
        } | Out-Null
        $user = @(Invoke-KeycloakAdmin -Method Get -Path "$realmRoot/users?username=$([Uri]::EscapeDataString($username))&exact=true")
        if ($user.Count -ne 1) { throw "Could not resolve disposable user $username." }

        if ($username -eq $testAdminUsername) {
            $roleRepresentations = @(
                foreach ($roleName in $identityAdminRoleNames) {
                    Invoke-KeycloakAdmin -Method Get -Path "$realmRoot/roles/$roleName"
                }
            )
            Invoke-KeycloakAdmin -Method Post -Path "$realmRoot/users/$($user[0].id)/role-mappings/realm" -Body $roleRepresentations | Out-Null
        }
    }

    $basicToken = Get-TestToken -Username $testBasicUsername -Password $testPassword
    $userToken = Get-TestToken -Username $testAdminUsername -Password $testPassword
    $encodedPayload = $userToken.Split('.')[1].Replace('-', '+').Replace('_', '/')
    $encodedPayload += '=' * ((4 - ($encodedPayload.Length % 4)) % 4)
    $claims = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($encodedPayload)) | ConvertFrom-Json
    if (@($claims.aud) -notcontains 'cleanarchitecture-admin-api') { throw 'The test administrator token is missing the Admin API audience.' }

    $deadline = (Get-Date).AddSeconds(30)
    $apiReady = $false
    while ((Get-Date) -lt $deadline) {
        try {
            $health = Invoke-Api -Method Get -Path '/health/ready' -AccessToken '' -Body $null
            if ($health.StatusCode -eq 200) { $apiReady = $true; break }
        }
        catch { Start-Sleep -Seconds 2 }
    }
    if (-not $apiReady) { throw 'Identity Admin API readiness check failed; ensure the service is running and provisioned.' }

    $anonymous = Invoke-Api -Method Get -Path '/api/admin/users?first=0&max=20' -AccessToken '' -Body $null
    $forbidden = Invoke-Api -Method Get -Path '/api/admin/users?first=0&max=20' -AccessToken $basicToken -Body $null
    $authorized = Invoke-Api -Method Get -Path '/api/admin/users?first=0&max=20' -AccessToken $userToken -Body $null
    if ($anonymous.StatusCode -ne 401 -or $forbidden.StatusCode -ne 403 -or $authorized.StatusCode -ne 200) {
        throw "Expected 401/403/200 authorization outcomes; observed $($anonymous.StatusCode)/$($forbidden.StatusCode)/$($authorized.StatusCode)."
    }

    $createdUser = Invoke-Api -Method Post -Path '/api/admin/users' -AccessToken $userToken -Body @{
        username = $apiCreatedUsername
        email = "$apiCreatedUsername@example.test"
        firstName = 'Smoke'
        lastName = 'User'
        roles = @('catalog-reader')
    }
    if ($createdUser.StatusCode -ne 201) { throw "API user creation failed with HTTP $($createdUser.StatusCode)." }
    $createdUserModel = $createdUser.Body | ConvertFrom-Json
    $apiCreatedUserId = $createdUserModel.id
    if (-not $createdUserModel.passwordSetupRequired -or $createdUserModel.roles -notcontains 'catalog-reader' -or
        $createdUser.Body -match '"password"\s*:|"credentials"\s*:') { throw 'The created user response had invalid role/setup status or exposed credentials.' }
    $userUpdated = Invoke-Api -Method Put -Path "/api/admin/users/$($createdUserModel.id)" -AccessToken $userToken -Body @{
        email = "updated-$apiCreatedUsername@example.test"
        firstName = 'Updated'
        lastName = 'Smoke'
    }
    if ($userUpdated.StatusCode -ne 204) { throw 'User update failed.' }
    $rolesUpdated = Invoke-Api -Method Put -Path "/api/admin/users/$($createdUserModel.id)/roles" -AccessToken $userToken -Body @{ roles = @('catalog-editor') }
    if ($rolesUpdated.StatusCode -ne 204) { throw 'User role assignment update failed.' }
    $userDetails = Invoke-Api -Method Get -Path "/api/admin/users/$($createdUserModel.id)" -AccessToken $userToken -Body $null
    if (($userDetails.Body | ConvertFrom-Json).roles -notcontains 'catalog-editor') { throw 'Updated user role was not returned.' }
    $emailSetup = Invoke-Api -Method Post -Path "/api/admin/users/$($createdUserModel.id)/password-setup-email" -AccessToken $userToken -Body $null
    if ($emailSetup.StatusCode -ne 409) { throw 'Password setup email did not fail clearly while SMTP actions are disabled.' }

    $monolithClients = @(Invoke-KeycloakAdmin -Method Get -Path "$realmRoot/clients?clientId=cleanarchitecture-monolith-ui")
    if ($monolithClients.Count -ne 1 -or -not $monolithClients[0].publicClient -or
        -not $monolithClients[0].standardFlowEnabled -or $monolithClients[0].directAccessGrantsEnabled -or
        $monolithClients[0].attributes.'pkce.code.challenge.method' -ne 'S256' -or
        @($monolithClients[0].redirectUris | Where-Object { $_ -notin @('http://localhost:5173', 'http://localhost:8080') }).Count -gt 0 -or
        @($monolithClients[0].redirectUris).Count -ne 2) {
        throw 'The monolith client did not have the expected public PKCE, disabled direct-grant, and exact redirect configuration.'
    }
    $createdUserRepresentation = Invoke-KeycloakAdmin -Method Get -Path "$realmRoot/users/$($createdUserModel.id)"
    $createdUserRepresentation.requiredActions = @()
    Invoke-KeycloakAdmin -Method Put -Path "$realmRoot/users/$($createdUserModel.id)" -Body $createdUserRepresentation | Out-Null
    Invoke-KeycloakAdmin -Method Put -Path "$realmRoot/users/$($createdUserModel.id)/reset-password" -Body @{
        type = 'password'
        value = $testPassword
        temporary = $false
    } | Out-Null
    $monolithToken = Get-TestToken -Username $apiCreatedUsername -Password $testPassword -Scope 'openid customers.read'
    $monolithPayload = $monolithToken.Split('.')[1].Replace('-', '+').Replace('_', '/')
    $monolithPayload += '=' * ((4 - ($monolithPayload.Length % 4)) % 4)
    $monolithClaims = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($monolithPayload)) | ConvertFrom-Json
    if (@($monolithClaims.aud) -notcontains 'cleanarchitecture-monolith-api' -or
        @($monolithClaims.aud) -contains 'cleanarchitecture-api' -or
        $monolithClaims.realm_access.roles -notcontains 'catalog-editor' -or
        ($monolithClaims.scope -split ' ') -notcontains 'customers.read') {
        throw 'The Admin API-created identity did not receive the expected monolith audience, role, and scope token claims.'
    }
    $monolithResponse = Invoke-Api -Method Get -Path '/api/customers' -AccessToken $monolithToken -Body $null -BaseUrl $monolithApiUrl
    if ($monolithResponse.StatusCode -ne 200) {
        throw "The monolith rejected an Admin API-created user token with HTTP $($monolithResponse.StatusCode)."
    }

    $roleName = "smoke-role-$testId"
    $roleCreated = Invoke-Api -Method Post -Path '/api/admin/roles' -AccessToken $userToken -Body @{ name = $roleName; description = 'Disposable smoke role' }
    if ($roleCreated.StatusCode -ne 201) { throw 'Realm role creation failed.' }
    $roleUpdated = Invoke-Api -Method Put -Path "/api/admin/roles/$roleName" -AccessToken $userToken -Body @{ description = 'Updated disposable smoke role' }
    if ($roleUpdated.StatusCode -ne 204) { throw 'Realm role update failed.' }
    $roleDeleted = Invoke-Api -Method Delete -Path "/api/admin/roles/$roleName" -AccessToken $userToken -Body $null
    if ($roleDeleted.StatusCode -ne 204) { throw 'Realm role deletion failed.' }

    $selfDisable = Invoke-Api -Method Post -Path "/api/admin/users/$($claims.sub)/disable" -AccessToken $userToken -Body $null
    if ($selfDisable.StatusCode -ne 409) { throw 'Self-disable was not blocked.' }

    $clientList = Invoke-Api -Method Get -Path '/api/admin/clients?first=0&max=20' -AccessToken $userToken -Body $null
    if ($clientList.StatusCode -ne 200) { throw 'Client listing endpoint failed.' }
    $publicClient = Invoke-Api -Method Post -Path '/api/admin/clients' -AccessToken $userToken -Body @{
        clientId = "portal-$testId"
        template = 'PublicPkce'
        redirectUris = @('http://localhost:5173/callback')
    }
    if ($publicClient.StatusCode -ne 201 -or $publicClient.Body -match '"secret"\s*:') { throw 'Public PKCE creation failed or returned a secret.' }
    $confidential = Invoke-Api -Method Post -Path '/api/admin/clients' -AccessToken $userToken -Body @{
        clientId = "service-$testId"
        template = 'ConfidentialService'
        redirectUris = @()
    }
    if ($confidential.StatusCode -ne 503 -or $confidential.Body -match '"secret"\s*:') { throw 'Confidential creation did not fail closed without a configured secret store.' }

    foreach ($suffix in @('resources', 'scopes', 'policies', 'permissions')) {
        $listed = Invoke-Api -Method Get -Path "/api/admin/authorization/$suffix" -AccessToken $userToken -Body $null
        if ($listed.StatusCode -ne 200) { throw "Authorization $suffix listing failed." }
    }
    $scopeCreated = Invoke-Api -Method Post -Path '/api/admin/authorization/scopes' -AccessToken $userToken -Body @{ name = $smokeScopeName }
    if ($scopeCreated.StatusCode -ne 202) { throw 'Authorization scope creation failed.' }
    $scopes = (Invoke-Api -Method Get -Path '/api/admin/authorization/scopes' -AccessToken $userToken -Body $null).Body | ConvertFrom-Json
    $scope = @($scopes | Where-Object name -eq $smokeScopeName | Select-Object -First 1)
    if ($scope.Count -ne 1) { throw 'Created authorization scope was not returned by the API.' }
    $createdScopeId = $scope[0].id

    $resource = Invoke-Api -Method Post -Path '/api/admin/authorization/resources' -AccessToken $userToken -Body @{
        name = $smokeResourceName
        displayName = 'Disposable smoke resource'
        type = "urn:cleanarchitecture:smoke:$testId"
        uris = @("/api/smoke/$testId")
        scopes = @($smokeScopeName)
    }
    if ($resource.StatusCode -ne 201) { throw "Authorization resource creation failed with HTTP $($resource.StatusCode)." }
    $resourceModel = $resource.Body | ConvertFrom-Json
    $createdResourceId = $resourceModel.id
    if (-not $createdResourceId) { throw 'Created resource id was missing.' }
    $resourceUpdated = Invoke-Api -Method Put -Path "/api/admin/authorization/resources/$createdResourceId" -AccessToken $userToken -Body @{
        name = $smokeResourceName
        displayName = 'Updated smoke resource'
        type = "urn:cleanarchitecture:smoke:$testId"
        uris = @("/api/smoke/$testId")
        scopes = @($smokeScopeName)
    }
    if ($resourceUpdated.StatusCode -ne 204) { throw "Authorization resource update failed with HTTP $($resourceUpdated.StatusCode): $($resourceUpdated.Body)" }

    $policy = Invoke-Api -Method Post -Path '/api/admin/authorization/policies/roles' -AccessToken $userToken -Body @{
        name = $smokePolicyName
        roleName = 'catalog-reader'
    }
    if ($policy.StatusCode -ne 202) { throw 'Authorization role policy creation failed.' }
    $policies = (Invoke-Api -Method Get -Path '/api/admin/authorization/policies' -AccessToken $userToken -Body $null).Body | ConvertFrom-Json
    $policyModel = @($policies | Where-Object name -eq $smokePolicyName | Select-Object -First 1)
    if ($policyModel.Count -ne 1) { throw 'Created authorization policy was not listed.' }
    $createdPolicyId = $policyModel[0].id
    $policyUpdated = Invoke-Api -Method Put -Path "/api/admin/authorization/policies/roles/$createdPolicyId" -AccessToken $userToken -Body @{
        name = $smokePolicyName
        roleName = 'catalog-editor'
    }
    if ($policyUpdated.StatusCode -ne 204) { throw 'Authorization role policy update failed.' }

    $permission = Invoke-Api -Method Post -Path '/api/admin/authorization/permissions/scopes' -AccessToken $userToken -Body @{
        name = $smokePermissionName
        resourceId = $createdResourceId
        scopeName = $smokeScopeName
        policyIds = @($createdPolicyId)
    }
    if ($permission.StatusCode -ne 202) { throw "Authorization permission creation failed with HTTP $($permission.StatusCode)." }
    $permissions = (Invoke-Api -Method Get -Path '/api/admin/authorization/permissions' -AccessToken $userToken -Body $null).Body | ConvertFrom-Json
    $permissionModel = @($permissions | Where-Object name -eq $smokePermissionName | Select-Object -First 1)
    if ($permissionModel.Count -ne 1) { throw 'Created authorization permission was not listed.' }
    $createdPermissionId = $permissionModel[0].id
    $permissionUpdated = Invoke-Api -Method Put -Path "/api/admin/authorization/permissions/scopes/$createdPermissionId" -AccessToken $userToken -Body @{
        name = $smokePermissionName
        resourceId = $createdResourceId
        scopeName = $smokeScopeName
        policyIds = @($createdPolicyId)
    }
    if ($permissionUpdated.StatusCode -ne 204) { throw 'Authorization permission update failed.' }
    $permissionDeleted = Invoke-Api -Method Delete -Path "/api/admin/authorization/permissions/$createdPermissionId" -AccessToken $userToken -Body $null
    if ($permissionDeleted.StatusCode -ne 204) { throw 'Authorization permission deletion failed.' }
    $createdPermissionId = $null
    $policyDeleted = Invoke-Api -Method Delete -Path "/api/admin/authorization/policies/$createdPolicyId" -AccessToken $userToken -Body $null
    if ($policyDeleted.StatusCode -ne 204) { throw 'Authorization policy deletion failed.' }
    $createdPolicyId = $null
    $resourceDeleted = Invoke-Api -Method Delete -Path "/api/admin/authorization/resources/$createdResourceId" -AccessToken $userToken -Body $null
    if ($resourceDeleted.StatusCode -ne 204) { throw 'Authorization resource deletion failed.' }
    $createdResourceId = $null
    $scopeUpdated = Invoke-Api -Method Put -Path "/api/admin/authorization/scopes/$createdScopeId" -AccessToken $userToken -Body @{ name = "$smokeScopeName-updated" }
    if ($scopeUpdated.StatusCode -ne 204) { throw 'Authorization scope update failed.' }
    $scopeDeleted = Invoke-Api -Method Delete -Path "/api/admin/authorization/scopes/$createdScopeId" -AccessToken $userToken -Body $null
    if ($scopeDeleted.StatusCode -ne 204) { throw 'Authorization scope deletion failed.' }
    $createdScopeId = $null

    $disabled = Invoke-Api -Method Post -Path "/api/admin/users/$($createdUserModel.id)/disable" -AccessToken $userToken -Body $null
    if ($disabled.StatusCode -ne 204) { throw 'User disable lifecycle operation failed.' }

    Write-Output 'Identity Admin smoke passed: authorization, user/role lifecycle, monolith shared-realm token acceptance, PKCE client creation, confidential-client fail-closed, and authorization resource/scope/policy/permission CRUD.'
}
finally {
    if ($adminToken) {
        try {
            $apiClient = @(Invoke-KeycloakAdmin -Method Get -Path "$realmRoot/clients?clientId=cleanarchitecture-api")
            if ($apiClient.Count -eq 1) {
                $authzRoot = "$realmRoot/clients/$($apiClient[0].id)/authz/resource-server"
                $permissions = @(Invoke-KeycloakAdmin -Method Get -Path "$authzRoot/permission")
                foreach ($permission in @($permissions | Where-Object name -eq $smokePermissionName)) {
                    Invoke-KeycloakAdmin -Method Delete -Path "$authzRoot/permission/$($permission.id)" -Body $null | Out-Null
                }
                $policies = @(Invoke-KeycloakAdmin -Method Get -Path "$authzRoot/policy")
                foreach ($policy in @($policies | Where-Object name -eq $smokePolicyName)) {
                    Invoke-KeycloakAdmin -Method Delete -Path "$authzRoot/policy/$($policy.id)" -Body $null | Out-Null
                }
                $resources = @(Invoke-KeycloakAdmin -Method Get -Path "$authzRoot/resource")
                foreach ($resource in @($resources | Where-Object name -eq $smokeResourceName)) {
                    Invoke-KeycloakAdmin -Method Delete -Path "$authzRoot/resource/$($resource._id)" -Body $null | Out-Null
                }
                $scopeItems = @(Invoke-KeycloakAdmin -Method Get -Path "$authzRoot/scope")
                foreach ($scope in @($scopeItems | Where-Object { $_.name -eq $smokeScopeName -or $_.name -eq "$smokeScopeName-updated" })) {
                    Invoke-KeycloakAdmin -Method Delete -Path "$authzRoot/scope/$($scope.id)" -Body $null | Out-Null
                }
            }
        }
        catch { }
        foreach ($username in @($testAdminUsername, $testBasicUsername, $apiCreatedUsername)) {
            try {
                $users = @(Invoke-KeycloakAdmin -Method Get -Path "$realmRoot/users?username=$([Uri]::EscapeDataString($username))&exact=true")
                foreach ($user in $users) { Invoke-KeycloakAdmin -Method Delete -Path "$realmRoot/users/$($user.id)" -Body $null | Out-Null }
            }
            catch { }
        }
        $clientIdsToRemove = @($testClientId)
        if ($createdApiClientId) { $clientIdsToRemove += $createdApiClientId }
        foreach ($clientId in $clientIdsToRemove) {
            try {
                $client = @(Invoke-KeycloakAdmin -Method Get -Path "$realmRoot/clients?clientId=$clientId")
                if ($client.Count -eq 1) { Invoke-KeycloakAdmin -Method Delete -Path "$realmRoot/clients/$($client[0].id)" -Body $null | Out-Null }
            }
            catch { }
        }
    }
    $http.Dispose()
}