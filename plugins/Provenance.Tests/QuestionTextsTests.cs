using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Provenance.Core.Logic.Text;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The Yes/No questions Provenance answers, as the game's sheets give them (Fixtures/yesno-questions.tsv: the macro
/// strings of each row in English, German, French and Japanese, dumped with Lumina from this PC's game data), against
/// the common questions a stranger or the game may ask meanwhile: a party invite, declining one, a teleport offer,
/// leaving the party, a friend request, a linkshell invite.
/// </summary>
public class QuestionTextsTests
{
    /// <summary>The rows Provenance answers (Addon), and Orbitingway's price questions (CtsWksLot).</summary>
    private static readonly uint[] Answered = { 3406, 16915, 16934, 5719, 111, 196, 117, 112, 3787, 5452, 5451, 863, 17221, 14943, 17015, 17016, 102686 };

    /// <summary>Questions from others: party invite (120), declining it (121), teleport offer (1800), leave and abandon (108), leave party (122), friend request (126), linkshell invite (134).</summary>
    private static readonly uint[] Others = { 120, 121, 1800, 108, 122, 126, 134 };

    private static readonly string[] Languages = { "English", "German", "French", "Japanese" };

    private static List<(string Language, string Sheet, uint Row, string Macro)> Rows([CallerFilePath] string here = "")
        => File.ReadAllLines(Path.Combine(Path.GetDirectoryName(here)!, "Fixtures", "yesno-questions.tsv"))
            .Select(l => l.Split('\t'))
            .Where(p => p.Length == 4)
            .Select(p => (p[0], p[1], uint.Parse(p[2]), p[3]))
            .ToList();

    private static IEnumerable<string> Macros(string language, bool answered)
        => Rows().Where(r => r.Language == language && (answered ? r.Sheet == "CtsWksLot" || Answered.Contains(r.Row) : r.Sheet == "Addon" && Others.Contains(r.Row)))
            .Select(r => r.Macro);

    /// <summary>The prompt as the game would show it, with a name or a number in each filled-in part.</summary>
    private static string Filled(string macro, string fill)
        => string.Concat(QuestionShape.Pieces(macro).Select(p => p ?? fill));

    [Fact]
    public void TheFixtureHasEveryRowInEveryLanguage()
    {
        foreach (var language in Languages)
        {
            Assert.Equal(Answered.Length + 2, Macros(language, true).Count());
            Assert.Equal(Others.Length, Macros(language, false).Count());
        }
    }

    [Theory]
    [InlineData(@"Purchase <num(lnum2)> <ennoun(Item,3,lnum1,lnum2,1)> for <kilo(lnum3,\,)> gil?", new[] { "Purchase", "for", "gil?" })]
    [InlineData("Return to your home point?", new[] { "Returntoyourhomepoint?" })]
    [InlineData("<colortype(500)><edgecolortype(501)>Da du den Katalysator nicht besitzt.<edgecolortype(0)><colortype(0)><br>Trotzdem fortfahren?", new[] { "DadudenKatalysatornichtbesitzt.Trotzdemfortfahren?" })]
    [InlineData("Freund<->schafts<nbsp>anfrage von <string(lstr1)> annehmen?", new[] { "Freundschaftsanfragevon", "annehmen?" })]
    [InlineData(@"Ein \<b\> <if([lnum1>0],<br> <sheet(Item,lnum2,9)>,)>!", new[] { "Ein<b>", "!" })]
    public void AMacroStringReadsAsFixedTextAndGaps(string macro, string[] parts)
        => Assert.Equal(parts, QuestionShape.FromMacro(macro).Parts);

    [Fact]
    public void EveryAnsweredQuestionFitsItselfInEveryLanguage()
    {
        foreach (var language in Languages)
        foreach (var macro in Macros(language, true))
        {
            var shape = QuestionShape.FromMacro(macro);
            Assert.True(shape.Fits(Filled(macro, "Bob Smith")), $"{language}: {macro}");
            Assert.True(shape.Fits(Filled(macro, "12")), $"{language}: {macro}");
        }
    }

    [Theory]
    [InlineData("English", "Use an Aetheryte Ticket to teleport free of charge? (Total: 12)")]
    [InlineData("German", "Teleport-Ticket (Besitz: 12) verbrauchen und gebührenfrei teleportieren?")]
    public void TheTicketQuestionIsKnownAsTheGameShowsIt(string language, string prompt)
        => Assert.True(QuestionShape.FromMacro(Rows().Single(r => r.Language == language && r.Row == 102686).Macro).Fits(prompt));

    [Fact]
    public void NoAnsweredQuestionFitsAPartyInviteOrAnotherCommonQuestionInAnyLanguage()
    {
        foreach (var language in Languages)
        {
            var shapes = Macros(language, true).Select(QuestionShape.FromMacro).ToList();
            foreach (var other in Macros(language, false))
            foreach (var fill in new[] { "Bob Smith", "Limsa Lominsa", "Return to Bob", "Purchase 1 Bob for 2 gil?" })
                Assert.False(QuestionShape.AnyFits(Filled(other, fill), shapes), $"{language}: \"{Filled(other, fill)}\"");
        }
    }

    [Fact]
    public void AShapeThatOpensOrEndsWithAGapNeedsMoreFixedText()
    {
        // Seven fixed characters are enough between fixed ends, not with a gap at either end.
        Assert.True(QuestionShape.Of("Abc ", null, " defg").Fits("Abc Bob defg"));
        Assert.False(QuestionShape.Of(null, " Abc defg").Fits("Bob Abc defg"));
        Assert.False(QuestionShape.Of("Abc defg ", null).Fits("Abc defg Bob"));
        Assert.True(QuestionShape.Of(null, " wiederbeleben lassen?").Fits("Bob wiederbeleben lassen?"));
    }
}
