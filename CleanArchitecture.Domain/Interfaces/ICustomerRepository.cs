using CleanArchitecture.Domain.Entities;
using System;
using System.Collections.Generic;
using System.Text;

namespace CleanArchitecture.Domain.Interfaces
{
    public interface ICustomerRepository
    {
        Task<IReadOnlyList<CustomerEntity>> GetCustomersAsync(CancellationToken cancellationToken);
        Task<CustomerEntity?> GetCustomerByIdAsync(Guid id, CancellationToken cancellationToken);
        Task<CustomerEntity> AddCustomerAsync(CustomerEntity entity, CancellationToken cancellationToken);
        Task<CustomerEntity?> UpdateCustomerAsync(Guid customerId, CustomerEntity entity, CancellationToken cancellationToken);
        Task<bool> DeleteCustomerAsync(Guid customerId, CancellationToken cancellationToken);
    }
}
