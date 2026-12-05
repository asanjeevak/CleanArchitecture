variable "subscription_id" {
  type        = string
  description = "Azure subscription for this regional stamp."
}

variable "tenant_id" {
  type        = string
  description = "Microsoft Entra tenant containing the API and SPA registrations."
}

variable "resource_group_name" {
  type        = string
  description = "Existing resource group for the application resources."
}

variable "location" {
  type        = string
  description = "Azure region for the regional Container App."
}

variable "name" {
  type        = string
  description = "Lowercase resource name prefix."
  default     = "cleanarchitecture"
}

variable "container_app_environment_id" {
  type        = string
  description = "Existing VNet-integrated Azure Container Apps environment ID."
}

variable "container_registry_id" {
  type        = string
  description = "Existing Azure Container Registry resource ID."
}

variable "container_registry_login_server" {
  type        = string
  description = "Existing ACR login server hostname."
}

variable "container_image" {
  type        = string
  description = "Immutable API image reference including digest or release tag."
}

variable "key_vault_id" {
  type        = string
  description = "Existing Key Vault resource ID."
}

variable "database_connection_secret_uri" {
  type        = string
  description = "Versionless Key Vault secret URI containing the complete database connection string."
  sensitive   = true
}

variable "origin_verify_secret_uri" {
  type        = string
  description = "Versionless Key Vault secret URI containing the high-entropy Front Door origin verification value."
  sensitive   = true
}

variable "api_identifier_uri" {
  type        = string
  description = "Microsoft Entra API application identifier URI/audience."

  validation {
    condition     = startswith(var.api_identifier_uri, "api://") || startswith(var.api_identifier_uri, "https://")
    error_message = "api_identifier_uri must use an api:// or HTTPS URI."
  }
}

variable "application_origin" {
  type        = string
  description = "HTTPS storefront origin used for SPA redirect/logout URLs, without a trailing slash."

  validation {
    condition     = startswith(var.application_origin, "https://") && !endswith(var.application_origin, "/")
    error_message = "application_origin must be an HTTPS origin without a trailing slash."
  }
}

variable "database_provider" {
  type        = string
  description = "Database:Provider value."
  default     = "PostgreSql"

  validation {
    condition     = contains(["SqlServer", "PostgreSql"], var.database_provider)
    error_message = "database_provider must be SqlServer or PostgreSql."
  }
}

variable "write_enabled" {
  type        = bool
  description = "Whether this region is the active database writer. Keep false on standby until promotion."
  default     = true
}

variable "min_replicas" {
  type        = number
  description = "Minimum API replicas for the regional stamp."
  default     = 2
}

variable "max_replicas" {
  type        = number
  description = "Maximum API replicas; set from load testing and downstream connection budgets."
  default     = 10
}

variable "tags" {
  type        = map(string)
  description = "Tags applied to Azure resources."
  default     = {}
}