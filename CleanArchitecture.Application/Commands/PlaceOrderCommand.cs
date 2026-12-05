using CleanArchitecture.Domain.Entities;
using CleanArchitecture.Domain.Interfaces;
using MediatR;

namespace CleanArchitecture.Application.Commands;

public sealed record PlaceOrderCommand(Guid CustomerId, IReadOnlyCollection<OrderLineRequest> Items) : IRequest<OrderEntity>;

public sealed class PlaceOrderCommandHandler(IOrderRepository orders) : IRequestHandler<PlaceOrderCommand, OrderEntity>
{
    public Task<OrderEntity> Handle(PlaceOrderCommand request, CancellationToken cancellationToken) =>
        orders.PlaceOrderAsync(request.CustomerId, request.Items, cancellationToken);
}