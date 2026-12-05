variable "subscription_id" {
  type        = string
  description = "Subscription containing the Front Door profile and DNS zone."
}

variable "resource_group_name" {
  type        = string
  description = "Existing resource group for global routing resources."
}

variable "location" {
  type        = string
  description = "Azure resource location for Front Door profile metadata and diagnostics."
  default     = "global"
}

variable "name" {
  type        = string
  description = "Global Front Door resource prefix."
  default     = "cleanarchitecture"
}

variable "frontdoor_endpoint_name" {
  type        = string
  description = "Globally unique Front Door endpoint label, e.g. a lowercase project/environment suffix."
}

variable "application_hostname" {
  type        = string
  description = "Public custom domain name for the SPA/API."
}

variable "dns_zone_id" {
  type        = string
  description = "Existing Azure DNS zone ID containing application_hostname."
}

variable "dns_zone_name" {
  type        = string
  description = "Existing Azure DNS zone name."
}

variable "dns_zone_resource_group_name" {
  type        = string
  description = "Resource group containing the Azure DNS zone."
}

variable "application_dns_record_name" {
  type        = string
  description = "Subdomain label inside the zone; use a subdomain rather than an apex CNAME."
}

variable "primary_origin_hostname" {
  type        = string
  description = "Primary Container App FQDN from the regional deployment."
}

variable "secondary_origin_hostname" {
  type        = string
  description = "Warm-standby Container App FQDN from the secondary region."
}

variable "origin_verify_header_value" {
  type        = string
  description = "Same high-entropy origin verification value configured in both regional API apps via Key Vault."
  sensitive   = true
}

variable "log_analytics_workspace_id" {
  type        = string
  description = "Existing Log Analytics workspace resource ID for Front Door diagnostics."
}

variable "rate_limit_per_minute" {
  type        = number
  description = "Front Door WAF per-IP request threshold; tune using observed traffic."
  default     = 1200
}

variable "tags" {
  type        = map(string)
  description = "Tags applied to global resources."
  default     = {}
}