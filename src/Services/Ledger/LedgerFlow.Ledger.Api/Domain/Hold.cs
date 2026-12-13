namespace LedgerFlow.Ledger.Api.Domain;

public enum HoldStatus
{
    Active = 0,
    Captured = 1,
    Released = 2,
}

/// <summary>Money reserved on an account for one payment. At most one hold exists per payment.</summary>
public sealed class Hold
{
    private Hold() { }

    public Guid Id { get; private set; }
    public Guid PaymentId { get; private set; }
    public Guid AccountId { get; private set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = string.Empty;
    public HoldStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }

    public static Hold Place(Guid paymentId, Account account, decimal amount, DateTimeOffset now)
    {
        if (!account.TryHold(amount))
            throw new LedgerException("insufficient_funds", "Insufficient available funds.");

        return new Hold
        {
            Id = Guid.CreateVersion7(now),
            PaymentId = paymentId,
            AccountId = account.Id,
            Amount = amount,
            Currency = account.Currency,
            Status = HoldStatus.Active,
            CreatedAt = now,
        };
    }

    /// <summary>Converts the hold into a journal entry moving the money to <paramref name="destination"/>.</summary>
    public JournalEntry Capture(Account source, Account destination, DateTimeOffset now)
    {
        EnsureActive();
        if (source.Id != AccountId)
            throw new LedgerException("hold_mismatch", "Hold does not belong to the source account.");
        if (destination.Currency != Currency)
            throw new LedgerException("currency_mismatch", "Destination account currency does not match.");

        source.ReleaseHold(Amount);
        var entry = JournalEntry.Create(
            $"Payment {PaymentId}",
            [(source, -Amount), (destination, Amount)],
            now,
            PaymentId);

        Status = HoldStatus.Captured;
        ClosedAt = now;
        return entry;
    }

    public void Release(Account source, DateTimeOffset now)
    {
        EnsureActive();
        source.ReleaseHold(Amount);
        Status = HoldStatus.Released;
        ClosedAt = now;
    }

    private void EnsureActive()
    {
        if (Status != HoldStatus.Active)
            throw new LedgerException("hold_closed", $"Hold is already {Status}.");
    }
}
