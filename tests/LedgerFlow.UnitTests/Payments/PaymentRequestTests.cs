using LedgerFlow.Payments.Api.Domain;

namespace LedgerFlow.UnitTests.Payments;

public class PaymentRequestTests
{
    private static readonly Guid Source = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Destination = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void Same_payload_produces_same_hash_regardless_of_formatting()
    {
        Assert.Equal(
            PaymentRequest.Hash(Source, Destination, 10m, "gel"),
            PaymentRequest.Hash(Source, Destination, 10.00m, "GEL"));
    }

    [Fact]
    public void Different_amount_produces_different_hash()
    {
        Assert.NotEqual(
            PaymentRequest.Hash(Source, Destination, 10m, "GEL"),
            PaymentRequest.Hash(Source, Destination, 10.01m, "GEL"));
    }

    [Fact]
    public void Swapping_accounts_produces_different_hash()
    {
        Assert.NotEqual(
            PaymentRequest.Hash(Source, Destination, 10m, "GEL"),
            PaymentRequest.Hash(Destination, Source, 10m, "GEL"));
    }
}
