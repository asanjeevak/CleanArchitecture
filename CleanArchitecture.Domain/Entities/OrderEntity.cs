using CleanArchitecture.Domain.Exceptions;

namespace CleanArchitecture.Domain.Entities;

public sealed class OrderEntity
{
    private readonly List<OrderItemEntity> _items = [];

    private OrderEntity()
    {
    }

    public Guid Id { get; private set; }
    public Guid CustomerId { get; private set; }
    public DateTimeOffset CreatedUtc { get; private set; }
    public OrderStatus Status { get; private set; }
    public string CurrencyCode { get; private set; } = null!;
    public IReadOnlyCollection<OrderItemEntity> Items => _items;
    public decimal Total => _items.Sum(item => item.LineTotal);

    public static OrderEntity Place(Guid customerId, IEnumerable<OrderItemEntity> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (customerId == Guid.Empty)
        {
            throw new DomainValidationException("A customer is required to place an order.");
        }

        var orderItems = items.ToList();
        if (orderItems.Count is < 1 or > 50)
        {
            throw new DomainValidationException("An order must contain between 1 and 50 distinct products.");
        }

        if (orderItems.Select(item => item.ProductId).Distinct().Count() != orderItems.Count)
        {
            throw new DomainValidationException("An order cannot contain the same product more than once.");
        }

        var currencyCode = orderItems[0].CurrencyCode;
        if (orderItems.Any(item => item.CurrencyCode != currencyCode))
        {
            throw new DomainValidationException("An order cannot contain products priced in different currencies.");
        }

        var order = new OrderEntity
        {
            Id = Guid.NewGuid(),
            CustomerId = customerId,
            CreatedUtc = DateTimeOffset.UtcNow,
            Status = OrderStatus.Placed,
            CurrencyCode = currencyCode
        };
        order._items.AddRange(orderItems);
        return order;
    }

    public void Cancel()
    {
        if (Status != OrderStatus.Placed)
        {
            throw new DomainConflictException("Only a placed order can be cancelled.");
        }

        Status = OrderStatus.Cancelled;
    }
}