variable "aws_region" {
  type        = string
  description = "AWS region for the service resources."
}

variable "name" {
  type        = string
  description = "Short, lowercase name prefix for resources."
  default     = "cleanarchitecture"
}

variable "image_uri" {
  type        = string
  description = "Published API image URI, including its immutable tag or digest."
}

variable "vpc_id" {
  type        = string
  description = "Existing VPC for the load balancer, tasks, and managed database."
}

variable "vpc_cidr" {
  type        = string
  description = "The existing VPC CIDR; ALB egress is limited to this network."
}

variable "public_subnet_ids" {
  type        = list(string)
  description = "At least two public subnets for the application load balancer."

  validation {
    condition     = length(var.public_subnet_ids) >= 2
    error_message = "Provide public subnets in at least two availability zones."
  }
}

variable "private_subnet_ids" {
  type        = list(string)
  description = "At least two private subnets for Fargate tasks."

  validation {
    condition     = length(var.private_subnet_ids) >= 2
    error_message = "Provide private subnets in at least two availability zones."
  }
}

variable "certificate_arn" {
  type        = string
  description = "ACM certificate ARN for the HTTPS listener."
}

variable "public_cidrs" {
  type        = list(string)
  description = "Optional additional CIDR ranges allowed to reach the ALB; CloudFront origin-facing ranges are always included."
  default     = []
}

variable "origin_verify_header_value" {
  type        = string
  description = "High-entropy shared value added by CloudFront and required by the regional ALB listener rule. Store only in encrypted Terraform state/CI secrets."
  sensitive   = true
}

variable "database_security_group_id" {
  type        = string
  description = "Security group attached to the existing SQL Server database."
}

variable "database_secret_arn" {
  type        = string
  description = "Secrets Manager secret containing the complete database connection string."
}

variable "database_port" {
  type        = number
  description = "Managed database listener port: 1433 for SQL Server or 5432 for PostgreSQL."
  default     = 1433
}

variable "database_provider" {
  type        = string
  description = "Database:Provider value selected by the API (SqlServer or PostgreSql)."
  default     = "SqlServer"

  validation {
    condition     = contains(["SqlServer", "PostgreSql"], var.database_provider)
    error_message = "database_provider must be SqlServer or PostgreSql."
  }
}

variable "cognito_domain_prefix" {
  type        = string
  description = "Globally unique Cognito hosted-login domain prefix."
}

variable "api_identifier_uri" {
  type        = string
  description = "HTTPS resource identifier used for Cognito API access tokens."

  validation {
    condition     = startswith(var.api_identifier_uri, "https://")
    error_message = "api_identifier_uri must be an HTTPS URI."
  }
}

variable "web_origin" {
  type        = string
  description = "Public HTTPS origin of the single-origin storefront and API."

  validation {
    condition     = startswith(var.web_origin, "https://") && !endswith(var.web_origin, "/")
    error_message = "web_origin must be an HTTPS origin without a trailing slash."
  }
}

variable "desired_count" {
  type        = number
  description = "Number of API tasks to keep running."
  default     = 2
}

variable "write_enabled" {
  type        = bool
  description = "Whether this regional stamp is currently permitted to accept write requests. Disable on warm standby until database promotion is complete."
  default     = true
}

variable "tags" {
  type        = map(string)
  description = "Tags applied to AWS resources."
  default     = {}
}