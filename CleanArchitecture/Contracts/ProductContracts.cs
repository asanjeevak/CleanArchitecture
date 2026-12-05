using System.ComponentModel.DataAnnotations;

namespace CleanArchitecture.Api.Contracts;

public sealed record ProductRequest(
    [param: Required, StringLength(64, MinimumLength = 1)] string Sku,
    [param: Required, StringLength(160, MinimumLength = 1)] string Name,
    [param: Range(typeof(decimal), "0.01", "999999999.99")] decimal UnitPrice,
    [param: Range(0, int.MaxValue)] int AvailableQuantity,
    [param: RegularExpression("^[A-Z]{3}$")] string CurrencyCode = "USD");

public sealed record ProductResponse(Guid Id, string Sku, string Name, decimal UnitPrice, int AvailableQuantity, string CurrencyCode);