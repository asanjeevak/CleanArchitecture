using CleanArchitecture.Api.Contracts;
using CleanArchitecture.Application.Commands;
using CleanArchitecture.Application.Queries;
using CleanArchitecture.Domain.Entities;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchitecture.Api.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class CustomersController (ISender sender) : ControllerBase
    {
        [HttpPost]
        [Authorize(Policy = "customers.write")]
        public async Task<IActionResult> AddCustomerAsync(
            [FromBody] CustomerRequest request,
            CancellationToken cancellationToken)
        {
            var result = await sender.Send(new AddCustomerCommand(ToEntity(request)), cancellationToken);
            return CreatedAtAction(nameof(GetCustomerByIdAsync), new { customerId = result.Id }, ToResponse(result));
        }

        [HttpGet]
        [Authorize(Policy = "customers.read")]
        public async Task<IActionResult> GetAllCustomersAsync(CancellationToken cancellationToken)
        {
            var result = await sender.Send(new GetAllCustomersQuery(), cancellationToken);
            return Ok(result.Select(ToResponse).ToArray());
        }

        [HttpGet("{customerId:guid}")]
        [ActionName(nameof(GetCustomerByIdAsync))]
        [Authorize(Policy = "customers.read")]
        public async Task<IActionResult> GetCustomerByIdAsync([FromRoute] Guid customerId, CancellationToken cancellationToken)
        {
            var result = await sender.Send(new GetCustomerByIdQuery(customerId), cancellationToken);
            return result is null ? NotFound() : Ok(ToResponse(result));
        }

        [HttpPut("{customerId:guid}")]
        [Authorize(Policy = "customers.write")]
        public async Task<IActionResult> UpdateCustomerAsync(
            [FromRoute] Guid customerId,
            [FromBody] CustomerRequest request,
            CancellationToken cancellationToken)
        {
            var result = await sender.Send(new UpdateCustomerCommand(customerId, ToEntity(request)), cancellationToken);
            return result is null ? NotFound() : Ok(ToResponse(result));
        }

        [HttpDelete("{customerId:guid}")]
        [Authorize(Policy = "customers.write")]
        public async Task<IActionResult> DeleteCustomerAsync([FromRoute] Guid customerId, CancellationToken cancellationToken)
        {
            var result = await sender.Send(new DeleteCustomerCommand(customerId), cancellationToken);
            return result ? NoContent() : NotFound();
        }

        private static CustomerEntity ToEntity(CustomerRequest request) => new()
        {
            Name = request.Name,
            Email = request.Email,
            Phone = request.Phone
        };

        private static CustomerResponse ToResponse(CustomerEntity customer) =>
            new(customer.Id, customer.Name, customer.Email, customer.Phone);
    }
}
