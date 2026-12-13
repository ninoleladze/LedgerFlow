using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace LedgerFlow.Notifications.Api.Data;

public sealed class NotificationsDbContext(DbContextOptions<NotificationsDbContext> options) : DbContext(options)
{
    public DbSet<Notification> Notifications => Set<Notification>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Notification>(n =>
        {
            n.ToTable("notifications");
            n.HasKey(x => x.Id);
            n.Property(x => x.Message).HasMaxLength(500).IsRequired();
            // Business-level idempotency on top of the MassTransit inbox.
            n.HasIndex(x => new { x.PaymentId, x.AccountId, x.Kind }).IsUnique();
            n.HasIndex(x => new { x.AccountId, x.CreatedAt });
        });

        modelBuilder.AddInboxStateEntity();
        modelBuilder.AddOutboxMessageEntity();
        modelBuilder.AddOutboxStateEntity();
    }
}
