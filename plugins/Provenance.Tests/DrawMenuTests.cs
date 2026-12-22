using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Provenance.Core.Logic.Text;
using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Which entry of an open menu pays for a cosmic fortune, with Orbitingway's price questions as the game's sheets give them
/// (Fixtures/yesno-questions.tsv).
/// </summary>
public sealed class DrawMenuTests
{
    private static readonly string[] YesNo = ["Yes.", "No."];

    private static List<QuestionShape> Prices(string language, [CallerFilePath] string here = "")
        => File.ReadAllLines(Path.Combine(Path.GetDirectoryName(here)!, "Fixtures", "yesno-questions.tsv")).Select(l => l.Split('\t'))
            .Where(p => p.Length == 4 && p[0] == language && (p[1], p[2]) is ("CtsWksLot", "24" or "25") or ("Addon", "16915" or "16934"))
            .Select(p => QuestionShape.FromMacro(p[3])).ToList();

    private static int Entry(string? prompt, IReadOnlyList<string> entries, bool atOrbitingway, string yes = "Yes", string language = "English")
        => DrawMenu.YesEntry(prompt, entries, Prices(language), yes, atOrbitingway);

    [Theory]
    [InlineData("English", "Pay 1,000 cosmocredits for a cosmic fortune?\n(Credits remaining: 2,500)", "Yes", "Yes.", "No.")]
    [InlineData("English", "Pay 1,000 cosmocredits to draw another cosmic fortune?\n(Credits remaining: 1,500)", "Yes", "Yes.", "No.")]
    [InlineData("German", "Möchtest du 1.000 Lunare Credits einsetzen und dein Kosmo-Glück versuchen?\n(In Besitz: 2.500)", "Ja", "Ja", "Nein")]
    [InlineData("French", "Un essai à la Roue de la fortune cosmique coûte 1 000 crédits lunaires.\n[Crédits lunaires possédés : 2 500]", "Lancer", "Lancer", "Annuler")]
    public void The_price_question_is_known_by_its_text_wherever_it_shows(string language, string prompt, string yes, string first, string second)
    {
        Assert.Equal(0, Entry(prompt, [first, second], atOrbitingway: false, yes, language));
        Assert.Equal(1, Entry(prompt, [second, first], atOrbitingway: false, yes, language));
    }

    [Theory]
    [InlineData("Teleport to the Bestways Burrow?")]
    [InlineData("")]
    [InlineData(null)]
    public void Another_or_an_unread_question_is_paid_only_at_Orbitingway(string? prompt)
    {
        Assert.Equal(-1, Entry(prompt, YesNo, atOrbitingway: false));
        Assert.Equal(0, Entry(prompt, YesNo, atOrbitingway: true));
    }

    [Fact]
    public void Only_the_whole_entry_counts()
    {
        Assert.Equal(-1, Entry("", ["Yes, tell me more.", "No."], atOrbitingway: true));
        Assert.Equal(1, Entry("", ["Yes, tell me more.", " yes "], atOrbitingway: true));
        Assert.Equal(-1, Entry("", ["Draw a cosmic fortune.", "Nothing."], atOrbitingway: true));
    }

    [Fact]
    public void Without_the_games_own_word_for_it_nothing_is_picked()
        => Assert.Equal(-1, Entry("", ["", "Yes."], atOrbitingway: true, yes: ""));
}
