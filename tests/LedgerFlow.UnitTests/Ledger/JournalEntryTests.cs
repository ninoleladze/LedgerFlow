using LedgerFlow.Ledger.Api.Data;
using LedgerFlow.Ledger.Api.Domain;

namespace LedgerFlow.UnitTests.Ledger;

public class JournalEntryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static Account Funding(string currency = "GEL") =>
        Account.ExternalFunding(LedgerDbContext.FundingAccountIds[currency], currency, Now);

    [Fact]
    public void Balanced_entry_moves_money_and_keeps_total_at_zero()
    {
        var funding = Funding();
        var alice = Account.OpenCustomer("Alice", "GEL", Now);

        var entry = JournalEntry.Create("Deposit", [(funding, -100m), (alice, 100m)], Now);

        Assert.Equal(100m, alice.Balance);
        Assert.Equal(-100m, funding.Balance);
        Assert.Equal(0m, entry.Postings.Sum(p => p.Amount));
        Assert.Equal(2, entry.Postings.Count);
    }

    [Fact]
    public void Unbalanced_entry_is_rejected()
    {
        var alice = Account.OpenCustomer("Alice", "GEL", Now);
        var bob = Account.OpenCustomer("Bob", "GEL", Now);

        var ex = Assert.Throws<LedgerException>(() => JournalEntry.Create("Broken", [(alice, -10m), (bob, 11m)], Now));
        Assert.Equal("unbalanced_entry", ex.Code);
    }

    [Fact]
    public void Single_line_entry_is_rejected()
    {
        var alice = Account.OpenCustomer("Alice", "GEL", Now);
        Assert.Throws<LedgerException>(() => JournalEntry.Create("One leg", [(alice, 0m)], Now));
    }

    [Fact]
    public void Mixed_currencies_are_rejected()
    {
        var gel = Funding("GEL");
        var usdCustomer = Account.OpenCustomer("Alice", "USD", Now);

        var ex = Assert.Throws<LedgerException>(() => JournalEntry.Create("FX", [(gel, -5m), (usdCustomer, 5m)], Now));
        Assert.Equal("currency_mismatch", ex.Code);
    }

    [Fact]
    public void Overdrawing_a_customer_fails_without_touching_any_balance()
    {
        var alice = Account.OpenCustomer("Alice", "GEL", Now);
        var bob = Account.OpenCustomer("Bob", "GEL", Now);

        var ex = Assert.Throws<LedgerException>(() => JournalEntry.Create("Too much", [(alice, -1m), (bob, 1m)], Now));

        Assert.Equal("insufficient_funds", ex.Code);
        Assert.Equal(0m, alice.Balance);
        Assert.Equal(0m, bob.Balance);
    }

    [Theory]
    [InlineData(0.001)]
    [InlineData(10.555)]
    public void Sub_cent_amounts_are_rejected(double amount)
    {
        var funding = Funding();
        var alice = Account.OpenCustomer("Alice", "GEL", Now);
        var value = (decimal)amount;

        Assert.Throws<LedgerException>(() => JournalEntry.Create("Fraction", [(funding, -value), (alice, value)], Now));
    }
}
