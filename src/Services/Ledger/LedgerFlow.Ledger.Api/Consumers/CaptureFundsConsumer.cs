using LedgerFlow.Contracts;
using LedgerFlow.Ledger.Api.Data;
using LedgerFlow.Ledger.Api.Domain;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace LedgerFlow.Ledger.Api.Consumers;

/// <summary>Books the balanced journal entry for a reserved payment and closes the hold.</summary>
public sealed class CaptureFundsConsumer(LedgerDbContext db, TimeProvider clock, ILogger<CaptureFundsConsumer> logger)
    : IConsumer<CaptureFunds>
{
    public async Task Consume(ConsumeContext<CaptureFunds> context)
    {
        var message = context.Message;
        var ct = context.CancellationToken;

        var accounts = await db.LockAccountsAsync([message.SourceAccountId, message.DestinationAccountId], ct);

        var booked = await db.JournalEntries.AsNoTracking()
            .Where(e => e.PaymentId == message.PaymentId)
            .Select(e => (Guid?)e.Id)
            .SingleOrDefaultAsync(ct);
        if (booked is { } journalEntryId)
        {
            await context.Publish(new FundsCaptured(message.PaymentId, journalEntryId));
            await db.SaveChangesAsync(ct);
            return;
        }

        var hold = await db.Holds.SingleOrDefaultAsync(h => h.PaymentId == message.PaymentId, ct);

        try
        {
            if (hold is null)
                throw new LedgerException("hold_missing", "No hold exists for this payment.");
            if (!accounts.TryGetValue(message.SourceAccountId, out var source) ||
                !accounts.TryGetValue(message.DestinationAccountId, out var destination))
                throw new LedgerException("account_missing", "Source or destination account does not exist.");

            var entry = hold.Capture(source, destination, clock.GetUtcNow());
            db.JournalEntries.Add(entry);

            await context.Publish(new FundsCaptured(message.PaymentId, entry.Id));
            await db.SaveChangesAsync(ct);

            logger.LogInformation("Captured payment {PaymentId} as journal entry {JournalEntryId}", message.PaymentId, entry.Id);
        }
        catch (LedgerException ex)
        {
            // Business failure: discard tracked changes, report it and let the saga compensate.
            db.ChangeTracker.Clear();
            logger.LogWarning("Capture for payment {PaymentId} failed: {Reason}", message.PaymentId, ex.Message);
            await context.Publish(new FundsCaptureFailed(message.PaymentId, ex.Message));
            await db.SaveChangesAsync(ct);
        }
    }
}
