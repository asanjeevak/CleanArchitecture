using CleanArchitecture.Domain.Entities;

namespace CleanArchitecture.Domain.Interfaces;

public interface IProductRepository
{
    Task<ProductEntity> AddProductAsync(ProductEntity product, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProductEntity>> GetProductsAsync(CancellationToken cancellationToken);
    Task<ProductEntity?> GetProductByIdAsync(Guid productId, CancellationToken cancellationToken);
}