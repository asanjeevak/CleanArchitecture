using CleanArchitecture.Domain.Entities;
using CleanArchitecture.Domain.Exceptions;
using Xunit;

namespace CleanArchitecture.Tests;

public sealed class OrderDomainTests
{
    [Fact]
    public void Place_creates_price_snapshot_and_calculates_total()
    {
        var productId = Guid.NewGuid();
        var order = OrderEntity.Place(Guid.NewGuid(), [new OrderItemEntity(productId, "Keyboard", 12.50m, 2)]);

        Assert.Equal(OrderStatus.Placed, order.Status);
        Assert.Equal(25.00m, order.Total);
        Assert.Equal("USD", order.CurrencyCode);
        Assert.Equal("Keyboard", Assert.Single(order.Items).ProductName);
        Assert.Equal(productId, Assert.Single(order.Items).ProductId);
    }

    [Fact]
    public void Place_rejects_products_with_different_currencies()
    {
        var items = new[]
        {
            new OrderItemEntity(Guid.NewGuid(), "Keyboard", 12.50m, 1, "USD"),
            new OrderItemEntity(Guid.NewGuid(), "Mouse", 8.00m, 1, "EUR")
        };

        Assert.Throws<DomainValidationException>(() => OrderEntity.Place(Guid.NewGuid(), items));
    }

    [Fact]
    public void Place_rejects_duplicate_products()
    {
        var productId = Guid.NewGuid();
        var items = new[]
        {
            new OrderItemEntity(productId, "Keyboard", 12.50m, 1),
            new OrderItemEntity(productId, "Keyboard", 12.50m, 1)
        };

        Assert.Throws<DomainValidationException>(() => OrderEntity.Place(Guid.NewGuid(), items));
    }


    [Fact]
    public void Cancel_can_only_be_applied_once()
    {
        var order = OrderEntity.Place(Guid.NewGuid(), [new OrderItemEntity(Guid.NewGuid(), "Keyboard", 12.50m, 1)]);

        order.Cancel();

        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.Throws<DomainConflictException>(order.Cancel);
    }

    [Fact]
    public void Product_reservation_never_allows_negative_stock()
    {
        var product = new ProductEntity("KB-1", "Keyboard", 12.50m, 3);

        Assert.True(product.TryReserve(2));
        Assert.False(product.TryReserve(2));
        Assert.Equal(1, product.AvailableQuantity);

        product.ReleaseReservation(2);

        Assert.Equal(3, product.AvailableQuantity);
    }

    [Fact]
    public void Product_requires_an_uppercase_three_letter_currency_code()
    {
        var product = new ProductEntity("KB-1", "Keyboard", 12.50m, 3, "EUR");

        Assert.Equal("EUR", product.CurrencyCode);
        Assert.Throws<DomainValidationException>(() => new ProductEntity("KB-2", "Mouse", 8.00m, 1, "usd"));
    }
}