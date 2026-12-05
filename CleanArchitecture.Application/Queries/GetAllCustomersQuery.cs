using CleanArchitecture.Domain.Entities;
using CleanArchitecture.Domain.Interfaces;
using MediatR;
namespace CleanArchitecture.Application.Queries
{
    public record GetAllCustomersQuery : IRequest<IReadOnlyList<CustomerEntity>>;
    public class GetAllCustomersQueryHandler(ICustomerRepository customerRepository)
        : IRequestHandler<GetAllCustomersQuery, IReadOnlyList<CustomerEntity>>
    {
        public async Task<IReadOnlyList<CustomerEntity>> Handle(GetAllCustomersQuery query, CancellationToken cancellationToken)
        {
            return await customerRepository.GetCustomersAsync(cancellationToken);
        }
    }
    
}
