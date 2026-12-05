using CleanArchitecture.Api.Contracts;
using CleanArchitecture.Application.Commands;
using CleanArchitecture.Application.Queries;
using CleanArchitecture.Domain.Entities;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchitecture.Api.Controllers;

[ApiController]
[Route("api/products")]
public sealed class ProductsController(ISender sender) : ControllerBase
{
    [HttpPost]
    [Authorize(Policy = "catalog.write")]
    public async Task<IActionResult> AddProductAsync(ProductRequest request, CancellationToken cancellationToken)
    {
        var product = await sender.Send(new AddProductCommand(ToEntity(request)), cancellationToken);
        return CreatedAtAction(nameof(GetProductByIdAsync), new { productId = product.Id }, ToResponse(product));
    }

    [HttpGet]
    [Authorize(Policy = "catalog.read")]
    public async Task<ActionResult<IReadOnlyList<ProductResponse>>> GetProductsAsync(CancellationToken cancellationToken)
    {
        var products = await sender.Send(new GetProductsQuery(), cancellationToken);
        return Ok(products.Select(ToResponse).ToArray());
    }

    [HttpGet("{productId:guid}")]
    [ActionName(nameof(GetProductByIdAsync))]
    [Authorize(Policy = "catalog.read")]
    public async Task<ActionResult<ProductResponse>> GetProductByIdAsync(Guid productId, CancellationToken cancellationToken)
    {
        var product = await sender.Send(new GetProductByIdQuery(productId), cancellationToken);
        return product is null ? NotFound() : Ok(ToResponse(product));
    }

    private static ProductEntity ToEntity(ProductRequest request) =>
        new(request.Sku, request.Name, request.UnitPrice, request.AvailableQuantity, request.CurrencyCode);

    private static ProductResponse ToResponse(ProductEntity product) =>
        new(product.Id, product.Sku, product.Name, product.UnitPrice, product.AvailableQuantity, product.CurrencyCode);
}