using CleanArchitecture.Api.Contracts;
using CleanArchitecture.Application.Commands;
using CleanArchitecture.Application.Queries;
using CleanArchitecture.Domain.Entities;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using DomainOrderLineRequest = CleanArchitecture.Domain.Entities.OrderLineRequest;

namespace CleanArchitecture.Api.Controllers;

[ApiController]
[Route("api/orders")]
public sealed class OrdersController(ISender sender) : ControllerBase
{
    [HttpPost]
    [Authorize(Policy = "orders.write")]
    public async Task<IActionResult> PlaceOrderAsync(OrderRequest request, CancellationToken cancellationToken)
    {
        var items = request.Items.Select(item => new DomainOrderLineRequest(item.ProductId, item.Quantity)).ToArray();
        var order = await sender.Send(new PlaceOrderCommand(request.CustomerId, items), cancellationToken);
        return CreatedAtAction(nameof(GetOrderByIdAsync), new { orderId = order.Id }, ToResponse(order));
    }

    [HttpGet("{orderId:guid}")]
    [ActionName(nameof(GetOrderByIdAsync))]
    [Authorize(Policy = "orders.read")]
    public async Task<ActionResult<OrderResponse>> GetOrderByIdAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var order = await sender.Send(new GetOrderByIdQuery(orderId), cancellationToken);
        return order is null ? NotFound() : Ok(ToResponse(order));
    }

    [HttpPost("{orderId:guid}/cancel")]
    [Authorize(Policy = "orders.write")]
    public async Task<IActionResult> CancelOrderAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var order = await sender.Send(new CancelOrderCommand(orderId), cancellationToken);
        return order is null ? NotFound() : NoContent();
    }

    private static OrderResponse ToResponse(OrderEntity order) =>
        new(order.Id, order.CustomerId, order.CreatedUtc, order.Status.ToString(),
            order.CurrencyCode,
            order.Items.Select(item => new OrderItemResponse(
                item.ProductId, item.ProductName, item.UnitPrice, item.Quantity, item.LineTotal)).ToArray(),
            order.Total);
}