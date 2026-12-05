using CleanArchitecture.Api.Contracts;
using CleanArchitecture.Api.Controllers;
using CleanArchitecture.Application.Commands;
using CleanArchitecture.Application.Queries;
using CleanArchitecture.Domain.Entities;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace CleanArchitecture.Tests;

public class CustomersControllerTests
{
    [Fact]
    public async Task AddCustomer_returns_created_location()
    {
        var customer = new CustomerEntity
        {
            Id = Guid.NewGuid(),
            Name = "Ada Lovelace",
            Email = "ada@example.com",
            Phone = "+1 555 0100"
        };
        var sender = new Mock<ISender>();
        sender.Setup(x => x.Send<CustomerEntity>(It.IsAny<IRequest<CustomerEntity>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(customer);

        var result = await new CustomersController(sender.Object)
            .AddCustomerAsync(new CustomerRequest(customer.Name, customer.Email, customer.Phone), CancellationToken.None);

        var created = Assert.IsType<CreatedAtActionResult>(result);
        Assert.Equal(nameof(CustomersController.GetCustomerByIdAsync), created.ActionName);
        Assert.Equal(customer.Id, created.RouteValues!["customerId"]);
        Assert.Equal(customer.Id, Assert.IsType<CustomerResponse>(created.Value).Id);
    }

    [Fact]
    public async Task GetCustomerById_returns_not_found_when_missing()
    {
        var sender = new Mock<ISender>();
        sender.Setup(x => x.Send<CustomerEntity?>(It.IsAny<IRequest<CustomerEntity?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CustomerEntity?)null);

        var result = await new CustomersController(sender.Object)
            .GetCustomerByIdAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task UpdateCustomer_returns_not_found_when_missing()
    {
        var sender = new Mock<ISender>();
        sender.Setup(x => x.Send<CustomerEntity?>(It.IsAny<IRequest<CustomerEntity?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CustomerEntity?)null);

        var result = await new CustomersController(sender.Object)
            .UpdateCustomerAsync(Guid.NewGuid(), new CustomerRequest("Ada", "ada@example.com", "+1 555 0100"), CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task DeleteCustomer_returns_no_content_when_deleted()
    {
        var sender = new Mock<ISender>();
        sender.Setup(x => x.Send<bool>(It.IsAny<IRequest<bool>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await new CustomersController(sender.Object)
            .DeleteCustomerAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
    }

    [Fact]
    public async Task DeleteCustomer_returns_not_found_when_missing()
    {
        var sender = new Mock<ISender>();
        sender.Setup(x => x.Send<bool>(It.IsAny<IRequest<bool>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var result = await new CustomersController(sender.Object)
            .DeleteCustomerAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }
}