using System;
using Provenance.Core.Logic.Text;
using Xunit;

namespace Provenance.Tests;

public class QuestionShapeTests
{
    // null stands for a part the game fills in (a number, an item, a place).
    private static readonly QuestionShape Purchase = QuestionShape.Of("Purchase ", null, " ", null, " for ", null, " gil?");
    private static readonly QuestionShape DrawAgain = QuestionShape.Of("Pay ", null, " ", null, " to draw another cosmic fortune?\n(Credits remaining: ", null, ")");
    private static readonly QuestionShape Home = QuestionShape.Of("Return to your home point?");

    [Theory]
    [InlineData("Purchase 3 iron ores for 1,200 gil?")]
    [InlineData("Purchase  3 iron ores\nfor 1,200 gil?")]
    [InlineData("PURCHASE 1 Grade 8 Tincture for 999 gil?")]
    public void TheGamesOwnQuestionFitsWithAnythingInItsGaps(string prompt) => Assert.True(Purchase.Fits(prompt));

    [Theory]
    [InlineData("Purchase 3 iron ores for 1,200 gil (5% fee included)?")]
    [InlineData("Sell 3 iron ores for 1,200 gil?")]
    [InlineData("3 iron ores for 1,200 gil?")]
    [InlineData("")]
    public void AnyOtherQuestionDoesnt(string prompt) => Assert.False(Purchase.Fits(prompt));

    [Fact]
    public void EveryFixedPartMustBeThereInOrderNotOnlyTheEnds()
    {
        Assert.True(DrawAgain.Fits("Pay 1,000 Cosmocredits to draw another cosmic fortune?\n(Credits remaining: 5,400)"));
        // The same two ends around another question.
        Assert.False(DrawAgain.Fits("Pay 1,000 Cosmocredits to leave the planet?\n(Credits remaining: 5,400)"));
    }

    [Fact]
    public void AQuestionWithNothingFilledInMustBeTheWholePrompt()
    {
        Assert.True(Home.Fits("Return to your home point?"));
        Assert.True(Home.Fits(" Return to your\nhome point? "));
        Assert.False(Home.Fits("Return to your home point? Your party will be left behind."));
    }

    [Fact]
    public void ATextTheGameDidntGiveFitsNothing()
    {
        Assert.False(QuestionShape.Of("").Fits(""));
        Assert.False(QuestionShape.Of("", null, "  ").Fits("anything"));
        Assert.False(QuestionShape.Of(null).Fits("anything"));
    }

    [Fact]
    public void AShapeWithTooLittleFixedTextFitsNothing()
    {
        // "Return to <place>?": "Returnto" and "?" are too little to tell one question from another... unless long enough.
        Assert.False(QuestionShape.Of("To ", null, "?").Fits("To Limsa Lominsa?"));
        Assert.True(QuestionShape.Of("Return to ", null, "?").Fits("Return to Limsa Lominsa?"));
    }

    [Fact]
    public void AnyOfSeveralShapesMayFit()
    {
        var shapes = new[] { Home, Purchase };
        Assert.True(QuestionShape.AnyFits("Return to your home point?", shapes));
        Assert.False(QuestionShape.AnyFits("Accept the party invite?", shapes));
        Assert.False(QuestionShape.AnyFits("Return to your home point?", Array.Empty<QuestionShape>()));
    }
}
