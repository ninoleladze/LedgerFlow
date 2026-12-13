namespace LedgerFlow.Ledger.Api.Domain;

public enum AccountType
{
    /// <summary>A customer wallet. Can never go below zero available balance.</summary>
    Customer = 0,

    /// <summary>Internal account representing money entering/leaving the system (the other side of deposits).</summary>
    ExternalFunding = 1,
}

/// <summary>
/// A ledger account. <see cref="Balance"/> is a cached projection of the account's postings
/// (kept in the same transaction and verifiable through the reconciliation endpoint);
/// <see cref="Held"/> is money reserved by in-flight payments.
/// Concurrent updates are guarded by PostgreSQL's <c>xmin</c> system column (optimistic concurrency).
/// </summary>
public sealed class Account
{
    private Account() { }

    public Guid Id { get; private set; }
    public string OwnerName { get; private set; } = string.Empty;
    public string Currency { get; private set; } = string.Empty;
    public AccountType Type { get; private set; }
    public decimal Balance { get; private set; }
    public decimal Held { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public uint Version { get; private set; }

    public decimal Available => Balance - Held;

    public static Account OpenCustomer(string ownerName, string currency, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(ownerName))
            throw new LedgerException("invalid_owner", "Owner name is required.");

        currency = Money.NormalizeCurrency(currency);
        if (!Money.SupportedCurrencies.Contains(currency))
            throw new LedgerException("unsupported_currency", $"Currency '{currency}' is not supported.");

        return new Account
        {
            Id = Guid.CreateVersion7(now),
            OwnerName = ownerName.Trim(),
            Currency = currency,
            Type = AccountType.Customer,
            CreatedAt = now,
        };
    }

    public static Account ExternalFunding(Guid id, string currency, DateTimeOffset createdAt) => new()
    {
        Id = id,
        OwnerName = $"External funding ({currency})",
        Currency = currency,
        Type = AccountType.ExternalFunding,
        CreatedAt = createdAt,
    };

    /// <summary>Reserves money for a payment. Returns false when the customer cannot cover it.</summary>
    public bool TryHold(decimal amount)
    {
        EnsurePositive(amount);
        if (Type == AccountType.Customer && Available < amount)
            return false;

        Held += amount;
        return true;
    }

    public void ReleaseHold(decimal amount)
    {
        EnsurePositive(amount);
        if (amount > Held)
            throw new LedgerException("hold_underflow", "Cannot release more than is held.");
        Held -= amount;
    }

    /// <summary>Applies one line of a balanced journal entry. Positive = money in, negative = money out.</summary>
    internal void ApplyPosting(decimal signedAmount)
    {
        var newBalance = Balance + signedAmount;
        if (Type == AccountType.Customer && newBalance < 0)
            throw new LedgerException("insufficient_funds", "Posting would overdraw a customer account.");
        Balance = newBalance;
    }

    private static void EnsurePositive(decimal amount)
    {
        if (!Money.IsValidAmount(amount))
            throw new LedgerException("invalid_amount", "Amount must be positive with at most two decimal places.");
    }
}
