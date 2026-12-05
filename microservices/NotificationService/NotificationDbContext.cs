using Microsoft.EntityFrameworkCore;

namespace Microservices.NotificationService;

public sealed class NotificationDbContext(DbContextOptions<NotificationDbContext> options) : DbContext(options)
{
    public DbSet<NotificationInboxRecord> Inbox => Set<NotificationInboxRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<NotificationInboxRecord>(entity =>
        {
            entity.ToTable("notification_inbox");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Channel).HasMaxLength(16).IsRequired();
            entity.Property(item => item.Status).HasMaxLength(24).IsRequired();
            entity.Property(item => item.LastError).HasMaxLength(1000);
            entity.HasIndex(item => new { item.EventId, item.Channel }).IsUnique();
        });
    }
}