using System.ComponentModel.DataAnnotations;

namespace CleanArchitecture.Api.Contracts;

public sealed record CustomerRequest(
    [param: Required, StringLength(120)] string Name,
    [param: Required, EmailAddress, StringLength(254)] string Email,
    [param: Required, Phone, StringLength(32)] string Phone);

public sealed record CustomerResponse(Guid Id, string Name, string Email, string Phone);