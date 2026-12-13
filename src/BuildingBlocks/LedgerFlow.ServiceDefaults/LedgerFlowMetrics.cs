using System.Diagnostics.Metrics;

namespace LedgerFlow.ServiceDefaults;

/// <summary>Business metrics exported through OpenTelemetry.</summary>
public sealed class LedgerFlowMetrics
{
    public const string MeterName = "LedgerFlow";

    private readonly Counter<long> _paymentsSubmitted;
    private readonly Counter<long> _paymentsCompleted;
    private readonly Counter<long> _paymentsFailed;
    private readonly Counter<long> _idempotentReplays;

    public LedgerFlowMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _paymentsSubmitted = meter.CreateCounter<long>("ledgerflow.payments.submitted");
        _paymentsCompleted = meter.CreateCounter<long>("ledgerflow.payments.completed");
        _paymentsFailed = meter.CreateCounter<long>("ledgerflow.payments.failed");
        _idempotentReplays = meter.CreateCounter<long>("ledgerflow.payments.idempotent_replays");
    }

    public void PaymentSubmitted(string currency) => _paymentsSubmitted.Add(1, new KeyValuePair<string, object?>("currency", currency));

    public void PaymentCompleted(string currency) => _paymentsCompleted.Add(1, new KeyValuePair<string, object?>("currency", currency));

    public void PaymentFailed(string currency) => _paymentsFailed.Add(1, new KeyValuePair<string, object?>("currency", currency));

    public void IdempotentReplay() => _idempotentReplays.Add(1);
}
