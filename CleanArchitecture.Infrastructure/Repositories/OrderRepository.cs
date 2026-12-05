using CleanArchitecture.Domain.Entities;
using CleanArchitecture.Domain.Exceptions;
using CleanArchitecture.Domain.Interfaces;
using CleanArchitecture.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace CleanArchitecture.Infrastructure.Repositories;

internal sealed class OrderRepository(AppDbContext dbContext) : IOrderRepository
{
    public async Task<OrderEntity> PlaceOrderAsync(
        Guid customerId,
        IReadOnlyCollection<OrderLineRequest> items,
        CancellationToken cancellationToken)
    {
        if (customerId == Guid.Empty || items.Count is < 1 or > 50 ||
            items.Any(item => item.ProductId == Guid.Empty || item.Quantity is < 1 or > 1000) ||
            items.Select(item => item.ProductId).Distinct().Count() != items.Count)
        {
            throw new DomainValidationException("The order details are invalid.");
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        if (!await dbContext.Customers.AnyAsync(customer => customer.Id == customerId, cancellationToken))
        {
            throw new DomainNotFoundException("The customer was not found.");
        }

        var productIds = items.Select(item => item.ProductId).ToArray();
        var products = await dbContext.Products.AsNoTracking()
            .Where(product => productIds.Contains(product.Id))
            .OrderBy(product => product.Id)
            .ToListAsync(cancellationToken);
        if (products.Count != productIds.Length)
        {
            throw new DomainNotFoundException("One or more products were not found.");
        }

        var productsById = products.ToDictionary(product => product.Id);
        var orderItems = items.Select(item =>
        {
            var product = productsById[item.ProductId];
            return new OrderItemEntity(product.Id, product.Name, product.UnitPrice, item.Quantity, product.CurrencyCode);
        }).ToArray();
        var order = OrderEntity.Place(customerId, orderItems);

        foreach (var item in items.OrderBy(item => item.ProductId))
        {
            var affected = await dbContext.Products
                .Where(product => product.Id == item.ProductId && product.AvailableQuantity >= item.Quantity)
                .ExecuteUpdateAsync(setters => setters.SetProperty(
                    product => product.AvailableQuantity,
                    product => product.AvailableQuantity - item.Quantity), cancellationToken);
            if (affected != 1)
            {
                throw new DomainConflictException("One or more products do not have enough available stock.");
            }
        }

        dbContext.Orders.Add(order);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return order;
    }

    public Task<OrderEntity?> GetOrderByIdAsync(Guid orderId, CancellationToken cancellationToken) =>
        dbContext.Orders.AsNoTracking()
            .Include(order => order.Items)
            .SingleOrDefaultAsync(order => order.Id == orderId, cancellationToken);

    public async Task<OrderEntity?> CancelOrderAsync(Guid orderId, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var order = await dbContext.Orders
            .Include(existing => existing.Items)
            .SingleOrDefaultAsync(existing => existing.Id == orderId, cancellationToken);
        if (order is null)
        {
            return null;
        }

        order.Cancel();
        var updatedOrders = await dbContext.Orders
            .Where(existing => existing.Id == orderId && existing.Status == OrderStatus.Placed)
            .ExecuteUpdateAsync(setters => setters.SetProperty(existing => existing.Status, OrderStatus.Cancelled), cancellationToken);
        if (updatedOrders != 1)
        {
            throw new DomainConflictException("Only a placed order can be cancelled.");
        }

        foreach (var item in order.Items.OrderBy(item => item.ProductId))
        {
            var affected = await dbContext.Products
                .Where(product => product.Id == item.ProductId && product.AvailableQuantity <= int.MaxValue - item.Quantity)
                .ExecuteUpdateAsync(setters => setters.SetProperty(
                    product => product.AvailableQuantity,
                    product => product.AvailableQuantity + item.Quantity), cancellationToken);
            if (affected != 1)
            {
                throw new DomainConflictException("The order inventory could not be restored.");
            }
        }

        await transaction.CommitAsync(cancellationToken);

        return order;
    }
}