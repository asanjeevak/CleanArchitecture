using CleanArchitecture.Domain.Exceptions;

namespace CleanArchitecture.Domain.Entities;

public sealed class ProductEntity
{
    private ProductEntity()
    {
    }

    public ProductEntity(string sku, string name, decimal unitPrice, int availableQuantity, string currencyCode = "USD")
    {
        if (string.IsNullOrWhiteSpace(sku) || sku.Length > 64)
        {
            throw new DomainValidationException("A product SKU is required and must be 64 characters or fewer.");
        }

        if (string.IsNullOrWhiteSpace(name) || name.Length > 160)
        {
            throw new DomainValidationException("A product name is required and must be 160 characters or fewer.");
        }

        if (unitPrice is <= 0 or > 999999999.99m || decimal.Round(unitPrice, 2) != unitPrice)
        {
            throw new DomainValidationException("Unit price must be between 0.01 and 999999999.99 with at most two decimal places.");
        }

        if (availableQuantity < 0)
        {
            throw new DomainValidationException("Available quantity cannot be negative.");
        }


        Id = Guid.NewGuid();
        Sku = sku.Trim();
        Name = name.Trim();
        UnitPrice = unitPrice;
        AvailableQuantity = availableQuantity;
        CurrencyCode = CurrencyCodeRules.Validate(currencyCode);
    }

    public Guid Id { get; private set; }
    public string Sku { get; private set; } = null!;
    public string Name { get; private set; } = null!;
    public decimal UnitPrice { get; private set; }
    public int AvailableQuantity { get; private set; }
    public string CurrencyCode { get; private set; } = null!;
    public bool TryReserve(int quantity)
    {
        if (quantity <= 0)
        {
            throw new DomainValidationException("Reservation quantity must be positive.");
        }

        if (AvailableQuantity < quantity)
        {
            return false;
        }

        AvailableQuantity -= quantity;
        return true;
    }

    public void ReleaseReservation(int quantity)
    {
        if (quantity <= 0)
        {
            throw new DomainValidationException("Reservation quantity must be positive.");
        }

        AvailableQuantity = checked(AvailableQuantity + quantity);
    }
}