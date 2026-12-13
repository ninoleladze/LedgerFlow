using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LedgerFlow.Payments.Api.Saga;

public sealed class PaymentStateMap : SagaClassMap<PaymentState>
{
    protected override void Configure(EntityTypeBuilder<PaymentState> entity, ModelBuilder model)
    {
        entity.ToTable("payment_sagas");
        entity.Property(x => x.CurrentState).HasMaxLength(64).IsRequired();
        entity.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
        entity.Property(x => x.Amount).HasPrecision(19, 2);
        entity.Property(x => x.FailureReason).HasMaxLength(500);
        entity.Property(x => x.Version).IsRowVersion();
        entity.HasIndex(x => x.SourceAccountId);
        entity.HasIndex(x => x.DestinationAccountId);
    }
}
