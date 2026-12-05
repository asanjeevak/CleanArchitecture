using Microsoft.EntityFrameworkCore;

namespace Microservices.CustomerService;

public sealed class CustomerDbContext(DbContextOptions<CustomerDbContext> options) : DbContext(options)
{
    public DbSet<CustomerRecord> Customers => Set<CustomerRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CustomerRecord>(entity =>
        {
            entity.ToTable("customer_profiles");
            entity.HasKey(customer => customer.Id);
            entity.Property(customer => customer.Name).HasMaxLength(120).IsRequired();
            entity.Property(customer => customer.Email).HasMaxLength(254).IsRequired();
            entity.Property(customer => customer.NormalizedEmail).HasMaxLength(254).IsRequired();
            entity.Property(customer => customer.Phone).HasMaxLength(32).IsRequired();
            entity.HasIndex(customer => customer.NormalizedEmail).IsUnique();
        });
    }
}