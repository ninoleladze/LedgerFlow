using LedgerFlow.Contracts;
using LedgerFlow.Ledger.Api.Data;
using LedgerFlow.Ledger.Api.Domain;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace LedgerFlow.Ledger.Api.Consumers;

/// <summary>Compensating action: releases the hold placed for a payment that will not complete.</summary>
public sealed class ReleaseFundsConsumer(LedgerDbContext db, TimeProvider clock, ILogger<ReleaseFundsConsumer> logger)
    : IConsumer<ReleaseFunds>
{
    public async Task Consume(ConsumeContext<ReleaseFunds> context)
    {
        var message = context.Message;
        var ct = context.CancellationToken;

        var accountId = await db.Holds.AsNoTracking()
            .Where(h => h.PaymentId == message.PaymentId)
            .Select(h => (Guid?)h.AccountId)
            .SingleOrDefaultAsync(ct);

        if (accountId is { } id)
        {
            var accounts = await db.LockAccountsAsync([id], ct);
            var hold = await db.Holds.SingleAsync(h => h.PaymentId == message.PaymentId, ct);
            if (hold.Status == HoldStatus.Active)
            {
                hold.Release(accounts[id], clock.GetUtcNow());
                logger.LogInformation("Released hold for payment {PaymentId}: {Reason}", message.PaymentId, message.Reason);
            }
        }

        // Releasing an already-closed (or never placed) hold is a no-op, which keeps compensation idempotent.
        await context.Publish(new FundsReleased(message.PaymentId));
        await db.SaveChangesAsync(ct);
    }
}
