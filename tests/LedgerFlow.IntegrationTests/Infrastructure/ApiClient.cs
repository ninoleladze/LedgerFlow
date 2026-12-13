using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace LedgerFlow.IntegrationTests.Infrastructure;

public sealed record AccountDto(Guid Id, string OwnerName, string Currency, decimal Balance, decimal Held, decimal Available);

public sealed record PaymentDto(Guid Id, string Status, decimal Amount, string Currency, string? FailureReason);

public sealed record TrialBalanceDto(string Currency, decimal Total, int Accounts);

public sealed record ReconciliationDto(Guid AccountId, decimal CachedBalance, decimal PostedBalance, bool Matches);

/// <summary>Thin typed helpers over the two services' HTTP APIs.</summary>
public sealed class ApiClient(LedgerFlowFixture fixture)
{
    private static readonly HashSet<string> TerminalStates = ["Completed", "Failed"];

    public async Task<AccountDto> OpenAccount(string owner, string currency = "GEL", decimal deposit = 0m)
    {
        var response = await fixture.Ledger.PostAsJsonAsync("/api/accounts", new { ownerName = owner, currency });
        response.EnsureSuccessStatusCode();
        var account = (await response.Content.ReadFromJsonAsync<AccountDto>())!;

        if (deposit > 0)
        {
            var funded = await fixture.Ledger.PostAsJsonAsync($"/api/accounts/{account.Id}/deposits", new { amount = deposit, reference = "test" });
            funded.EnsureSuccessStatusCode();
        }

        return await GetAccount(account.Id);
    }

    public async Task<AccountDto> GetAccount(Guid id) =>
        (await fixture.Ledger.GetFromJsonAsync<AccountDto>($"/api/accounts/{id}"))!;

    public Task<HttpResponseMessage> SubmitPayment(string idempotencyKey, Guid source, Guid destination, decimal amount, string currency = "GEL")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/payments")
        {
            Content = JsonContent.Create(new { sourceAccountId = source, destinationAccountId = destination, amount, currency }),
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return fixture.Payments.SendAsync(request);
    }

    public async Task<PaymentDto> Pay(Guid source, Guid destination, decimal amount)
    {
        var response = await SubmitPayment(Guid.NewGuid().ToString(), source, destination, amount);
        response.EnsureSuccessStatusCode();
        var payment = (await response.Content.ReadFromJsonAsync<PaymentDto>())!;
        return await WaitForTerminalState(payment.Id);
    }

    public async Task<PaymentDto> WaitForTerminalState(Guid paymentId, int timeoutSeconds = 60)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        PaymentDto? payment = null;
        while (DateTime.UtcNow < deadline)
        {
            payment = await fixture.Payments.GetFromJsonAsync<PaymentDto>($"/api/payments/{paymentId}");
            if (payment is not null && TerminalStates.Contains(payment.Status))
                return payment;
            await Task.Delay(150);
        }

        throw new TimeoutException($"Payment {paymentId} did not finish in time (last status: {payment?.Status}).");
    }

    public async Task<List<TrialBalanceDto>> TrialBalance() =>
        (await fixture.Ledger.GetFromJsonAsync<List<TrialBalanceDto>>("/api/ledger/trial-balance"))!;

    public async Task<ReconciliationDto> Reconcile(Guid accountId) =>
        (await fixture.Ledger.GetFromJsonAsync<ReconciliationDto>($"/api/accounts/{accountId}/reconciliation"))!;
}
