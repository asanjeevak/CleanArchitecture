variable "name" {
  type        = string
  description = "Global distribution name prefix."
  default     = "cleanarchitecture"
}

variable "route53_region" {
  type        = string
  description = "AWS provider region for global Route 53 resources."
  default     = "us-east-1"
}

variable "route53_zone_id" {
  type        = string
  description = "Existing public Route 53 hosted zone."
}

variable "application_domain" {
  type        = string
  description = "Public storefront/API domain covered by the ACM certificate in us-east-1."
}

variable "api_origin_domain" {
  type        = string
  description = "Route 53 failover record name pointing at the regional ALBs."
}

variable "certificate_arn_us_east_1" {
  type        = string
  description = "ACM certificate ARN issued in us-east-1 for CloudFront."
}

variable "origin_verify_header_value" {
  type        = string
  description = "The same high-entropy origin verification value used in both regional ALB listener rules. Store only in encrypted Terraform state/CI secrets."
  sensitive   = true
}

variable "primary_alb_dns_name" {
  type        = string
  description = "Primary regional ALB DNS name from the regional stack."
}

variable "primary_alb_zone_id" {
  type        = string
  description = "Primary regional ALB hosted-zone ID from the regional stack."
}

variable "secondary_alb_dns_name" {
  type        = string
  description = "Warm-standby regional ALB DNS name from the secondary regional stack."
}

variable "secondary_alb_zone_id" {
  type        = string
  description = "Warm-standby regional ALB hosted-zone ID from the secondary regional stack."
}

variable "waf_rate_limit_per_five_minutes" {
  type        = number
  description = "Per-IP CloudFront WAF rate limit; tune using observed traffic and abuse signals."
  default     = 2000
}

variable "cloudfront_price_class" {
  type        = string
  description = "CloudFront edge footprint; PriceClass_All improves reach but costs more."
  default     = "PriceClass_All"

  validation {
    condition     = contains(["PriceClass_All", "PriceClass_200", "PriceClass_100"], var.cloudfront_price_class)
    error_message = "Choose a valid CloudFront price class."
  }
}

variable "tags" {
  type        = map(string)
  description = "Tags applied to taggable global resources."
  default     = {}
}