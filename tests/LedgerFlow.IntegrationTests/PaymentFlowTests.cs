using System.Net;
using System.Net.Http.Json;
using LedgerFlow.IntegrationTests.Infrastructure;

namespace LedgerFlow.IntegrationTests;

[Collection(LedgerFlowCollection.Name)]
public sealed class PaymentFlowTests(LedgerFlowFixture fixture)
{
    private readonly ApiClient _api = new(fixture);

    [DockerFact]
    public async Task Payment_moves_money_end_to_end_and_the_ledger_stays_balanced()
    {
        var alice = await _api.OpenAccount("Alice", deposit: 1_000m);
        var bob = await _api.OpenAccount("Bob");

        var payment = await _api.Pay(alice.Id, bob.Id, 250m);

        Assert.Equal("Completed", payment.Status);
        Assert.Equal(750m, (await _api.GetAccount(alice.Id)).Balance);
        Assert.Equal(0m, (await _api.GetAccount(alice.Id)).Held);
        Assert.Equal(250m, (await _api.GetAccount(bob.Id)).Balance);
        Assert.All(await _api.TrialBalance(), line => Assert.Equal(0m, line.Total));
        Assert.True((await _api.Reconcile(alice.Id)).Matches);
    }

    [DockerFact]
    public async Task Retrying_with_the_same_idempotency_key_replays_the_original_payment()
    {
        var alice = await _api.OpenAccount("Alice", deposit: 100m);
        var bob = await _api.OpenAccount("Bob");
        var key = Guid.NewGuid().ToString();

        var first = await _api.SubmitPayment(key, alice.Id, bob.Id, 40m);
        var second = await _api.SubmitPayment(key, alice.Id, bob.Id, 40m);
        var conflicting = await _api.SubmitPayment(key, alice.Id, bob.Id, 41m);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal("true", second.Headers.GetValues("Idempotent-Replayed").Single());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, conflicting.StatusCode);

        var firstPayment = (await first.Content.ReadFromJsonAsync<PaymentDto>())!;
        var secondPayment = (await second.Content.ReadFromJsonAsync<PaymentDto>())!;
        Assert.Equal(firstPayment.Id, secondPayment.Id);

        await _api.WaitForTerminalState(firstPayment.Id);
        Assert.Equal(60m, (await _api.GetAccount(alice.Id)).Balance); // charged exactly once
    }

    [DockerFact]
    public async Task Insufficient_funds_fail_the_payment_without_moving_money()
    {
        var alice = await _api.OpenAccount("Alice", deposit: 10m);
        var bob = await _api.OpenAccount("Bob");

        var payment = await _api.Pay(alice.Id, bob.Id, 20m);

        Assert.Equal("Failed", payment.Status);
        Assert.Equal("Insufficient funds.", payment.FailureReason);
        Assert.Equal(10m, (await _api.GetAccount(alice.Id)).Available);
        Assert.Equal(0m, (await _api.GetAccount(bob.Id)).Balance);
    }

    [DockerFact]
    public async Task Risk_rejection_compensates_by_releasing_the_hold()
    {
        var alice = await _api.OpenAccount("Alice", deposit: 1_000m);
        var bob = await _api.OpenAccount("Bob");

        var payment = await _api.Pay(alice.Id, bob.Id, LedgerFlowFixture.RiskLimit + 1m);

        Assert.Equal("Failed", payment.Status);
        Assert.Contains("single-payment limit", payment.FailureReason);
        var after = await _api.GetAccount(alice.Id);
        Assert.Equal(1_000m, after.Balance);
        Assert.Equal(0m, after.Held);
    }

    [DockerFact]
    public async Task Concurrent_payments_from_one_account_never_overdraw_it()
    {
        const int payments = 20;
        const decimal amount = 100m;
        var alice = await _api.OpenAccount("Alice", deposit: 1_000m);
        var bob = await _api.OpenAccount("Bob");

        var results = await Task.WhenAll(Enumerable.Range(0, payments).Select(_ => _api.Pay(alice.Id, bob.Id, amount)));

        Assert.Equal(10, results.Count(p => p.Status == "Completed"));
        Assert.Equal(10, results.Count(p => p.Status == "Failed"));

        var aliceAfter = await _api.GetAccount(alice.Id);
        Assert.Equal(0m, aliceAfter.Balance);
        Assert.Equal(0m, aliceAfter.Held);
        Assert.Equal(1_000m, (await _api.GetAccount(bob.Id)).Balance);
        Assert.True((await _api.Reconcile(alice.Id)).Matches);
        Assert.True((await _api.Reconcile(bob.Id)).Matches);
    }
}
