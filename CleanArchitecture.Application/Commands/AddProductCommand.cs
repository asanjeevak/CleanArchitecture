using CleanArchitecture.Domain.Entities;
using CleanArchitecture.Domain.Interfaces;
using MediatR;

namespace CleanArchitecture.Application.Commands;

public sealed record AddProductCommand(ProductEntity Product) : IRequest<ProductEntity>;

public sealed class AddProductCommandHandler(IProductRepository products) : IRequestHandler<AddProductCommand, ProductEntity>
{
    public Task<ProductEntity> Handle(AddProductCommand request, CancellationToken cancellationToken) =>
        products.AddProductAsync(request.Product, cancellationToken);
}