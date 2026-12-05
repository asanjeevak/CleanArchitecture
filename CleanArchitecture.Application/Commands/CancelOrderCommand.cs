using CleanArchitecture.Domain.Entities;
using CleanArchitecture.Domain.Interfaces;
using MediatR;

namespace CleanArchitecture.Application.Commands;

public sealed record CancelOrderCommand(Guid OrderId) : IRequest<OrderEntity?>;

public sealed class CancelOrderCommandHandler(IOrderRepository orders) : IRequestHandler<CancelOrderCommand, OrderEntity?>
{
    public Task<OrderEntity?> Handle(CancelOrderCommand request, CancellationToken cancellationToken) =>
        orders.CancelOrderAsync(request.OrderId, cancellationToken);
}