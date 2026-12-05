variable "aws_region" {
  type        = string
  description = "AWS region for this network foundation."
}

variable "name" {
  type        = string
  description = "Environment/resource prefix."
  default     = "cleanarchitecture"
}

variable "vpc_cidr" {
  type        = string
  description = "IPv4 CIDR for the regional VPC."
  default     = "10.40.0.0/16"
}

variable "availability_zone_count" {
  type        = number
  description = "Number of availability zones for public and private subnets."
  default     = 2

  validation {
    condition     = var.availability_zone_count >= 2 && var.availability_zone_count <= 4
    error_message = "Use between two and four availability zones."
  }
}

variable "single_nat_gateway" {
  type        = bool
  description = "Use one NAT gateway to reduce cost (not AZ-resilient); production should normally use one per AZ."
  default     = false
}

variable "tags" {
  type        = map(string)
  description = "Tags applied to network resources."
  default     = {}
}