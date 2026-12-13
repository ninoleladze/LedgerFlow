using LedgerFlow.Payments.Api.Domain;
using LedgerFlow.Payments.Api.Saga;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace LedgerFlow.Payments.Api.Data;

public sealed class PaymentsDbContext(DbContextOptions<PaymentsDbContext> options) : DbContext(options)
{
    public DbSet<PaymentRequest> PaymentRequests => Set<PaymentRequest>();
    public DbSet<PaymentState> Payments => Set<PaymentState>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PaymentRequest>(request =>
        {
            request.ToTable("payment_requests");
            request.HasKey(r => r.Id);
            request.Property(r => r.IdempotencyKey).HasMaxLength(100).IsRequired();
            request.HasIndex(r => r.IdempotencyKey).IsUnique();
            request.Property(r => r.RequestHash).HasMaxLength(64).IsFixedLength().IsRequired();
            request.Property(r => r.Amount).HasPrecision(19, 2);
            request.Property(r => r.Currency).HasMaxLength(3).IsFixedLength().IsRequired();
            request.HasIndex(r => new { r.SourceAccountId, r.CreatedAt });
        });

        new PaymentStateMap().Configure(modelBuilder);

        modelBuilder.AddInboxStateEntity();
        modelBuilder.AddOutboxMessageEntity();
        modelBuilder.AddOutboxStateEntity();
    }
}
