using CleanArchitecture.Domain.Entities;
using CleanArchitecture.Domain.Interfaces;
using MediatR;

namespace CleanArchitecture.Application.Queries;

public sealed record GetOrderByIdQuery(Guid OrderId) : IRequest<OrderEntity?>;

public sealed class GetOrderByIdQueryHandler(IOrderRepository orders) : IRequestHandler<GetOrderByIdQuery, OrderEntity?>
{
    public Task<OrderEntity?> Handle(GetOrderByIdQuery request, CancellationToken cancellationToken) =>
        orders.GetOrderByIdAsync(request.OrderId, cancellationToken);
}