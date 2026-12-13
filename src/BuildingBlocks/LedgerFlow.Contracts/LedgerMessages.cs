namespace LedgerFlow.Contracts;

// Messages handled and emitted by the Ledger service.
// Every message carries the PaymentId so the payment saga can correlate it.

/// <summary>Place a hold on <see cref="Amount"/> in the source account.</summary>
public sealed record ReserveFunds(Guid PaymentId, Guid AccountId, decimal Amount, string Currency);

/// <summary>Turn an existing hold into a balanced journal entry (source → destination).</summary>
public sealed record CaptureFunds(Guid PaymentId, Guid SourceAccountId, Guid DestinationAccountId, decimal Amount, string Currency);

/// <summary>Compensation: drop the hold that was placed for a payment.</summary>
public sealed record ReleaseFunds(Guid PaymentId, string Reason);

public sealed record FundsReserved(Guid PaymentId, Guid HoldId);

public sealed record FundsReservationFailed(Guid PaymentId, string Reason);

public sealed record FundsCaptured(Guid PaymentId, Guid JournalEntryId);

public sealed record FundsCaptureFailed(Guid PaymentId, string Reason);

public sealed record FundsReleased(Guid PaymentId);
