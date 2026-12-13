namespace LedgerFlow.Payments.Api.Risk;

public sealed class RiskOptions
{
    public const string Section = "Risk";

    /// <summary>Largest amount a single payment may move.</summary>
    public decimal SinglePaymentLimit { get; set; } = 10_000m;

    /// <summary>Velocity rule: payments one account may submit within a rolling minute.</summary>
    public int MaxPaymentsPerMinute { get; set; } = 60;
}

public sealed record RiskDecision(bool Approved, string? Reason)
{
    public static readonly RiskDecision Approve = new(true, null);

    public static RiskDecision Reject(string reason) => new(false, reason);
}

/// <summary>Pure, deterministic risk rules (easy to unit test, no I/O).</summary>
public static class RiskPolicy
{
    public static RiskDecision Evaluate(decimal amount, int paymentsInLastMinute, RiskOptions options)
    {
        if (amount > options.SinglePaymentLimit)
            return RiskDecision.Reject($"Amount exceeds the single-payment limit of {options.SinglePaymentLimit:0.00}.");

        if (paymentsInLastMinute > options.MaxPaymentsPerMinute)
            return RiskDecision.Reject($"Velocity limit exceeded: more than {options.MaxPaymentsPerMinute} payments per minute.");

        return RiskDecision.Approve;
    }
}
