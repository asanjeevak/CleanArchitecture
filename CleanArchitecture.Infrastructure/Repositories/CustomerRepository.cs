using CleanArchitecture.Domain.Entities;
using CleanArchitecture.Domain.Interfaces;
using CleanArchitecture.Domain.Exceptions;
using CleanArchitecture.Infrastructure.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CleanArchitecture.Infrastructure.Repositories
{
    internal class CustomerRepository(AppDbContext dbContext): ICustomerRepository
    {
        public async Task<IReadOnlyList<CustomerEntity>> GetCustomersAsync(CancellationToken cancellationToken)
        {
            return await dbContext.Customers.AsNoTracking().ToListAsync(cancellationToken);
        }

        public async Task<CustomerEntity?> GetCustomerByIdAsync(Guid id, CancellationToken cancellationToken)
        {
            return await dbContext.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        }

        public async Task<CustomerEntity> AddCustomerAsync(CustomerEntity entity, CancellationToken cancellationToken)
        {
            entity.Id = Guid.NewGuid();
            dbContext.Customers.Add(entity);
            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception))
            {
                throw new DomainConflictException("A customer with this email already exists.");
            }

            return entity;
        }
        public async Task<CustomerEntity?> UpdateCustomerAsync(Guid customerId, CustomerEntity entity, CancellationToken cancellationToken)
        {
            var customer = await dbContext.Customers
                .FirstOrDefaultAsync(x => x.Id == customerId, cancellationToken);

            if (customer is not null)
            {
                customer.Name = entity.Name;
                customer.Email = entity.Email;
                customer.Phone = entity.Phone;

                try
                {
                    await dbContext.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateException exception) when (IsUniqueViolation(exception))
                {
                    throw new DomainConflictException("A customer with this email already exists.");
                }

                return customer;
            }

            return null;
        }

        public async Task<bool> DeleteCustomerAsync(Guid customerId, CancellationToken cancellationToken)
        {
            var customer = await dbContext.Customers
                .FirstOrDefaultAsync(x => x.Id == customerId, cancellationToken);

            if (customer is not null)
            {
                if (await dbContext.Orders.AnyAsync(order => order.CustomerId == customerId, cancellationToken))
                {
                    throw new DomainConflictException("A customer with an order history cannot be deleted.");
                }

                dbContext.Customers.Remove(customer);
                try
                {
                    return await dbContext.SaveChangesAsync(cancellationToken) > 0;
                }
                catch (DbUpdateException exception) when (IsForeignKeyViolation(exception))
                {
                    throw new DomainConflictException("A customer with an order history cannot be deleted.");
                }
            }

            return false;
        }

        private static bool IsUniqueViolation(DbUpdateException exception) => exception.GetBaseException() switch
        {
            SqlException { Number: 2601 or 2627 } => true,
            PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } => true,
            _ => false
        };

        private static bool IsForeignKeyViolation(DbUpdateException exception) => exception.GetBaseException() switch
        {
            SqlException { Number: 547 } => true,
            PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } => true,
            _ => false
        };
    }
}
