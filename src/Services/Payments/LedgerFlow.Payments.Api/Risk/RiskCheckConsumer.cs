using LedgerFlow.Contracts;
using LedgerFlow.Payments.Api.Data;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LedgerFlow.Payments.Api.Risk;

/// <summary>Runs after the funds are held, so a rejection exercises the saga's compensation path.</summary>
public sealed class RiskCheckConsumer(
    PaymentsDbContext db,
    IOptions<RiskOptions> options,
    TimeProvider clock,
    ILogger<RiskCheckConsumer> logger) : IConsumer<RiskCheckRequested>
{
    public async Task Consume(ConsumeContext<RiskCheckRequested> context)
    {
        var message = context.Message;
        var since = clock.GetUtcNow().AddMinutes(-1);

        var recent = await db.PaymentRequests
            .CountAsync(r => r.SourceAccountId == message.SourceAccountId && r.CreatedAt >= since, context.CancellationToken);

        var decision = RiskPolicy.Evaluate(message.Amount, recent, options.Value);
        if (decision.Approved)
        {
            await context.Publish(new RiskCheckPassed(message.PaymentId));
        }
        else
        {
            logger.LogWarning("Payment {PaymentId} rejected by risk: {Reason}", message.PaymentId, decision.Reason);
            await context.Publish(new RiskCheckRejected(message.PaymentId, decision.Reason!));
        }

        await db.SaveChangesAsync(context.CancellationToken);
    }
}
