using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LedgerFlow.Payments.Api.Domain;

/// <summary>
/// The accepted request behind a payment. The unique <see cref="IdempotencyKey"/> plus the
/// <see cref="RequestHash"/> let clients retry safely: same key + same body replays the original
/// result, same key + different body is rejected.
/// </summary>
public sealed class PaymentRequest
{
    private PaymentRequest() { }

    public Guid Id { get; private set; }
    public string IdempotencyKey { get; private set; } = string.Empty;
    public string RequestHash { get; private set; } = string.Empty;
    public Guid SourceAccountId { get; private set; }
    public Guid DestinationAccountId { get; private set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }

    public static PaymentRequest Accept(string idempotencyKey, Guid source, Guid destination, decimal amount, string currency, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        IdempotencyKey = idempotencyKey,
        RequestHash = Hash(source, destination, amount, currency),
        SourceAccountId = source,
        DestinationAccountId = destination,
        Amount = amount,
        Currency = currency,
        CreatedAt = now,
    };

    public static string Hash(Guid source, Guid destination, decimal amount, string currency)
    {
        var canonical = string.Create(CultureInfo.InvariantCulture, $"{source:N}|{destination:N}|{amount:0.00}|{currency.ToUpperInvariant()}");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}
