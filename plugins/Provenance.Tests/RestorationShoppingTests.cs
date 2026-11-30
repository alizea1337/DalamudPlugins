using Provenance.Modules.Diadem.Logic;
using Xunit;

namespace Provenance.Tests;

public class RestorationShoppingTests
{
    [Theory]
    [InlineData(12, 4, 3, 10, 3, 12)]
    [InlineData(20, 2, 3, 10, 3, 6)]
    [InlineData(1, 5, 6, 5, 0, 0)]
    [InlineData(5000, 1, 1, 99999, 99, 99)]
    [InlineData(2, 0, 1, 10, 0, 0)]
    public void Buys_whole_bundles_within_the_actual_balance(int requested, int units, int cost, int balance, int exchanges, int received)
    {
        var batch = RestorationShopping.Batch(requested, units, cost, balance);
        Assert.Equal(exchanges, batch.Exchanges);
        Assert.Equal(received, batch.Items);
    }

    [Fact]
    public void A_receipt_requires_both_the_items_and_the_currency_for_the_same_exchange()
    {
        var receipt = new RestorationReceipt(21, 100, 1000, 4, 30, 2);
        Assert.Equal(PurchaseEvidence.Pending, receipt.Check(100, 1000));
        Assert.Equal(PurchaseEvidence.Ambiguous, receipt.Check(104, 1000));
        Assert.Equal(PurchaseEvidence.Ambiguous, receipt.Check(100, 970));
        Assert.Equal(PurchaseEvidence.Received, receipt.Check(108, 940));
        Assert.Equal(PurchaseEvidence.Ambiguous, receipt.Check(108, 930));
    }
}
