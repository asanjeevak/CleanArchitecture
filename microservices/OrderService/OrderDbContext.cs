using Microsoft.EntityFrameworkCore;

namespace Microservices.OrderService;

public sealed class OrderDbContext(DbContextOptions<OrderDbContext> options) : DbContext(options)
{
    public DbSet<OrderRecord> Orders => Set<OrderRecord>();
    public DbSet<OrderLineRecord> OrderLines => Set<OrderLineRecord>();
    public DbSet<InventoryRecord> Inventory => Set<InventoryRecord>();
    public DbSet<OutboxRecord> Outbox => Set<OutboxRecord>();
    public DbSet<PaymentInboxRecord> PaymentInbox => Set<PaymentInboxRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OrderRecord>(entity =>
        {
            entity.ToTable("orders", table => table.HasCheckConstraint("CK_orders_TotalMinor", "\"TotalMinor\" > 0"));
            entity.HasKey(order => order.Id);
            entity.Property(order => order.IdempotencyKey).HasMaxLength(128).IsRequired();
            entity.Property(order => order.RequestHash).HasMaxLength(64).IsRequired();
            entity.Property(order => order.RecipientEmail).HasMaxLength(254);
            entity.Property(order => order.RecipientPhone).HasMaxLength(32);
            entity.Property(order => order.EmailNotificationsConsented).IsRequired();
            entity.Property(order => order.SmsNotificationsConsented).IsRequired();
            entity.Property(order => order.CurrencyCode).HasMaxLength(3).IsRequired();
            entity.Property(order => order.Status).HasMaxLength(32).IsRequired();
            entity.HasIndex(order => order.PaymentId).IsUnique();
            entity.HasIndex(order => order.IdempotencyKey).IsUnique();
            entity.HasMany(order => order.Items).WithOne().HasForeignKey(item => item.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<OrderLineRecord>(entity =>
        {
            entity.ToTable("order_lines", table =>
            {
                table.HasCheckConstraint("CK_order_lines_Quantity", "\"Quantity\" > 0");
                table.HasCheckConstraint("CK_order_lines_UnitPriceMinor", "\"UnitPriceMinor\" > 0");
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.ProductId).HasMaxLength(32).IsRequired();
            entity.Property(item => item.ProductName).HasMaxLength(160).IsRequired();
            entity.Property(item => item.CurrencyCode).HasMaxLength(3).IsRequired();
            entity.HasIndex(item => new { item.OrderId, item.ProductId }).IsUnique();
        });

        modelBuilder.Entity<InventoryRecord>(entity =>
        {
            entity.ToTable("inventory", table => table.HasCheckConstraint("CK_inventory_AvailableQuantity", "\"AvailableQuantity\" >= 0"));
            entity.HasKey(item => item.ProductId);
            entity.Property(item => item.ProductId).HasMaxLength(32);
        });

        modelBuilder.Entity<OutboxRecord>(entity =>
        {
            entity.ToTable("outbox");
            entity.HasKey(message => message.Id);
            entity.Property(message => message.EventType).HasMaxLength(128).IsRequired();
            entity.Property(message => message.PayloadJson).IsRequired();
            entity.HasIndex(message => new { message.PublishedUtc, message.CreatedUtc });
        });

        modelBuilder.Entity<PaymentInboxRecord>(entity =>
        {
            entity.ToTable("payment_inbox");
            entity.HasKey(message => message.EventId);
            entity.Property(message => message.Status).HasMaxLength(32).IsRequired();
        });
    }
}