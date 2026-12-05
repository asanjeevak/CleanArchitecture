output "vpc_id" {
  description = "Regional VPC ID to pass to the regional application stack."
  value       = aws_vpc.regional.id
}

output "public_subnet_ids" {
  description = "Public subnet IDs for the application load balancer."
  value       = [for subnet in aws_subnet.public : subnet.id]
}

output "private_subnet_ids" {
  description = "Private subnet IDs for Fargate tasks and managed database subnets."
  value       = [for subnet in aws_subnet.private : subnet.id]
}

output "database_security_group_id" {
  description = "Empty-ingress security group; the application stack adds only the API task rule."
  value       = aws_security_group.database.id
}

output "private_service_endpoint_security_group_id" {
  description = "Security group for interface VPC endpoints."
  value       = aws_security_group.service_endpoints.id
}