using Microsoft.EntityFrameworkCore;

namespace Microservices.PaymentService;

public sealed class PaymentDbContext(DbContextOptions<PaymentDbContext> options) : DbContext(options)
{
    public DbSet<PaymentAttemptRecord> Payments => Set<PaymentAttemptRecord>();
    public DbSet<PaymentRefundRecord> Refunds => Set<PaymentRefundRecord>();
    public DbSet<WebhookInboxRecord> WebhookInbox => Set<WebhookInboxRecord>();
    public DbSet<PaymentOutboxRecord> Outbox => Set<PaymentOutboxRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PaymentAttemptRecord>(entity =>
        {
            entity.ToTable("payment_attempts", table => table.HasCheckConstraint("CK_payment_amount_minor", "\"AmountMinor\" > 0"));
            entity.HasKey(payment => payment.Id);
            entity.Property(payment => payment.IdempotencyKey).HasMaxLength(128).IsRequired();
            entity.Property(payment => payment.RequestHash).HasMaxLength(64).IsRequired();
            entity.Property(payment => payment.CurrencyCode).HasMaxLength(3).IsRequired();
            entity.Property(payment => payment.Gateway).HasMaxLength(24).IsRequired();
            entity.Property(payment => payment.Method).HasMaxLength(16).IsRequired();
            entity.Property(payment => payment.Status).HasMaxLength(32).IsRequired();
            entity.Property(payment => payment.GatewayReference).HasMaxLength(128);
            entity.Property(payment => payment.GatewayPaymentReference).HasMaxLength(128);
            entity.Property(payment => payment.RecipientEmail).HasMaxLength(254);
            entity.Property(payment => payment.RecipientPhone).HasMaxLength(32);
            entity.Property(payment => payment.EmailConsented).IsRequired();
            entity.Property(payment => payment.SmsConsented).IsRequired();
            entity.HasIndex(payment => payment.IdempotencyKey).IsUnique();
            entity.HasIndex(payment => new { payment.Gateway, payment.GatewayReference })
                .IsUnique().HasFilter("\"GatewayReference\" IS NOT NULL");
            entity.HasIndex(payment => new { payment.OrderId, payment.CreatedUtc });
        });

        modelBuilder.Entity<WebhookInboxRecord>(entity =>
        {
            entity.ToTable("webhook_inbox");
            entity.HasKey(webhook => webhook.Id);
            entity.Property(webhook => webhook.Gateway).HasMaxLength(24).IsRequired();
            entity.Property(webhook => webhook.EventId).HasMaxLength(160).IsRequired();
            entity.Property(webhook => webhook.EventType).HasMaxLength(128).IsRequired();
            entity.Property(webhook => webhook.BodySha256).HasMaxLength(64).IsRequired();
            entity.HasIndex(webhook => new { webhook.Gateway, webhook.EventId }).IsUnique();
        });

        modelBuilder.Entity<PaymentRefundRecord>(entity =>
        {
            entity.ToTable("payment_refunds", table => table.HasCheckConstraint("CK_payment_refund_amount_minor", "\"AmountMinor\" > 0"));
            entity.HasKey(refund => refund.Id);
            entity.Property(refund => refund.IdempotencyKey).HasMaxLength(128).IsRequired();
            entity.Property(refund => refund.RequestHash).HasMaxLength(64).IsRequired();
            entity.Property(refund => refund.CurrencyCode).HasMaxLength(3).IsRequired();
            entity.Property(refund => refund.Status).HasMaxLength(32).IsRequired();
            entity.Property(refund => refund.GatewayRefundReference).HasMaxLength(128);
            entity.HasIndex(refund => refund.IdempotencyKey).IsUnique();
            entity.HasIndex(refund => refund.GatewayRefundReference).IsUnique()
                .HasFilter("\"GatewayRefundReference\" IS NOT NULL");
            entity.HasOne<PaymentAttemptRecord>().WithMany().HasForeignKey(refund => refund.PaymentId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PaymentOutboxRecord>(entity =>
        {
            entity.ToTable("payment_outbox");
            entity.HasKey(message => message.Id);
            entity.Property(message => message.EventType).HasMaxLength(128).IsRequired();
            entity.Property(message => message.PayloadJson).IsRequired();
            entity.Property(message => message.LastError).HasMaxLength(1000);
            entity.HasIndex(message => new { message.PublishedUtc, message.NextAttemptUtc, message.CreatedUtc });
        });
    }
}