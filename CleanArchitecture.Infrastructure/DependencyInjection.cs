using CleanArchitecture.Domain.Entities;
using CleanArchitecture.Domain.Interfaces;
using CleanArchitecture.Infrastructure.Data;
using CleanArchitecture.Infrastructure.Options;
using CleanArchitecture.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System;
using System.Collections.Generic;
using System.Text;
namespace CleanArchitecture.Infrastructure
{
    public static class DependencyInjection
    {
        public static IServiceCollection AddInfrastructureDI(this IServiceCollection services, IConfiguration configuration)
        {
            var connectionString = configuration.GetConnectionString("DefaultConnection");
            var databaseProvider = configuration["Database:Provider"] ?? "SqlServer";

            services.AddDbContext<AppDbContext>(options =>
            {
                switch (databaseProvider)
                {
                    case "SqlServer":
                        options.UseSqlServer(connectionString);
                        break;
                    case "PostgreSql":
                        options.UseNpgsql(connectionString, postgres =>
                            postgres.MigrationsAssembly("CleanArchitecture.Infrastructure.PostgreSql"));
                        break;
                    default:
                        throw new InvalidOperationException("Database:Provider must be SqlServer or PostgreSql.");
                }
            });
            services.AddScoped<ICustomerRepository, CustomerRepository>();
            services.AddScoped<IOrderRepository, OrderRepository>();
            services.AddScoped<IProductRepository, ProductRepository>();
            return services;
        }
    }
}
