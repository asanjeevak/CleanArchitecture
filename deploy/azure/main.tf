data "azuread_client_config" "current" {}

locals {
  api_scopes = ["customers.read", "customers.write", "catalog.read", "catalog.write", "orders.read", "orders.write"]
  oidc_scopes = concat(["openid", "profile", "email"], [
    for scope in local.api_scopes : "${var.api_identifier_uri}/${scope}"
  ])
  tags = merge(var.tags, { Project = var.name })
}

resource "random_uuid" "api_scope" {
  for_each = toset(local.api_scopes)
}

resource "azuread_application" "api" {
  display_name     = "${var.name}-api"
  sign_in_audience = "AzureADMyOrg"
  owners           = [data.azuread_client_config.current.object_id]
  identifier_uris  = [var.api_identifier_uri]

  api {
    requested_access_token_version = 2

    dynamic "oauth2_permission_scope" {
      for_each = local.api_scopes
      content {
        admin_consent_description  = "Allow the application to use ${oauth2_permission_scope.value}."
        admin_consent_display_name = oauth2_permission_scope.value
        enabled                    = true
        id                         = random_uuid.api_scope[oauth2_permission_scope.value].result
        type                       = "User"
        user_consent_description   = "Allow this client to use ${oauth2_permission_scope.value}."
        user_consent_display_name  = oauth2_permission_scope.value
        value                      = oauth2_permission_scope.value
      }
    }
  }
}

resource "azuread_application" "web" {
  display_name     = "${var.name}-storefront"
  sign_in_audience = "AzureADMyOrg"
  owners           = [data.azuread_client_config.current.object_id]

  single_page_application {
    redirect_uris = [
      "${var.application_origin}/",
      "http://localhost:5173/",
      "http://localhost:8080/"
    ]
  }

  required_resource_access {
    resource_app_id = azuread_application.api.client_id
    dynamic "resource_access" {
      for_each = local.api_scopes
      content {
        id   = random_uuid.api_scope[resource_access.value].result
        type = "Scope"
      }
    }
  }
}

resource "azuread_service_principal" "api" {
  client_id                    = azuread_application.api.client_id
  app_role_assignment_required = true
  owners                       = [data.azuread_client_config.current.object_id]
}

resource "azuread_service_principal" "web" {
  client_id                    = azuread_application.web.client_id
  app_role_assignment_required = false
  owners                       = [data.azuread_client_config.current.object_id]
}

resource "azurerm_user_assigned_identity" "runtime" {
  name                = "${var.name}-runtime"
  location            = var.location
  resource_group_name = var.resource_group_name
  tags                = local.tags
}

resource "azurerm_role_assignment" "acr_pull" {
  scope                = var.container_registry_id
  role_definition_name = "AcrPull"
  principal_id         = azurerm_user_assigned_identity.runtime.principal_id
  principal_type       = "ServicePrincipal"
}

resource "azurerm_role_assignment" "key_vault_read" {
  scope                = var.key_vault_id
  role_definition_name = "Key Vault Secrets User"
  principal_id         = azurerm_user_assigned_identity.runtime.principal_id
  principal_type       = "ServicePrincipal"
}

resource "azurerm_container_app" "api" {
  name                         = "${var.name}-api"
  resource_group_name          = var.resource_group_name
  container_app_environment_id = var.container_app_environment_id
  revision_mode                = "Single"
  tags                         = local.tags

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.runtime.id]
  }

  registry {
    server   = var.container_registry_login_server
    identity = azurerm_user_assigned_identity.runtime.id
  }

  secret {
    name                = "database-connection"
    key_vault_secret_id = var.database_connection_secret_uri
    identity            = azurerm_user_assigned_identity.runtime.id
  }

  secret {
    name                = "origin-verify"
    key_vault_secret_id = var.origin_verify_secret_uri
    identity            = azurerm_user_assigned_identity.runtime.id
  }

  ingress {
    external_enabled           = true
    target_port                = 8080
    transport                  = "http"
    allow_insecure_connections = false

    traffic_weight {
      percentage      = 100
      latest_revision = true
    }
  }

  template {
    min_replicas = var.min_replicas
    max_replicas = var.max_replicas

    container {
      name   = "api"
      image  = var.container_image
      cpu    = 0.5
      memory = "1Gi"

      env {
        name  = "ASPNETCORE_ENVIRONMENT"
        value = "Production"
      }
      env {
        name  = "ASPNETCORE_HTTP_PORTS"
        value = "8080"
      }
      env {
        name  = "Database__Provider"
        value = var.database_provider
      }
      env {
        name  = "Availability__WriteEnabled"
        value = tostring(var.write_enabled)
      }
      env {
        name  = "Authentication__Authority"
        value = "https://login.microsoftonline.com/${var.tenant_id}/v2.0"
      }
      env {
        name  = "Authentication__Audience"
        value = var.api_identifier_uri
      }
      env {
        name  = "Authentication__ClientId"
        value = azuread_application.web.client_id
      }
      env {
        name  = "Authentication__Scopes"
        value = join(" ", local.oidc_scopes)
      }
      env {
        name  = "Edge__RequireOriginVerification"
        value = "true"
      }
      env {
        name        = "Edge__OriginVerifyValue"
        secret_name = "origin-verify"
      }
      env {
        name        = "ConnectionStrings__DefaultConnection"
        secret_name = "database-connection"
      }

      liveness_probe {
        transport = "HTTP"
        port      = 8080
        path      = "/health/live"
      }
      readiness_probe {
        transport = "HTTP"
        port      = 8080
        path      = "/health/ready"
      }
    }
  }

  depends_on = [azurerm_role_assignment.acr_pull, azurerm_role_assignment.key_vault_read]
}

resource "azurerm_container_app_job" "migration" {
  name                         = "${var.name}-migration"
  location                     = var.location
  resource_group_name          = var.resource_group_name
  container_app_environment_id = var.container_app_environment_id
  replica_timeout_in_seconds   = 1800
  replica_retry_limit          = 0
  tags                         = local.tags

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.runtime.id]
  }

  registry {
    server   = var.container_registry_login_server
    identity = azurerm_user_assigned_identity.runtime.id
  }

  secret {
    name                = "database-connection"
    key_vault_secret_id = var.database_connection_secret_uri
    identity            = azurerm_user_assigned_identity.runtime.id
  }

  manual_trigger_config {
    parallelism              = 1
    replica_completion_count = 1
  }

  template {
    container {
      name    = "migration"
      image   = var.container_image
      command = ["/app/run-migrations.sh"]
      cpu     = 0.5
      memory  = "1Gi"

      env {
        name  = "ASPNETCORE_ENVIRONMENT"
        value = "Production"
      }
      env {
        name  = "Database__Provider"
        value = var.database_provider
      }
      env {
        name  = "Availability__WriteEnabled"
        value = tostring(var.write_enabled)
      }
      env {
        name  = "Authentication__Authority"
        value = "https://login.microsoftonline.com/${var.tenant_id}/v2.0"
      }
      env {
        name  = "Authentication__Audience"
        value = var.api_identifier_uri
      }
      env {
        name  = "Authentication__ClientId"
        value = azuread_application.web.client_id
      }
      env {
        name  = "Authentication__Scopes"
        value = join(" ", local.oidc_scopes)
      }
      env {
        name        = "ConnectionStrings__DefaultConnection"
        secret_name = "database-connection"
      }
    }
  }

  depends_on = [azurerm_role_assignment.acr_pull, azurerm_role_assignment.key_vault_read]
}