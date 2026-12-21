using Tenpai.Logic;
using Xunit;

namespace Tenpai.Tests;

public sealed class CallLabelTests
{
    private static readonly string[] Seven = ["Riichi", "Pon", "Chi", "Kan", "Tsumo", "Ron", "Pass"];

    [Fact]
    public void TheSevenCallNamesAndTheExtrasMapToTheirCalls()
    {
        var labels = CallLabels.Build(Seven, [("Skip", Call.Pass), ("Abort", Call.Abort), ("", Call.Abort)]);
        Assert.NotNull(labels);
        Assert.Equal(Call.Kan, labels["kan"]);
        Assert.Equal(Call.Pass, labels["Skip"]);
        Assert.Equal(Call.Abort, labels["Abort"]);
        Assert.False(labels.ContainsKey(""));
    }

    [Fact]
    public void AMissingOrRepeatedCallNameMakesNoLabels()
    {
        Assert.Null(CallLabels.Build(["Riichi", "Pon", "", "Kan", "Tsumo", "Ron", "Pass"], []));
        Assert.Null(CallLabels.Build(["Riichi", "Pon", "PON", "Kan", "Tsumo", "Ron", "Pass"], []));
        Assert.Null(CallLabels.Build(["Riichi", "Pon", "Chi"], []));
    }

    [Fact]
    public void AnExtraNameThatTakesOneOfTheSevenForAnotherCallMakesNoLabels()
    {
        Assert.Null(CallLabels.Build(Seven, [("Ron", Call.Abort)]));
        Assert.NotNull(CallLabels.Build(Seven, [("Pass", Call.Pass)]));
    }
}
