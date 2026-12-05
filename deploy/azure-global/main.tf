locals {
  tags = merge(var.tags, { Project = var.name })
}

resource "azurerm_cdn_frontdoor_profile" "global" {
  name                = "${var.name}-afd"
  resource_group_name = var.resource_group_name
  sku_name            = "Premium_AzureFrontDoor"
  tags                = local.tags
}

resource "azurerm_cdn_frontdoor_endpoint" "global" {
  name                     = var.frontdoor_endpoint_name
  cdn_frontdoor_profile_id = azurerm_cdn_frontdoor_profile.global.id
  enabled                  = true
  tags                     = local.tags
}

resource "azurerm_cdn_frontdoor_custom_domain" "storefront" {
  name                     = "${var.name}-storefront"
  cdn_frontdoor_profile_id = azurerm_cdn_frontdoor_profile.global.id
  dns_zone_id              = var.dns_zone_id
  host_name                = var.application_hostname
  tls {
    certificate_type = "ManagedCertificate"
    minimum_version  = "TLS12"
  }
}

resource "azurerm_cdn_frontdoor_origin_group" "regional" {
  name                     = "${var.name}-regional-origins"
  cdn_frontdoor_profile_id = azurerm_cdn_frontdoor_profile.global.id
  session_affinity_enabled = false

  load_balancing {
    additional_latency_in_milliseconds = 50
    sample_size                        = 4
    successful_samples_required        = 3
  }

  health_probe {
    protocol            = "Https"
    interval_in_seconds = 30
    path                = "/health/ready"
    request_type        = "GET"
  }
}

resource "azurerm_cdn_frontdoor_origin" "primary" {
  name                           = "primary-region"
  cdn_frontdoor_origin_group_id  = azurerm_cdn_frontdoor_origin_group.regional.id
  enabled                        = true
  host_name                      = var.primary_origin_hostname
  origin_host_header             = var.primary_origin_hostname
  http_port                      = 80
  https_port                     = 443
  priority                       = 1
  weight                         = 1000
  certificate_name_check_enabled = true
}

resource "azurerm_cdn_frontdoor_origin" "secondary" {
  name                           = "secondary-region"
  cdn_frontdoor_origin_group_id  = azurerm_cdn_frontdoor_origin_group.regional.id
  enabled                        = true
  host_name                      = var.secondary_origin_hostname
  origin_host_header             = var.secondary_origin_hostname
  http_port                      = 80
  https_port                     = 443
  priority                       = 2
  weight                         = 1000
  certificate_name_check_enabled = true
}

resource "azurerm_cdn_frontdoor_rule_set" "origin_header" {
  name                     = "OriginHeader"
  cdn_frontdoor_profile_id = azurerm_cdn_frontdoor_profile.global.id
}

resource "azurerm_cdn_frontdoor_rule" "origin_verification" {
  name                      = "SetOriginVerification"
  cdn_frontdoor_rule_set_id = azurerm_cdn_frontdoor_rule_set.origin_header.id
  order                     = 1
  behavior_on_match         = "Continue"

  actions {
    request_header_action {
      header_action = "Overwrite"
      header_name   = "X-Origin-Verify"
      value         = var.origin_verify_header_value
    }
  }
}

resource "azurerm_cdn_frontdoor_route" "dynamic" {
  name                            = "dynamic-and-api"
  cdn_frontdoor_endpoint_id       = azurerm_cdn_frontdoor_endpoint.global.id
  cdn_frontdoor_origin_group_id   = azurerm_cdn_frontdoor_origin_group.regional.id
  cdn_frontdoor_origin_ids        = [azurerm_cdn_frontdoor_origin.primary.id, azurerm_cdn_frontdoor_origin.secondary.id]
  cdn_frontdoor_custom_domain_ids = [azurerm_cdn_frontdoor_custom_domain.storefront.id]
  cdn_frontdoor_rule_set_ids      = [azurerm_cdn_frontdoor_rule_set.origin_header.id]
  enabled                         = true
  forwarding_protocol             = "HttpsOnly"
  https_redirect_enabled          = true
  patterns_to_match               = ["/*"]
  supported_protocols             = ["Https"]
  link_to_default_domain          = false
  depends_on                      = [azurerm_cdn_frontdoor_rule.origin_verification]
}

resource "azurerm_cdn_frontdoor_route" "assets" {
  name                            = "immutable-assets"
  cdn_frontdoor_endpoint_id       = azurerm_cdn_frontdoor_endpoint.global.id
  cdn_frontdoor_origin_group_id   = azurerm_cdn_frontdoor_origin_group.regional.id
  cdn_frontdoor_origin_ids        = [azurerm_cdn_frontdoor_origin.primary.id, azurerm_cdn_frontdoor_origin.secondary.id]
  cdn_frontdoor_custom_domain_ids = [azurerm_cdn_frontdoor_custom_domain.storefront.id]
  cdn_frontdoor_rule_set_ids      = [azurerm_cdn_frontdoor_rule_set.origin_header.id]
  enabled                         = true
  forwarding_protocol             = "HttpsOnly"
  https_redirect_enabled          = true
  patterns_to_match               = ["/assets/*"]
  supported_protocols             = ["Https"]
  link_to_default_domain          = false

  cache {
    query_string_caching_behavior = "IgnoreQueryString"
    compression_enabled           = true
    content_types_to_compress = [
      "application/javascript",
      "application/json",
      "text/css",
      "text/html",
      "text/javascript",
      "text/plain",
      "text/xml"
    ]
  }

  depends_on = [azurerm_cdn_frontdoor_rule.origin_verification]
}

resource "azurerm_cdn_frontdoor_firewall_policy" "global" {
  name                = "${replace(var.name, "-", "")}waf"
  resource_group_name = var.resource_group_name
  sku_name            = "Premium_AzureFrontDoor"
  enabled             = true
  mode                = "Prevention"
  tags                = local.tags

  custom_rule {
    name                           = "PerIpRateLimit"
    enabled                        = true
    priority                       = 1
    type                           = "RateLimitRule"
    rate_limit_duration_in_minutes = 1
    rate_limit_threshold           = var.rate_limit_per_minute
    action                         = "Block"

    match_condition {
      match_variable = "RemoteAddr"
      operator       = "IPMatch"
      match_values   = ["0.0.0.0/0"]
    }
  }

  managed_rule {
    type    = "Microsoft_DefaultRuleSet"
    version = "2.1"
    action  = "Block"
  }
}

resource "azurerm_cdn_frontdoor_security_policy" "global" {
  name                     = "${var.name}-waf-association"
  cdn_frontdoor_profile_id = azurerm_cdn_frontdoor_profile.global.id

  security_policies {
    firewall {
      cdn_frontdoor_firewall_policy_id = azurerm_cdn_frontdoor_firewall_policy.global.id

      association {
        domain {
          cdn_frontdoor_domain_id = azurerm_cdn_frontdoor_custom_domain.storefront.id
        }
        patterns_to_match = ["/*"]
      }
    }
  }
}

resource "azurerm_dns_cname_record" "storefront" {
  name                = var.application_dns_record_name
  zone_name           = var.dns_zone_name
  resource_group_name = var.dns_zone_resource_group_name
  ttl                 = 60
  record              = azurerm_cdn_frontdoor_endpoint.global.host_name
}

resource "azurerm_monitor_diagnostic_setting" "frontdoor" {
  name                       = "${var.name}-frontdoor-diagnostics"
  target_resource_id         = azurerm_cdn_frontdoor_profile.global.id
  log_analytics_workspace_id = var.log_analytics_workspace_id

  enabled_log { category = "FrontDoorAccessLog" }
  enabled_log { category = "FrontDoorHealthProbeLog" }
  enabled_log { category = "FrontDoorWebApplicationFirewallLog" }
  enabled_metric { category = "AllMetrics" }
}