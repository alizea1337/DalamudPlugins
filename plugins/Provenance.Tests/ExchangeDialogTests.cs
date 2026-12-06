using System.Linq;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The item-exchange confirmation is clicked only when it shows exactly the purchase that was sent. The game fills it
/// (2026.11.25 client, the scrip exchange's buy) after setting all 35 values to "unset", then writes each reward and cost
/// slot until the first empty one, so the slots after it stay unset rather than 0.
/// </summary>
public class ExchangeDialogTests
{
    private const uint Tome = 12238, Scrip = 33914;

    // As 0.36.2 saw it: Tome of Geological Folklore - Coerthas for 125 Purple Gatherers' Scrips. The tome doesn't
    // stack, so its count is 0; the second reward and the other costs are unset.
    private static DialogValue[] Confirmation(uint item = Tome, uint count = 0, uint currency = Scrip, uint total = 125)
    {
        var values = Enumerable.Repeat(DialogValue.Unset, 35).ToArray();
        values[8] = DialogValue.Of(item);
        values[10] = DialogValue.Of(26001);
        values[18] = DialogValue.Of(count);
        values[23] = DialogValue.Of(currency);
        values[26] = DialogValue.Of(65087);
        values[29] = DialogValue.Of(total);
        return values;
    }

    [Fact]
    public void TheScripExchangesConfirmationWithItsUnsetSlotsIsAccepted()
    {
        Assert.Null(ExchangeDialog.ItemTerms(Confirmation(), Tome, outputs: 1, Scrip, cost: 125));
        // The plain item exchange writes 0 into the slots it doesn't use; that stays accepted.
        var zeros = Confirmation();
        foreach (var i in new[] { 9, 19, 24, 25, 30, 31 }) zeros[i] = DialogValue.Of(0);
        Assert.Null(ExchangeDialog.ItemTerms(zeros, Tome, 1, Scrip, 125));
        // Things that stack show their count.
        Assert.Null(ExchangeDialog.ItemTerms(Confirmation(count: 5), Tome, 5, Scrip, 125));
    }

    [Fact]
    public void AConfirmationForAnythingElseIsRefusedAndSaysWhichCheckFailed()
    {
        Assert.Contains("reward", ExchangeDialog.ItemTerms(Confirmation(item: 12239), Tome, 1, Scrip, 125));
        Assert.Contains("cost item", ExchangeDialog.ItemTerms(Confirmation(currency: 33913), Tome, 1, Scrip, 125));
        Assert.Contains("total", ExchangeDialog.ItemTerms(Confirmation(total: 250), Tome, 1, Scrip, 125));
        Assert.Contains("count", ExchangeDialog.ItemTerms(Confirmation(count: 2), Tome, 1, Scrip, 125));
        Assert.Contains("count", ExchangeDialog.ItemTerms(Confirmation(), Tome, 2, Scrip, 250 ));
        var second = Confirmation();
        second[9] = DialogValue.Of(4545);
        Assert.Contains("second reward", ExchangeDialog.ItemTerms(second, Tome, 1, Scrip, 125));
        var more = Confirmation();
        more[24] = DialogValue.Of(5);
        Assert.Contains("second cost", ExchangeDialog.ItemTerms(more, Tome, 1, Scrip, 125));
        var text = Confirmation();
        text[8] = new DialogValue(true, null);
        Assert.NotNull(ExchangeDialog.ItemTerms(text, Tome, 1, Scrip, 125));
        Assert.Contains("34 values", ExchangeDialog.ItemTerms(Confirmation()[..34], Tome, 1, Scrip, 125));
    }

    [Theory]
    [InlineData(18)]
    [InlineData(23)]
    [InlineData(29)]
    public void AConfirmationStillFillingInIsRefused(int unset)
    {
        var values = Confirmation();
        values[unset] = DialogValue.Unset;
        Assert.NotNull(ExchangeDialog.ItemTerms(values, Tome, 1, Scrip, 125));
    }

    [Theory]
    [InlineData(9, false)]
    [InlineData(24, false)]
    [InlineData(19, true)]
    [InlineData(30, true)]
    [InlineData(31, true)]
    public void AnythingInASlotThatMustBeEmptyIsRefused(int slot, bool number)
    {
        var values = Confirmation();
        // A non-number (text, say) or a number other than 0.
        values[slot] = number ? DialogValue.Of(3) : new DialogValue(true, null);
        Assert.NotNull(ExchangeDialog.ItemTerms(values, Tome, 1, Scrip, 125));
    }

    [Fact]
    public void TheLogLineShowsTheValuesTheChecksRead()
    {
        var line = ExchangeDialog.Describe(Confirmation());
        Assert.Contains("8=12238", line);
        Assert.Contains("9=unset", line);
        Assert.Contains("23=33914", line);
        Assert.Contains("29=125", line);
    }
}
