using CleanArchitecture.Domain.Entities;

namespace CleanArchitecture.Domain.Interfaces;

public interface IOrderRepository
{
    Task<OrderEntity> PlaceOrderAsync(Guid customerId, IReadOnlyCollection<OrderLineRequest> items, CancellationToken cancellationToken);
    Task<OrderEntity?> GetOrderByIdAsync(Guid orderId, CancellationToken cancellationToken);
    Task<OrderEntity?> CancelOrderAsync(Guid orderId, CancellationToken cancellationToken);
}