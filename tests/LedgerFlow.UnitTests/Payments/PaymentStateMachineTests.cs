using LedgerFlow.Contracts;
using LedgerFlow.Payments.Api.Saga;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace LedgerFlow.UnitTests.Payments;

/// <summary>Drives the saga through every path using MassTransit's in-memory test harness.</summary>
public sealed class PaymentStateMachineTests : IAsyncLifetime
{
    private ServiceProvider _provider = null!;
    private ITestHarness _harness = null!;
    private ISagaStateMachineTestHarness<PaymentStateMachine, PaymentState> _saga = null!;
    private PaymentStateMachine _machine = null!;

    private readonly Guid _paymentId = Guid.NewGuid();
    private readonly Guid _source = Guid.NewGuid();
    private readonly Guid _destination = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        _provider = new ServiceCollection()
            .AddMassTransitTestHarness(x => x.AddSagaStateMachine<PaymentStateMachine, PaymentState>().InMemoryRepository())
            .BuildServiceProvider(true);

        _harness = _provider.GetRequiredService<ITestHarness>();
        await _harness.Start();
        _saga = _harness.GetSagaStateMachineHarness<PaymentStateMachine, PaymentState>();
        _machine = _saga.StateMachine;
    }

    public async Task DisposeAsync()
    {
        await _harness.Stop();
        await _provider.DisposeAsync();
    }

    private Task Submit(decimal amount = 100m) =>
        _harness.Bus.Publish(new PaymentSubmitted(_paymentId, _source, _destination, amount, "GEL", DateTimeOffset.UtcNow));

    private async Task AssertState(Func<PaymentStateMachine, State> state) =>
        Assert.NotNull(await _saga.Exists(_paymentId, state, TimeSpan.FromSeconds(5)));

    private async Task<bool> WasPublished<T>(Func<T, bool>? filter = null) where T : class =>
        await _harness.Published.Any<T>(m => m.Context.Message is { } msg && (filter?.Invoke(msg) ?? true));

    [Fact]
    public async Task Happy_path_reserves_checks_risk_captures_and_completes()
    {
        await Submit();
        await AssertState(m => m.AwaitingFunds);
        Assert.True(await WasPublished<ReserveFunds>(m => m.PaymentId == _paymentId && m.AccountId == _source && m.Amount == 100m));

        await _harness.Bus.Publish(new FundsReserved(_paymentId, Guid.NewGuid()));
        await AssertState(m => m.AwaitingRiskCheck);
        Assert.True(await WasPublished<RiskCheckRequested>(m => m.PaymentId == _paymentId));

        await _harness.Bus.Publish(new RiskCheckPassed(_paymentId));
        await AssertState(m => m.AwaitingCapture);
        Assert.True(await WasPublished<CaptureFunds>(m => m.DestinationAccountId == _destination));

        var journalEntryId = Guid.NewGuid();
        await _harness.Bus.Publish(new FundsCaptured(_paymentId, journalEntryId));
        await AssertState(m => m.Completed);
        Assert.True(await WasPublished<PaymentCompleted>(m => m.PaymentId == _paymentId));

        var instance = _saga.Sagas.Contains(_paymentId)!;
        Assert.Equal(journalEntryId, instance.JournalEntryId);
    }

    [Fact]
    public async Task Insufficient_funds_fails_without_compensation()
    {
        await Submit();
        await AssertState(m => m.AwaitingFunds);

        await _harness.Bus.Publish(new FundsReservationFailed(_paymentId, "Insufficient funds."));

        await AssertState(m => m.Failed);
        Assert.True(await WasPublished<PaymentFailed>(m => m.Reason == "Insufficient funds."));
        Assert.False(await _harness.Published.Any<ReleaseFunds>());
    }

    [Fact]
    public async Task Risk_rejection_releases_the_hold_then_fails()
    {
        await Submit(50_000m);
        await AssertState(m => m.AwaitingFunds);
        await _harness.Bus.Publish(new FundsReserved(_paymentId, Guid.NewGuid()));
        await AssertState(m => m.AwaitingRiskCheck);

        await _harness.Bus.Publish(new RiskCheckRejected(_paymentId, "Too large"));
        await AssertState(m => m.Compensating);
        Assert.True(await WasPublished<ReleaseFunds>(m => m.PaymentId == _paymentId));
        Assert.False(await _harness.Published.Any<PaymentFailed>());

        await _harness.Bus.Publish(new FundsReleased(_paymentId));
        await AssertState(m => m.Failed);
        Assert.True(await WasPublished<PaymentFailed>(m => m.Reason == "Too large"));
    }

    [Fact]
    public async Task Capture_failure_is_compensated()
    {
        await Submit();
        await AssertState(m => m.AwaitingFunds);
        await _harness.Bus.Publish(new FundsReserved(_paymentId, Guid.NewGuid()));
        await AssertState(m => m.AwaitingRiskCheck);
        await _harness.Bus.Publish(new RiskCheckPassed(_paymentId));
        await AssertState(m => m.AwaitingCapture);

        await _harness.Bus.Publish(new FundsCaptureFailed(_paymentId, "Destination account does not exist."));

        await AssertState(m => m.Compensating);
        Assert.True(await WasPublished<ReleaseFunds>());
    }

    [Fact]
    public async Task Duplicate_submission_is_ignored()
    {
        await Submit();
        await AssertState(m => m.AwaitingFunds);

        await Submit();
        Assert.True(await _saga.Consumed.Any<PaymentSubmitted>(m => m.Context.Message.PaymentId == _paymentId));
        await AssertState(m => m.AwaitingFunds);

        Assert.Single(_harness.Published.Select<ReserveFunds>());
        Assert.False(await _harness.Published.Any<Fault<PaymentSubmitted>>());
    }
}
