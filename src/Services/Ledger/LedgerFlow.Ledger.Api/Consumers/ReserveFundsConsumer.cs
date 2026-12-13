using LedgerFlow.Contracts;
using LedgerFlow.Ledger.Api.Data;
using LedgerFlow.Ledger.Api.Domain;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace LedgerFlow.Ledger.Api.Consumers;

/// <summary>
/// Places a hold for a payment. The source account row is locked for the duration of the
/// transaction, so concurrent payments from one account are serialized and can never overdraw it.
/// Idempotent: a duplicated command finds the existing hold (unique per payment) and re-announces it.
/// </summary>
public sealed class ReserveFundsConsumer(LedgerDbContext db, TimeProvider clock, ILogger<ReserveFundsConsumer> logger)
    : IConsumer<ReserveFunds>
{
    public async Task Consume(ConsumeContext<ReserveFunds> context)
    {
        var message = context.Message;
        var ct = context.CancellationToken;

        var accounts = await db.LockAccountsAsync([message.AccountId], ct);
        accounts.TryGetValue(message.AccountId, out var account);

        var existing = await db.Holds.AsNoTracking().SingleOrDefaultAsync(h => h.PaymentId == message.PaymentId, ct);
        if (existing is not null)
        {
            await context.Publish(new FundsReserved(message.PaymentId, existing.Id));
            await db.SaveChangesAsync(ct);
            return;
        }

        var failure = account switch
        {
            null => "Source account does not exist.",
            { Type: not AccountType.Customer } => "Source account is not a customer account.",
            _ when account.Currency != Money.NormalizeCurrency(message.Currency) => "Currency does not match the source account.",
            _ when account.Available < message.Amount => "Insufficient funds.",
            _ => null,
        };

        if (failure is not null)
        {
            logger.LogInformation("Reservation for payment {PaymentId} rejected: {Reason}", message.PaymentId, failure);
            await context.Publish(new FundsReservationFailed(message.PaymentId, failure));
            await db.SaveChangesAsync(ct); // commits the outbox
            return;
        }

        var hold = Hold.Place(message.PaymentId, account!, message.Amount, clock.GetUtcNow());
        db.Holds.Add(hold);

        await context.Publish(new FundsReserved(message.PaymentId, hold.Id));
        await db.SaveChangesAsync(ct);

        logger.LogInformation("Held {Amount} {Currency} on account {AccountId} for payment {PaymentId}",
            message.Amount, account!.Currency, account.Id, message.PaymentId);
    }
}
