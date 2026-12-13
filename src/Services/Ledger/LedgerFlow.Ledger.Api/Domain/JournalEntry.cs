namespace LedgerFlow.Ledger.Api.Domain;

/// <summary>
/// An immutable, balanced set of postings: the sum of all lines is always exactly zero,
/// so money is only ever moved, never created or destroyed.
/// </summary>
public sealed class JournalEntry
{
    private readonly List<Posting> _postings = [];

    private JournalEntry() { }

    public Guid Id { get; private set; }

    /// <summary>Set for entries produced by a payment; unique, so a capture can never be booked twice.</summary>
    public Guid? PaymentId { get; private set; }

    public string Description { get; private set; } = string.Empty;
    public string Currency { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }
    public IReadOnlyList<Posting> Postings => _postings;

    public static JournalEntry Create(
        string description,
        IReadOnlyCollection<(Account Account, decimal Amount)> lines,
        DateTimeOffset now,
        Guid? paymentId = null)
    {
        if (lines.Count < 2)
            throw new LedgerException("unbalanced_entry", "A journal entry needs at least two postings.");
        if (lines.Any(l => l.Amount == 0 || decimal.Round(l.Amount, 2) != l.Amount))
            throw new LedgerException("invalid_amount", "Posting amounts must be non-zero with at most two decimal places.");
        if (lines.Sum(l => l.Amount) != 0)
            throw new LedgerException("unbalanced_entry", "Postings must sum to zero.");

        var currencies = lines.Select(l => l.Account.Currency).Distinct().ToList();
        if (currencies.Count != 1)
            throw new LedgerException("currency_mismatch", "All postings in an entry must share one currency.");

        var entry = new JournalEntry
        {
            Id = Guid.CreateVersion7(now),
            PaymentId = paymentId,
            Description = description,
            Currency = currencies[0],
            CreatedAt = now,
        };

        // Validate every line first so a failure leaves no account half-updated.
        foreach (var (account, amount) in lines)
        {
            if (account.Type == AccountType.Customer && account.Balance + amount < 0)
                throw new LedgerException("insufficient_funds", "Posting would overdraw a customer account.");
        }

        foreach (var (account, amount) in lines)
        {
            account.ApplyPosting(amount);
            entry._postings.Add(new Posting(Guid.CreateVersion7(now), entry.Id, account.Id, amount));
        }

        return entry;
    }
}

public sealed class Posting
{
    private Posting() { }

    public Posting(Guid id, Guid journalEntryId, Guid accountId, decimal amount)
    {
        Id = id;
        JournalEntryId = journalEntryId;
        AccountId = accountId;
        Amount = amount;
    }

    public Guid Id { get; private set; }
    public Guid JournalEntryId { get; private set; }
    public Guid AccountId { get; private set; }

    /// <summary>Signed amount: positive credits the account, negative debits it.</summary>
    public decimal Amount { get; private set; }
}
