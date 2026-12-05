locals {
  tags = merge(var.tags, { Project = var.name })
}

resource "aws_route53_record" "api_primary_a" {
  zone_id        = var.route53_zone_id
  name           = var.api_origin_domain
  type           = "A"
  set_identifier = "primary-a"

  failover_routing_policy { type = "PRIMARY" }

  alias {
    name                   = var.primary_alb_dns_name
    zone_id                = var.primary_alb_zone_id
    evaluate_target_health = true
  }
}

resource "aws_route53_record" "api_secondary_a" {
  zone_id        = var.route53_zone_id
  name           = var.api_origin_domain
  type           = "A"
  set_identifier = "secondary-a"

  failover_routing_policy { type = "SECONDARY" }

  alias {
    name                   = var.secondary_alb_dns_name
    zone_id                = var.secondary_alb_zone_id
    evaluate_target_health = true
  }
}

resource "aws_route53_record" "api_primary_aaaa" {
  zone_id        = var.route53_zone_id
  name           = var.api_origin_domain
  type           = "AAAA"
  set_identifier = "primary-aaaa"

  failover_routing_policy { type = "PRIMARY" }

  alias {
    name                   = var.primary_alb_dns_name
    zone_id                = var.primary_alb_zone_id
    evaluate_target_health = true
  }
}

resource "aws_route53_record" "api_secondary_aaaa" {
  zone_id        = var.route53_zone_id
  name           = var.api_origin_domain
  type           = "AAAA"
  set_identifier = "secondary-aaaa"

  failover_routing_policy { type = "SECONDARY" }

  alias {
    name                   = var.secondary_alb_dns_name
    zone_id                = var.secondary_alb_zone_id
    evaluate_target_health = true
  }
}

resource "aws_wafv2_web_acl" "global" {
  provider = aws.us_east_1

  name  = "${var.name}-cloudfront"
  scope = "CLOUDFRONT"

  default_action {
    allow {}
  }

  rule {
    name     = "rate-limit-per-ip"
    priority = 0

    action {
      block {}
    }
    statement {
      rate_based_statement {
        limit              = var.waf_rate_limit_per_five_minutes
        aggregate_key_type = "IP"
      }
    }
    visibility_config {
      cloudwatch_metrics_enabled = true
      metric_name                = "${var.name}-rate-limit"
      sampled_requests_enabled   = true
    }
  }

  rule {
    name     = "aws-managed-common-rules"
    priority = 10

    override_action {
      none {}
    }
    statement {
      managed_rule_group_statement {
        name        = "AWSManagedRulesCommonRuleSet"
        vendor_name = "AWS"
      }
    }
    visibility_config {
      cloudwatch_metrics_enabled = true
      metric_name                = "${var.name}-common-rules"
      sampled_requests_enabled   = true
    }
  }

  rule {
    name     = "aws-managed-ip-reputation"
    priority = 20

    override_action {
      none {}
    }
    statement {
      managed_rule_group_statement {
        name        = "AWSManagedRulesAmazonIpReputationList"
        vendor_name = "AWS"
      }
    }
    visibility_config {
      cloudwatch_metrics_enabled = true
      metric_name                = "${var.name}-ip-reputation"
      sampled_requests_enabled   = true
    }
  }

  visibility_config {
    cloudwatch_metrics_enabled = true
    metric_name                = "${var.name}-global-waf"
    sampled_requests_enabled   = true
  }
  tags = local.tags
}

resource "aws_cloudwatch_log_group" "waf" {
  provider          = aws.us_east_1
  name              = "aws-waf-logs-${var.name}"
  retention_in_days = 30
  tags              = local.tags
}

resource "aws_wafv2_web_acl_logging_configuration" "global" {
  provider     = aws.us_east_1
  resource_arn = aws_wafv2_web_acl.global.arn
  log_destination_configs = [
    aws_cloudwatch_log_group.waf.arn
  ]

  redacted_fields {
    single_header { name = "authorization" }
  }
}

resource "aws_cloudfront_response_headers_policy" "security" {
  name = "${var.name}-security-headers"
  security_headers_config {
    content_type_options { override = true }
    frame_options {
      frame_option = "DENY"
      override     = true
    }
    referrer_policy {
      referrer_policy = "strict-origin-when-cross-origin"
      override        = true
    }
    strict_transport_security {
      access_control_max_age_sec = 31536000
      include_subdomains         = true
      preload                    = false
      override                   = true
    }
  }
}

resource "aws_cloudfront_distribution" "global" {
  enabled             = true
  comment             = "${var.name} global HTTPS entry point"
  aliases             = [var.application_domain]
  price_class         = var.cloudfront_price_class
  default_root_object = "index.html"
  web_acl_id          = aws_wafv2_web_acl.global.arn
  is_ipv6_enabled     = true

  origin {
    domain_name = var.api_origin_domain
    origin_id   = "regional-api-failover"
    custom_header {
      name  = "X-Origin-Verify"
      value = var.origin_verify_header_value
    }
    custom_origin_config {
      http_port                = 80
      https_port               = 443
      origin_protocol_policy   = "https-only"
      origin_ssl_protocols     = ["TLSv1.2"]
      origin_read_timeout      = 60
      origin_keepalive_timeout = 60
    }
  }

  default_cache_behavior {
    target_origin_id           = "regional-api-failover"
    viewer_protocol_policy     = "redirect-to-https"
    allowed_methods            = ["GET", "HEAD", "OPTIONS", "PUT", "POST", "PATCH", "DELETE"]
    cached_methods             = ["GET", "HEAD"]
    compress                   = true
    cache_policy_id            = "4135ea2d-6df8-44a3-9df3-4b5a84be39ad"
    origin_request_policy_id   = "b689b0a8-53d0-40ab-baf2-68738e2966ac"
    response_headers_policy_id = aws_cloudfront_response_headers_policy.security.id
  }

  ordered_cache_behavior {
    path_pattern               = "/assets/*"
    target_origin_id           = "regional-api-failover"
    viewer_protocol_policy     = "redirect-to-https"
    allowed_methods            = ["GET", "HEAD"]
    cached_methods             = ["GET", "HEAD"]
    compress                   = true
    cache_policy_id            = "658327ea-f89d-4fab-a63d-7e88639e58f6"
    response_headers_policy_id = aws_cloudfront_response_headers_policy.security.id
  }

  restrictions {
    geo_restriction { restriction_type = "none" }
  }

  viewer_certificate {
    acm_certificate_arn      = var.certificate_arn_us_east_1
    ssl_support_method       = "sni-only"
    minimum_protocol_version = "TLSv1.2_2021"
  }

  depends_on = [aws_wafv2_web_acl_logging_configuration.global]
  tags       = local.tags
}

resource "aws_route53_record" "application_a" {
  zone_id = var.route53_zone_id
  name    = var.application_domain
  type    = "A"

  alias {
    name                   = aws_cloudfront_distribution.global.domain_name
    zone_id                = aws_cloudfront_distribution.global.hosted_zone_id
    evaluate_target_health = false
  }
}

resource "aws_route53_record" "application_aaaa" {
  zone_id = var.route53_zone_id
  name    = var.application_domain
  type    = "AAAA"

  alias {
    name                   = aws_cloudfront_distribution.global.domain_name
    zone_id                = aws_cloudfront_distribution.global.hosted_zone_id
    evaluate_target_health = false
  }
}