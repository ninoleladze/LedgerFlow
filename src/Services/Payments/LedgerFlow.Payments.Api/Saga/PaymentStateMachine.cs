using LedgerFlow.Contracts;
using MassTransit;

namespace LedgerFlow.Payments.Api.Saga;

/// <summary>
/// Orchestrates a payment across services:
/// <code>
/// Submitted ─► AwaitingFunds ─► AwaitingRiskCheck ─► AwaitingCapture ─► Completed
///                   │                  │                    │
///                   │ insufficient     │ rejected           │ capture failed
///                   ▼                  ▼                    ▼
///                 Failed ◄────────── Compensating (release hold) ◄─┘
/// </code>
/// Every transition is persisted together with its outgoing messages (EF outbox),
/// and duplicate/late messages are ignored, so the saga is safe under at-least-once delivery.
/// </summary>
public sealed class PaymentStateMachine : MassTransitStateMachine<PaymentState>
{
    public PaymentStateMachine()
    {
        InstanceState(x => x.CurrentState);

        Event(() => Submitted, e => e.CorrelateById(m => m.Message.PaymentId));
        Event(() => Reserved, e => e.CorrelateById(m => m.Message.PaymentId));
        Event(() => ReservationFailed, e => e.CorrelateById(m => m.Message.PaymentId));
        Event(() => RiskPassed, e => e.CorrelateById(m => m.Message.PaymentId));
        Event(() => RiskRejected, e => e.CorrelateById(m => m.Message.PaymentId));
        Event(() => Captured, e => e.CorrelateById(m => m.Message.PaymentId));
        Event(() => CaptureFailed, e => e.CorrelateById(m => m.Message.PaymentId));
        Event(() => Released, e => e.CorrelateById(m => m.Message.PaymentId));

        Initially(
            When(Submitted)
                .Then(ctx =>
                {
                    var m = ctx.Message;
                    ctx.Saga.SourceAccountId = m.SourceAccountId;
                    ctx.Saga.DestinationAccountId = m.DestinationAccountId;
                    ctx.Saga.Amount = m.Amount;
                    ctx.Saga.Currency = m.Currency;
                    ctx.Saga.CreatedAt = m.SubmittedAt;
                    Touch(ctx.Saga);
                })
                .Publish(ctx => new ReserveFunds(ctx.Saga.CorrelationId, ctx.Saga.SourceAccountId, ctx.Saga.Amount, ctx.Saga.Currency))
                .TransitionTo(AwaitingFunds));

        During(AwaitingFunds,
            When(Reserved)
                .Then(ctx => { ctx.Saga.HoldId = ctx.Message.HoldId; Touch(ctx.Saga); })
                .Publish(ctx => new RiskCheckRequested(ctx.Saga.CorrelationId, ctx.Saga.SourceAccountId, ctx.Saga.Amount, ctx.Saga.Currency))
                .TransitionTo(AwaitingRiskCheck),
            When(ReservationFailed)
                .Then(ctx => Fail(ctx.Saga, ctx.Message.Reason))
                .Publish(ctx => PaymentFailedFrom(ctx.Saga))
                .TransitionTo(Failed));

        During(AwaitingRiskCheck,
            When(RiskPassed)
                .Then(ctx => Touch(ctx.Saga))
                .Publish(ctx => new CaptureFunds(ctx.Saga.CorrelationId, ctx.Saga.SourceAccountId, ctx.Saga.DestinationAccountId, ctx.Saga.Amount, ctx.Saga.Currency))
                .TransitionTo(AwaitingCapture),
            When(RiskRejected)
                .Then(ctx => Fail(ctx.Saga, ctx.Message.Reason))
                .Publish(ctx => new ReleaseFunds(ctx.Saga.CorrelationId, ctx.Message.Reason))
                .TransitionTo(Compensating));

        During(AwaitingCapture,
            When(Captured)
                .Then(ctx => { ctx.Saga.JournalEntryId = ctx.Message.JournalEntryId; Touch(ctx.Saga); })
                .Publish(ctx => new PaymentCompleted(ctx.Saga.CorrelationId, ctx.Saga.SourceAccountId, ctx.Saga.DestinationAccountId, ctx.Saga.Amount, ctx.Saga.Currency, ctx.Saga.UpdatedAt))
                .TransitionTo(Completed),
            When(CaptureFailed)
                .Then(ctx => Fail(ctx.Saga, ctx.Message.Reason))
                .Publish(ctx => new ReleaseFunds(ctx.Saga.CorrelationId, ctx.Message.Reason))
                .TransitionTo(Compensating));

        During(Compensating,
            When(Released)
                .Then(ctx => Touch(ctx.Saga))
                .Publish(ctx => PaymentFailedFrom(ctx.Saga))
                .TransitionTo(Failed));

        // At-least-once delivery means any message can arrive twice or late: ignore those.
        During(InStates(AwaitingFunds, AwaitingRiskCheck, AwaitingCapture, Compensating, Completed, Failed), Ignore(Submitted));
        During(InStates(AwaitingRiskCheck, AwaitingCapture, Compensating, Completed, Failed), Ignore(Reserved), Ignore(ReservationFailed));
        During(InStates(AwaitingCapture, Compensating, Completed, Failed), Ignore(RiskPassed), Ignore(RiskRejected));
        During(InStates(Compensating, Completed, Failed), Ignore(Captured), Ignore(CaptureFailed));
        During(InStates(Completed, Failed), Ignore(Released));
    }

    private static IEnumerable<State> InStates(params State[] states) => states;

    public State AwaitingFunds { get; private set; } = null!;
    public State AwaitingRiskCheck { get; private set; } = null!;
    public State AwaitingCapture { get; private set; } = null!;
    public State Compensating { get; private set; } = null!;
    public State Completed { get; private set; } = null!;
    public State Failed { get; private set; } = null!;

    public Event<PaymentSubmitted> Submitted { get; private set; } = null!;
    public Event<FundsReserved> Reserved { get; private set; } = null!;
    public Event<FundsReservationFailed> ReservationFailed { get; private set; } = null!;
    public Event<RiskCheckPassed> RiskPassed { get; private set; } = null!;
    public Event<RiskCheckRejected> RiskRejected { get; private set; } = null!;
    public Event<FundsCaptured> Captured { get; private set; } = null!;
    public Event<FundsCaptureFailed> CaptureFailed { get; private set; } = null!;
    public Event<FundsReleased> Released { get; private set; } = null!;

    private static void Touch(PaymentState saga) => saga.UpdatedAt = DateTimeOffset.UtcNow;

    private static void Fail(PaymentState saga, string reason)
    {
        saga.FailureReason = reason;
        Touch(saga);
    }

    private static PaymentFailed PaymentFailedFrom(PaymentState saga) => new(
        saga.CorrelationId, saga.SourceAccountId, saga.DestinationAccountId,
        saga.Amount, saga.Currency, saga.FailureReason ?? "Unknown failure", saga.UpdatedAt);
}
