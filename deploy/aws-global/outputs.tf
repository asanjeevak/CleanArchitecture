output "application_url" {
  description = "Global HTTPS storefront/API URL."
  value       = "https://${var.application_domain}"
}

output "cloudfront_distribution_id" {
  description = "Distribution ID for controlled static-asset invalidation and deployment verification."
  value       = aws_cloudfront_distribution.global.id
}

output "cloudfront_domain_name" {
  description = "CloudFront domain name."
  value       = aws_cloudfront_distribution.global.domain_name
}

output "api_origin_domain" {
  description = "Route 53 failover origin hostname that resolves to one healthy regional ALB."
  value       = var.api_origin_domain
}