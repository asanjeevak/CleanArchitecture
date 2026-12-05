using System;
using CleanArchitecture.Domain.Entities;
using Microsoft.EntityFrameworkCore;
namespace CleanArchitecture.Infrastructure.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<CustomerEntity> Customers => Set<CustomerEntity>();
    public DbSet<ProductEntity> Products => Set<ProductEntity>();
    public DbSet<OrderEntity> Orders => Set<OrderEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CustomerEntity>(entity =>
        {
            entity.ToTable("customers");
            entity.HasKey(customer => customer.Id);
            entity.Property(customer => customer.Name).HasMaxLength(120).IsRequired();
            entity.Property(customer => customer.Email).HasMaxLength(254).IsRequired();
            entity.Property(customer => customer.Phone).HasMaxLength(32).IsRequired();
            entity.HasIndex(customer => customer.Email).IsUnique();
        });

        modelBuilder.Entity<ProductEntity>(entity =>
        {
            entity.ToTable("products", table =>
            {
                table.HasCheckConstraint("CK_products_UnitPrice", "\"UnitPrice\" > 0");
                table.HasCheckConstraint("CK_products_AvailableQuantity", "\"AvailableQuantity\" >= 0");
            });
            entity.HasKey(product => product.Id);
            entity.Property(product => product.Sku).HasMaxLength(64).IsRequired();
            entity.Property(product => product.Name).HasMaxLength(160).IsRequired();
            entity.Property(product => product.UnitPrice).HasPrecision(18, 2);
            entity.Property(product => product.CurrencyCode).HasMaxLength(3).IsRequired().HasDefaultValue("USD");
            entity.HasIndex(product => product.Sku).IsUnique();
        });

        modelBuilder.Entity<OrderEntity>(entity =>
        {
            entity.ToTable("orders");
            entity.HasKey(order => order.Id);
            entity.Property(order => order.Status).HasConversion<string>().HasMaxLength(24);
            entity.Property(order => order.CurrencyCode).HasMaxLength(3).IsRequired().HasDefaultValue("USD");
            entity.HasIndex(order => new { order.CustomerId, order.CreatedUtc });
            entity.HasOne<CustomerEntity>().WithMany().HasForeignKey(order => order.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(order => order.Items).WithOne().HasForeignKey(item => item.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.Navigation(order => order.Items).HasField("_items").UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OrderItemEntity>(entity =>
        {
            entity.ToTable("order_items", table =>
            {
                table.HasCheckConstraint("CK_order_items_Quantity", "\"Quantity\" > 0");
                table.HasCheckConstraint("CK_order_items_UnitPrice", "\"UnitPrice\" > 0");
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.ProductName).HasMaxLength(160).IsRequired();
            entity.Property(item => item.UnitPrice).HasPrecision(18, 2);
            entity.Property(item => item.CurrencyCode).HasMaxLength(3).IsRequired().HasDefaultValue("USD");
            entity.Ignore(item => item.LineTotal);
            entity.HasOne<ProductEntity>().WithMany().HasForeignKey(item => item.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
