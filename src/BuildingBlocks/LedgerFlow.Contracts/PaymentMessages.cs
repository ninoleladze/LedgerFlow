namespace LedgerFlow.Contracts;

/// <summary>Raised (through the transactional outbox) when the Payments API accepts a payment.</summary>
public sealed record PaymentSubmitted(
    Guid PaymentId,
    Guid SourceAccountId,
    Guid DestinationAccountId,
    decimal Amount,
    string Currency,
    DateTimeOffset SubmittedAt);

public sealed record PaymentCompleted(
    Guid PaymentId,
    Guid SourceAccountId,
    Guid DestinationAccountId,
    decimal Amount,
    string Currency,
    DateTimeOffset CompletedAt);

public sealed record PaymentFailed(
    Guid PaymentId,
    Guid SourceAccountId,
    Guid DestinationAccountId,
    decimal Amount,
    string Currency,
    string Reason,
    DateTimeOffset FailedAt);

public sealed record RiskCheckRequested(Guid PaymentId, Guid SourceAccountId, decimal Amount, string Currency);

public sealed record RiskCheckPassed(Guid PaymentId);

public sealed record RiskCheckRejected(Guid PaymentId, string Reason);
