namespace LedgerFlow.Ledger.Api.Domain;

public static class Money
{
    public static readonly IReadOnlySet<string> SupportedCurrencies = new HashSet<string>(StringComparer.Ordinal) { "GEL", "USD", "EUR" };

    public static bool IsValidAmount(decimal amount) => amount > 0 && decimal.Round(amount, 2) == amount;

    public static string NormalizeCurrency(string currency) => currency.Trim().ToUpperInvariant();
}

public sealed class LedgerException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
