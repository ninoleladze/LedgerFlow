using System.Globalization;
using LedgerFlow.Contracts;
using LedgerFlow.Notifications.Api.Data;
using LedgerFlow.ServiceDefaults;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace LedgerFlow.Notifications.Api.Consumers;

/// <summary>
/// Turns payment outcomes into customer notifications. A real deployment would hand these to an
/// e-mail/SMS/push provider; here they are stored and exposed through the API.
/// </summary>
public sealed class PaymentNotificationsConsumer(
    NotificationsDbContext db,
    TimeProvider clock,
    LedgerFlowMetrics metrics,
    ILogger<PaymentNotificationsConsumer> logger) : IConsumer<PaymentCompleted>, IConsumer<PaymentFailed>
{
    public async Task Consume(ConsumeContext<PaymentCompleted> context)
    {
        var m = context.Message;
        var amount = Format(m.Amount, m.Currency);
        await AddOnce(m.PaymentId, m.SourceAccountId, NotificationKind.PaymentSent, $"You sent {amount}.", context.CancellationToken);
        await AddOnce(m.PaymentId, m.DestinationAccountId, NotificationKind.PaymentReceived, $"You received {amount}.", context.CancellationToken);
        await db.SaveChangesAsync(context.CancellationToken);

        metrics.PaymentCompleted(m.Currency);
        logger.LogInformation("Payment {PaymentId} completed: notified sender and receiver", m.PaymentId);
    }

    public async Task Consume(ConsumeContext<PaymentFailed> context)
    {
        var m = context.Message;
        await AddOnce(m.PaymentId, m.SourceAccountId, NotificationKind.PaymentFailed,
            $"Your payment of {Format(m.Amount, m.Currency)} failed: {m.Reason}", context.CancellationToken);
        await db.SaveChangesAsync(context.CancellationToken);

        metrics.PaymentFailed(m.Currency);
        logger.LogInformation("Payment {PaymentId} failed: notified sender", m.PaymentId);
    }

    private async Task AddOnce(Guid paymentId, Guid accountId, NotificationKind kind, string message, CancellationToken ct)
    {
        var exists = await db.Notifications.AnyAsync(n => n.PaymentId == paymentId && n.AccountId == accountId && n.Kind == kind, ct);
        if (exists)
            return;

        var now = clock.GetUtcNow();
        db.Notifications.Add(new Notification
        {
            Id = Guid.CreateVersion7(now),
            PaymentId = paymentId,
            AccountId = accountId,
            Kind = kind,
            Message = message.Length > 500 ? message[..500] : message,
            CreatedAt = now,
        });
    }

    private static string Format(decimal amount, string currency) =>
        string.Create(CultureInfo.InvariantCulture, $"{amount:N2} {currency}");
}
