using CleanArchitecture.Domain.Exceptions;

namespace CleanArchitecture.Domain.Entities;

public sealed class OrderItemEntity
{
    private OrderItemEntity()
    {
    }

    public OrderItemEntity(Guid productId, string productName, decimal unitPrice, int quantity, string currencyCode = "USD")
    {
        if (productId == Guid.Empty)
        {
            throw new DomainValidationException("A product is required for each order line.");
        }

        if (string.IsNullOrWhiteSpace(productName) || productName.Length > 160)
        {
            throw new DomainValidationException("A product name is required and must be 160 characters or fewer.");
        }

        if (unitPrice is <= 0 or > 999999999.99m || decimal.Round(unitPrice, 2) != unitPrice)
        {
            throw new DomainValidationException("Unit price must be between 0.01 and 999999999.99 with at most two decimal places.");
        }

        if (quantity is < 1 or > 1000)
        {
            throw new DomainValidationException("Quantity must be between 1 and 1000.");
        }


        ProductId = productId;
        ProductName = productName;
        UnitPrice = unitPrice;
        Quantity = quantity;
        CurrencyCode = CurrencyCodeRules.Validate(currencyCode);
    }

    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }
    public Guid ProductId { get; private set; }
    public string ProductName { get; private set; } = null!;
    public decimal UnitPrice { get; private set; }
    public int Quantity { get; private set; }
    public string CurrencyCode { get; private set; } = null!;
    public decimal LineTotal => UnitPrice * Quantity;
}