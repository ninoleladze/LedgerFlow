using LedgerFlow.Ledger.Api.Data;
using LedgerFlow.Ledger.Api.Domain;

namespace LedgerFlow.UnitTests.Ledger;

public class HoldTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static Account FundedCustomer(decimal amount, string name = "Alice")
    {
        var funding = Account.ExternalFunding(LedgerDbContext.FundingAccountIds["GEL"], "GEL", Now);
        var account = Account.OpenCustomer(name, "GEL", Now);
        if (amount > 0)
            JournalEntry.Create("Deposit", [(funding, -amount), (account, amount)], Now);
        return account;
    }

    [Fact]
    public void Hold_reduces_available_but_not_balance()
    {
        var alice = FundedCustomer(100m);

        Hold.Place(Guid.NewGuid(), alice, 40m, Now);

        Assert.Equal(100m, alice.Balance);
        Assert.Equal(40m, alice.Held);
        Assert.Equal(60m, alice.Available);
    }

    [Fact]
    public void Cannot_hold_more_than_available()
    {
        var alice = FundedCustomer(100m);
        Hold.Place(Guid.NewGuid(), alice, 70m, Now);

        var ex = Assert.Throws<LedgerException>(() => Hold.Place(Guid.NewGuid(), alice, 40m, Now));

        Assert.Equal("insufficient_funds", ex.Code);
        Assert.Equal(70m, alice.Held);
    }

    [Fact]
    public void Capture_books_a_balanced_entry_and_clears_the_hold()
    {
        var alice = FundedCustomer(100m);
        var bob = FundedCustomer(0m, "Bob");
        var paymentId = Guid.NewGuid();
        var hold = Hold.Place(paymentId, alice, 30m, Now);

        var entry = hold.Capture(alice, bob, Now);

        Assert.Equal(HoldStatus.Captured, hold.Status);
        Assert.Equal(paymentId, entry.PaymentId);
        Assert.Equal(70m, alice.Balance);
        Assert.Equal(0m, alice.Held);
        Assert.Equal(30m, bob.Balance);
        Assert.Equal(0m, entry.Postings.Sum(p => p.Amount));
    }

    [Fact]
    public void Release_returns_the_money_to_available()
    {
        var alice = FundedCustomer(100m);
        var hold = Hold.Place(Guid.NewGuid(), alice, 30m, Now);

        hold.Release(alice, Now);

        Assert.Equal(HoldStatus.Released, hold.Status);
        Assert.Equal(100m, alice.Available);
    }

    [Fact]
    public void A_closed_hold_cannot_be_captured_again()
    {
        var alice = FundedCustomer(100m);
        var bob = FundedCustomer(0m, "Bob");
        var hold = Hold.Place(Guid.NewGuid(), alice, 30m, Now);
        hold.Capture(alice, bob, Now);

        var ex = Assert.Throws<LedgerException>(() => hold.Capture(alice, bob, Now));
        Assert.Equal("hold_closed", ex.Code);
        Assert.Equal(70m, alice.Balance);
    }

    [Fact]
    public void Unsupported_currency_cannot_be_opened()
    {
        var ex = Assert.Throws<LedgerException>(() => Account.OpenCustomer("Alice", "BTC", Now));
        Assert.Equal("unsupported_currency", ex.Code);
    }
}
