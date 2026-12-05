$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http

if ([string]::IsNullOrWhiteSpace($env:KEYCLOAK_ADMIN_USERNAME) -or [string]::IsNullOrWhiteSpace($env:KEYCLOAK_ADMIN_PASSWORD)) {
    throw 'Set local-only KEYCLOAK_ADMIN_USERNAME and KEYCLOAK_ADMIN_PASSWORD before starting Compose.'
}

$keycloakPort = if ([string]::IsNullOrWhiteSpace($env:KEYCLOAK_HOST_PORT)) { '8280' } else { $env:KEYCLOAK_HOST_PORT }
$keycloakUrl = if ([string]::IsNullOrWhiteSpace($env:KEYCLOAK_URL)) { "http://localhost:$keycloakPort" } else { $env:KEYCLOAK_URL.TrimEnd('/') }

$adminTokenResponse = Invoke-RestMethod -Method Post `
    -Uri "$keycloakUrl/realms/master/protocol/openid-connect/token" `
    -ContentType 'application/x-www-form-urlencoded' `
    -Body @{ grant_type = 'password'; client_id = 'admin-cli'; username = $env:KEYCLOAK_ADMIN_USERNAME; password = $env:KEYCLOAK_ADMIN_PASSWORD }
$adminHeaders = @{ Authorization = "Bearer $($adminTokenResponse.access_token)" }
$runId = [guid]::NewGuid().ToString('N').Substring(0, 12)
$testClientId = "smoke-client-$runId"
$testUserIds = @()
$testClientInternalId = $null
$demoHttpClient = $null
$catalogHttpClient = [System.Net.Http.HttpClient]::new()

function Get-SmokeToken {
    param([Parameter(Mandatory)][string]$Username, [Parameter(Mandatory)][string]$Password)
    $response = Invoke-RestMethod -Method Post `
        -Uri "$keycloakUrl/realms/cleanarchitecture/protocol/openid-connect/token" `
        -ContentType 'application/x-www-form-urlencoded' `
        -Body @{ grant_type = 'password'; client_id = $testClientId; username = $Username; password = $Password; scope = 'openid customers.read customers.write catalog.read catalog.write orders.read orders.write' }
    return $response.access_token
}

function Get-SmokeTokenClaims {
    param([Parameter(Mandatory)][string]$Token)
    $segments = $Token.Split('.')
    if ($segments.Length -ne 3) { throw 'The local smoke received a malformed JWT.' }
    $payloadPart = $segments[1].Replace('-', '+').Replace('_', '/')
    if (($payloadPart.Length % 4) -eq 2) { $payloadPart += '==' }
    elseif (($payloadPart.Length % 4) -eq 3) { $payloadPart += '=' }
    return [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($payloadPart)) | ConvertFrom-Json
}

function Get-CatalogRpt {
    param([Parameter(Mandatory)][string]$AccessToken, [Parameter(Mandatory)][string]$Scope)
    if ($Scope -notin @('read', 'update')) { throw "Unsupported Catalog Authorization Services scope '$Scope'." }
    return Invoke-RestMethod -Method Post `
        -Uri "$keycloakUrl/realms/cleanarchitecture/protocol/openid-connect/token" `
        -Headers @{ Authorization = "Bearer $AccessToken" } `
        -ContentType 'application/x-www-form-urlencoded' `
        -Body @{ grant_type = 'urn:ietf:params:oauth:grant-type:uma-ticket'; audience = 'cleanarchitecture-api'; permission = "catalog/products#$Scope" }
}

function Invoke-CatalogApi {
    param(
        [Parameter(Mandatory)][string]$Method,
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$AccessToken,
        [AllowNull()][object]$Body
    )

    $request = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::new($Method), "http://localhost:8081$Path")
    $request.Headers.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $AccessToken)
    if ($null -ne $Body) {
        $json = ConvertTo-Json -InputObject $Body -Depth 20 -Compress
        $request.Content = [System.Net.Http.StringContent]::new($json, [Text.Encoding]::UTF8, 'application/json')
    }
    $response = $catalogHttpClient.SendAsync($request).GetAwaiter().GetResult()
    $result = [pscustomobject]@{
        StatusCode = [int]$response.StatusCode
        Body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    }
    $response.Dispose()
    $request.Dispose()
    return $result
}

try {
    Invoke-RestMethod -Method Post -Uri "$keycloakUrl/admin/realms/cleanarchitecture/clients" `
        -Headers $adminHeaders -ContentType 'application/json' -Body (@{
            clientId = $testClientId
            name = 'Disposable local smoke-test client'
            enabled = $true
            protocol = 'openid-connect'
            publicClient = $true
            standardFlowEnabled = $false
            directAccessGrantsEnabled = $true
            serviceAccountsEnabled = $false
        } | ConvertTo-Json -Depth 20) | Out-Null
    $testClients = @(Invoke-RestMethod -Method Get `
        -Uri "$keycloakUrl/admin/realms/cleanarchitecture/clients?clientId=$testClientId" -Headers $adminHeaders)
    if ($testClients.Count -ne 1) { throw 'Could not resolve the disposable local smoke-test client.' }
    $testClientInternalId = $testClients[0].id

    $clientScopes = Invoke-RestMethod -Method Get -Uri "$keycloakUrl/admin/realms/cleanarchitecture/client-scopes" -Headers $adminHeaders
    foreach ($scopeName in @('roles', 'profile', 'email', 'api-audience', 'customers.read', 'customers.write', 'catalog.read', 'catalog.write', 'orders.read', 'orders.write')) {
        $scope = @($clientScopes | Where-Object { $_.name -eq $scopeName } | Select-Object -First 1)
        if ($scope.Count -ne 1) { throw "Required Keycloak client scope '$scopeName' was not found." }
        $mappingType = if ($scopeName -in @('roles', 'profile', 'email', 'api-audience')) { 'default' } else { 'optional' }
        Invoke-RestMethod -Method Put `
            -Uri "$keycloakUrl/admin/realms/cleanarchitecture/clients/$testClientInternalId/$mappingType-client-scopes/$($scope[0].id)" `
            -Headers $adminHeaders | Out-Null
    }

    $userPassword = "LocalOnly_$runId`!Aa1"
    $username = "smoke-$runId"
    $deniedUsername = "smoke-no-catalog-role-$runId"
    foreach ($userDefinition in @(
        @{ Username = $username; Roles = @('catalog-reader', 'catalog-editor') }
        @{ Username = $deniedUsername; Roles = @() }
    )) {
        Invoke-RestMethod -Method Post -Uri "$keycloakUrl/admin/realms/cleanarchitecture/users" `
            -Headers $adminHeaders -ContentType 'application/json' -Body (@{
                username = $userDefinition.Username
                email = "$($userDefinition.Username)@example.test"
                firstName = 'Smoke'
                lastName = 'Test'
                enabled = $true
                emailVerified = $true
                credentials = @(@{ type = 'password'; value = $userPassword; temporary = $false })
                requiredActions = @()
            } | ConvertTo-Json -Depth 20) | Out-Null
        $createdUsers = @(Invoke-RestMethod -Method Get `
            -Uri "$keycloakUrl/admin/realms/cleanarchitecture/users?username=$([Uri]::EscapeDataString($userDefinition.Username))&exact=true" `
            -Headers $adminHeaders)
        if ($createdUsers.Count -ne 1) { throw "Could not resolve disposable user $($userDefinition.Username)." }
        $testUserIds += $createdUsers[0].id

        if ($userDefinition.Roles.Count -gt 0) {
            $roleMappings = @(
                foreach ($roleName in $userDefinition.Roles) {
                    Invoke-RestMethod -Method Get `
                        -Uri "$keycloakUrl/admin/realms/cleanarchitecture/roles/$roleName" -Headers $adminHeaders
                }
            )
            Invoke-RestMethod -Method Post `
                -Uri "$keycloakUrl/admin/realms/cleanarchitecture/users/$($createdUsers[0].id)/role-mappings/realm" `
                -Headers $adminHeaders -ContentType 'application/json' `
                -Body ($roleMappings | ConvertTo-Json -Depth 20) | Out-Null
        }
    }

    $accessToken = Get-SmokeToken -Username $username -Password $userPassword
    $deniedAccessToken = Get-SmokeToken -Username $deniedUsername -Password $userPassword
    $claims = Get-SmokeTokenClaims -Token $accessToken
    if (($claims.aud -join ',') -notmatch 'cleanarchitecture-api') { throw 'Access token audience does not include cleanarchitecture-api.' }
    if (($claims.scope -split ' ') -notcontains 'orders.write') { throw 'Access token is missing orders.write.' }
    if (($claims.scope -split ' ') -notcontains 'catalog.read' -or ($claims.scope -split ' ') -notcontains 'catalog.write') {
        throw 'The original user access token is missing the coarse catalog read/write scopes required to request an RPT.'
    }
    if (@($claims.realm_access.roles) -notcontains 'catalog-editor' -or @($claims.realm_access.roles) -notcontains 'catalog-reader') {
        throw 'The local test user token is missing assigned catalog roles.'
    }
    $headers = @{ Authorization = "Bearer $accessToken" }

    $authorizationMode = if ([string]::IsNullOrWhiteSpace($env:CATALOG_AUTHORIZATION_MODE)) { 'TokenPermissions' } else { $env:CATALOG_AUTHORIZATION_MODE }
    if ($authorizationMode -notin @('TokenPermissions', 'RemoteDecision')) {
        throw 'CATALOG_AUTHORIZATION_MODE must be TokenPermissions or RemoteDecision.'
    }
    if ($authorizationMode -eq 'TokenPermissions') {
        $catalogReadToken = (Get-CatalogRpt -AccessToken $accessToken -Scope 'read').access_token
        $catalogUpdateToken = (Get-CatalogRpt -AccessToken $accessToken -Scope 'update').access_token
        $catalogReadClaims = Get-SmokeTokenClaims -Token $catalogReadToken
        $catalogUpdateClaims = Get-SmokeTokenClaims -Token $catalogUpdateToken
        $readPermissions = @($catalogReadClaims.authorization.permissions)
        $updatePermissions = @($catalogUpdateClaims.authorization.permissions)
        if (-not (@($readPermissions | Where-Object { $_.rsname -eq 'catalog/products' -and @($_.scopes) -contains 'read' }).Count)) {
            throw 'Keycloak did not grant catalog/products#read in the requested RPT.'
        }
        if (-not (@($updatePermissions | Where-Object { $_.rsname -eq 'catalog/products' -and @($_.scopes) -contains 'update' }).Count)) {
            $grants = @($updatePermissions | ForEach-Object { "$($_.rsname)#$(@($_.scopes) -join ',')" })
            throw "Keycloak did not grant catalog/products#update in the requested RPT. Returned permissions: $($grants -join '; ')."
        }
    }
    else {
        $catalogReadToken = $accessToken
        $catalogUpdateToken = $accessToken
    }

    $deniedRead = Invoke-CatalogApi -Method 'GET' -Path '/api/catalog/products?limit=1' -AccessToken $deniedAccessToken -Body $null
    if ($deniedRead.StatusCode -ne 403) { throw "Catalog read without catalog-reader role returned HTTP $($deniedRead.StatusCode), expected 403." }
    $deniedUpdate = Invoke-CatalogApi -Method 'POST' -Path '/api/catalog/products' -AccessToken $deniedAccessToken -Body @{
        sku = "DENY-$runId"
        name = 'Denied sample'
        priceMinor = 100
        currencyCode = 'INR'
        attributes = @{}
    }
    if ($deniedUpdate.StatusCode -ne 403) { throw "Catalog update without catalog-editor role returned HTTP $($deniedUpdate.StatusCode), expected 403." }

    $authorizationProduct = Invoke-CatalogApi -Method 'POST' -Path '/api/catalog/products' -AccessToken $catalogUpdateToken -Body @{
        sku = "AUTH-$runId"
        name = 'Authorization smoke product'
        priceMinor = 100
        currencyCode = 'INR'
        attributes = @{}
    }
    if ($authorizationProduct.StatusCode -ne 201) { throw "Catalog update permission returned HTTP $($authorizationProduct.StatusCode), expected 201." }
    $authorizationProductModel = $authorizationProduct.Body | ConvertFrom-Json
    $allowedRead = Invoke-CatalogApi -Method 'GET' -Path "/api/catalog/products/$($authorizationProductModel.id)" -AccessToken $catalogReadToken -Body $null
    if ($allowedRead.StatusCode -ne 200) { throw "Catalog read permission returned HTTP $($allowedRead.StatusCode), expected 200." }
    $allowedUpdate = Invoke-CatalogApi -Method 'PUT' -Path "/api/catalog/products/$($authorizationProductModel.id)" -AccessToken $catalogUpdateToken -Body @{
        name = 'Authorization smoke product updated'
        priceMinor = 200
        currencyCode = 'INR'
        attributes = @{}
        expectedVersion = 1
    }
    if ($allowedUpdate.StatusCode -ne 200) { throw "Catalog update permission returned HTTP $($allowedUpdate.StatusCode), expected 200." }

    $customer = Invoke-RestMethod -Method Post -Uri 'http://localhost:8086/api/customers' -Headers $headers `
        -ContentType 'application/json' -Body (@{
            name = 'Ada Lovelace'
            email = "buyer-$runId@example.test"
            phone = '+15550100'
            emailNotificationsConsented = $true
            smsNotificationsConsented = $false
        } | ConvertTo-Json)

    $product = Invoke-RestMethod -Method Post -Uri 'http://localhost:8081/api/catalog/products' `
        -Headers @{ Authorization = "Bearer $catalogUpdateToken" } `
        -ContentType 'application/json' -Body (@{
            sku = "BAG-$runId"
            name = 'Travel bag'
            priceMinor = 1299
            currencyCode = 'INR'
            attributes = @{ category = 'travel'; color = 'navy' }
        } | ConvertTo-Json -Depth 10)

    Invoke-RestMethod -Method Put -Uri "http://localhost:8082/api/inventory/$($product.id)?availableQuantity=5" `
        -Headers $headers | Out-Null

    $order = Invoke-RestMethod -Method Post -Uri 'http://localhost:8082/api/orders' `
        -Headers (@{ Authorization = "Bearer $accessToken"; 'Idempotency-Key' = "order-$runId" }) `
        -ContentType 'application/json' -Body (@{
            customerId = $customer.id
            items = @(@{ productId = $product.id; quantity = 1; catalogVersion = $product.version })
        } | ConvertTo-Json -Depth 10)

    $payment = Invoke-RestMethod -Method Post -Uri "http://localhost:8082/api/orders/$($order.id)/payment-session" `
        -Headers (@{ Authorization = "Bearer $accessToken"; 'Idempotency-Key' = "payment-$runId" }) `
        -ContentType 'application/json' -Body (@{ gateway = 'Demo'; method = 'Upi' } | ConvertTo-Json)
    if ($payment.status -ne 'RequiresAction' -or -not $payment.checkoutUrl) { throw 'The demo hosted-checkout session was not created.' }
    if ($order.totalMinor -ne 1299 -or @($order.items).Count -ne 1 -or $order.items[0].unitPriceMinor -ne 1299 -or $order.items[0].quantity -ne 1) {
        throw 'The persisted order response did not reconcile its item snapshot and total.'
    }

    $handler = [System.Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    $demoHttpClient = [System.Net.Http.HttpClient]::new($handler)
    $demoResponse = $demoHttpClient.PostAsync("http://localhost:8083/demo/payments/$($payment.id)/complete", $null).GetAwaiter().GetResult()
    if ([int]$demoResponse.StatusCode -ne 302) { throw "Demo completion returned HTTP $([int]$demoResponse.StatusCode)." }
    $demoResponse.Dispose()

    $paymentStatus = $null
    $orderState = $null
    $projection = $null
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        Start-Sleep -Seconds 1
        $paymentStatus = Invoke-RestMethod -Method Get -Uri "http://localhost:8082/api/orders/$($order.id)/payment" -Headers $headers
        $orderState = Invoke-RestMethod -Method Get -Uri "http://localhost:8082/api/orders/$($order.id)" -Headers $headers
        try { $projection = Invoke-RestMethod -Method Get -Uri "http://localhost:8085/api/analytics/orders/$($order.id)" -Headers $headers }
        catch { $projection = $null }
        if ($projection -and $projection.totalMinor -eq 1299 -and $paymentStatus.status -eq 'Captured' -and $orderState.status -eq 'Paid') { break }
    }

    if ($paymentStatus.status -ne 'Captured') { throw "Payment did not reach Captured; status=$($paymentStatus.status)." }
    if ($orderState.status -ne 'Paid') { throw "Order did not consume the captured payment event; status=$($orderState.status)." }
    if ($orderState.totalMinor -ne 1299 -or @($orderState.items).Count -ne 1 -or $orderState.items[0].unitPriceMinor -ne 1299) {
        throw 'The stored order line and total did not reconcile after capture.'
    }
    if (-not $projection -or $projection.totalMinor -ne 1299 -or @($projection.lines).Count -ne 1 -or $projection.paymentStatus -ne 'Captured') {
        throw 'Analytics projection did not reconcile order lines, total, and captured payment state.'
    }

    $refund = Invoke-RestMethod -Method Post -Uri "http://localhost:8082/api/orders/$($order.id)/refund" `
        -Headers (@{ Authorization = "Bearer $accessToken"; 'Idempotency-Key' = "refund-$runId" })
    if ($refund.status -ne 'Refunded') { throw "The local demo refund did not complete; status=$($refund.status)." }
    $refundedPayment = $null
    $refundedOrder = $null
    $refundedProjection = $null
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        Start-Sleep -Seconds 1
        $refundedPayment = Invoke-RestMethod -Method Get -Uri "http://localhost:8082/api/orders/$($order.id)/payment" -Headers $headers
        $refundedOrder = Invoke-RestMethod -Method Get -Uri "http://localhost:8082/api/orders/$($order.id)" -Headers $headers
        try { $refundedProjection = Invoke-RestMethod -Method Get -Uri "http://localhost:8085/api/analytics/orders/$($order.id)" -Headers $headers }
        catch { $refundedProjection = $null }
        if ($refundedPayment.status -eq 'Refunded' -and $refundedOrder.status -eq 'Refunded' -and $refundedProjection.paymentStatus -eq 'Refunded') { break }
    }
    if ($refundedPayment.status -ne 'Refunded') { throw "Payment status did not update to Refunded; status=$($refundedPayment.status)." }
    if ($refundedOrder.status -ne 'Refunded') { throw "Order did not consume the refunded payment event; status=$($refundedOrder.status)." }
    if (-not $refundedProjection -or $refundedProjection.paymentStatus -ne 'Refunded' -or $refundedProjection.totalMinor -ne 1299) {
        throw 'Analytics projection did not reconcile the final refunded payment state and order total.'
    }

    Write-Output "Microservice E2E passed for synthetic order $($order.id): verified OIDC scopes, Catalog policy allow/deny, persisted order lines/total, Paid/Refunded settlement, fan-out event delivery, consent-aware notification, and analytics projection."
}
finally {
    if ($demoHttpClient) { $demoHttpClient.Dispose() }
    if ($catalogHttpClient) { $catalogHttpClient.Dispose() }
    try {
        foreach ($userId in $testUserIds) {
            Invoke-RestMethod -Method Delete -Uri "$keycloakUrl/admin/realms/cleanarchitecture/users/$userId" `
                -Headers $adminHeaders | Out-Null
        }
        if ($testClientInternalId) {
            Invoke-RestMethod -Method Delete -Uri "$keycloakUrl/admin/realms/cleanarchitecture/clients/$testClientInternalId" `
                -Headers $adminHeaders | Out-Null
        }
    }
    catch { Write-Warning 'Failed to remove a disposable smoke-test user or client; inspect the local realm manually.' }
}