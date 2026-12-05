using System.ComponentModel.DataAnnotations;

namespace CleanArchitecture.Api.Contracts;

public sealed record OrderItemRequest(
    [param: Required] Guid ProductId,
    [param: Range(1, 1000)] int Quantity);

public sealed record OrderRequest(
    [param: Required] Guid CustomerId,
    [param: Required, MinLength(1), MaxLength(50)] IReadOnlyList<OrderItemRequest> Items);

public sealed record OrderItemResponse(Guid ProductId, string ProductName, decimal UnitPrice, int Quantity, decimal LineTotal);

public sealed record OrderResponse(
    Guid Id,
    Guid CustomerId,
    DateTimeOffset CreatedUtc,
    string Status,
    string CurrencyCode,
    IReadOnlyList<OrderItemResponse> Items,
    decimal Total);