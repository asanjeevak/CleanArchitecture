using CleanArchitecture.Domain.Entities;
using CleanArchitecture.Domain.Interfaces;
using MediatR;

namespace CleanArchitecture.Application.Queries;

public sealed record GetProductsQuery : IRequest<IReadOnlyList<ProductEntity>>;

public sealed class GetProductsQueryHandler(IProductRepository products) : IRequestHandler<GetProductsQuery, IReadOnlyList<ProductEntity>>
{
    public Task<IReadOnlyList<ProductEntity>> Handle(GetProductsQuery request, CancellationToken cancellationToken) =>
        products.GetProductsAsync(cancellationToken);
}