output "api_url" {
  description = "Regional HTTPS ALB URL. Use the global CloudFront domain for public traffic."
  value       = "https://${aws_lb.api.dns_name}"
}

output "alb_dns_name" {
  description = "ALB DNS name for the Route 53 regional failover layer."
  value       = aws_lb.api.dns_name
}

output "alb_zone_id" {
  description = "ALB hosted-zone ID for Route 53 alias records."
  value       = aws_lb.api.zone_id
}

output "cloudfront_origin_prefix_list_id" {
  description = "CloudFront origin-facing prefix list ID; the ALB ingress allows this list by default."
  value       = data.aws_ec2_managed_prefix_list.cloudfront_origin.id
}

output "database_provider" {
  description = "Database engine selected for this regional deployment."
  value       = var.database_provider
}

output "cognito_user_pool_id" {
  description = "Cognito user pool ID; create users through the approved identity-admin process."
  value       = aws_cognito_user_pool.api.id
}

output "oidc_authority" {
  description = "OIDC issuer URL for the storefront and API."
  value       = local.cognito_authority
}

output "oidc_client_id" {
  description = "Public Cognito app-client ID for the SPA; it is not a client secret."
  value       = aws_cognito_user_pool_client.web.id
}

output "api_audience" {
  description = "Resource audience expected by the API JWT bearer handler."
  value       = var.api_identifier_uri
}

output "oidc_scopes" {
  description = "Space-delimited OIDC and API scopes for Authentication:Scopes."
  value       = join(" ", local.oidc_scopes)
}