using LedgerFlow.Payments.Api.Risk;

namespace LedgerFlow.UnitTests.Payments;

public class RiskPolicyTests
{
    private static readonly RiskOptions Options = new() { SinglePaymentLimit = 1_000m, MaxPaymentsPerMinute = 5 };

    [Fact]
    public void Approves_normal_payment() =>
        Assert.True(RiskPolicy.Evaluate(999.99m, 1, Options).Approved);

    [Fact]
    public void Amount_at_the_limit_is_allowed() =>
        Assert.True(RiskPolicy.Evaluate(1_000m, 1, Options).Approved);

    [Fact]
    public void Rejects_amount_over_the_limit()
    {
        var decision = RiskPolicy.Evaluate(1_000.01m, 1, Options);
        Assert.False(decision.Approved);
        Assert.Contains("single-payment limit", decision.Reason);
    }

    [Fact]
    public void Rejects_when_velocity_is_exceeded()
    {
        var decision = RiskPolicy.Evaluate(10m, 6, Options);
        Assert.False(decision.Approved);
        Assert.Contains("Velocity", decision.Reason);
    }
}
