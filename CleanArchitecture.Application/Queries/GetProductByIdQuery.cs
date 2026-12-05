using CleanArchitecture.Domain.Entities;
using CleanArchitecture.Domain.Interfaces;
using MediatR;

namespace CleanArchitecture.Application.Queries;

public sealed record GetProductByIdQuery(Guid ProductId) : IRequest<ProductEntity?>;

public sealed class GetProductByIdQueryHandler(IProductRepository products) : IRequestHandler<GetProductByIdQuery, ProductEntity?>
{
    public Task<ProductEntity?> Handle(GetProductByIdQuery request, CancellationToken cancellationToken) =>
        products.GetProductByIdAsync(request.ProductId, cancellationToken);
}