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

    /// <summary>The entry that pays and the one that doesn't, as each client's own sheet has them (CtsWksLot rows 26 and 27).</summary>
    private static readonly Dictionary<string, (string Pay, string Leave)> Answers = new()
    {
        ["English"] = ("Yes.", "No."), ["German"] = ("Ja", "Nein"), ["French"] = ("Lancer", "Annuler"), ["Japanese"] = ("はい", "いいえ"),
    };

    private static List<QuestionShape> Prices(string language, [CallerFilePath] string here = "")
        => File.ReadAllLines(Path.Combine(Path.GetDirectoryName(here)!, "Fixtures", "yesno-questions.tsv")).Select(l => l.Split('\t'))
            .Where(p => p.Length == 4 && p[0] == language && (p[1], p[2]) is ("CtsWksLot", "24" or "25") or ("Addon", "16915" or "16934"))
            .Select(p => QuestionShape.FromMacro(p[3])).ToList();

    private static int Entry(string? prompt, IReadOnlyList<string> entries, bool atOrbitingway, string yes = "Yes", string language = "English")
        => DrawMenu.YesEntry(prompt, entries, Prices(language), yes, atOrbitingway);

    [Theory]
    [InlineData("English", "Pay 1,000 cosmocredits for a cosmic fortune?\n(Credits remaining: 2,500)")]
    [InlineData("English", "Trade a Big Bang ticket for a Big Bang fortune?\n(Tickets remaining: 3)")]
    [InlineData("English", "Pay 1,000 cosmocredits to draw another cosmic fortune?\n(Credits remaining: 1,500)")]
    [InlineData("English", "Trade a Big Bang ticket to draw another Big Bang fortune?\n(Tickets remaining: 2)")]
    [InlineData("German", "Möchtest du 1.000 Lunare Credits einsetzen und dein Kosmo-Glück versuchen?\n(In Besitz: 2.500)")]
    [InlineData("German", "Möchtest du ein Urknall-Los einsetzen und dein Kosmo-Glück: Urknall versuchen?\n(In Besitz: 3)")]
    [InlineData("German", "1.000 Lunare Credits verwenden, um dich noch einmal am Kosmo-Glück zu versuchen?\n(Lunare Credits in Besitz: 1.500)")]
    [InlineData("German", "Ein Urknall-Los verwenden, um dich noch einmal am Kosmo-Glück: Urknall zu versuchen?\n(In Besitz: 2)")]
    [InlineData("French", "Un essai à la Roue de la fortune cosmique coûte 1\u00a0000 crédits lunaires.\n[Crédits lunaires possédés : 2\u00a0500]")]
    [InlineData("French", "Vous devez utiliser un ticket Big Bang pour effectuer un essai à la Roue de la fortune - Big Bang.\n[Tickets Big Bang possédés : 3]")]
    [InlineData("French", "Voulez-vous dépenser 1\u00a0000 crédits lunaires pour retenter votre chance à la Roue de la fortune cosmique ?\n[Crédits lunaires possédés : 1\u00a0500]")]
    [InlineData("French", "Voulez-vous dépenser un ticket Big Bang pour retenter votre chance à la Roue de la fortune - Big Bang ?\n[Tickets Big Bang possédés\u00a0: 2]")]
    [InlineData("Japanese", "コスモフォーチュンに挑戦するには、\n1,000月面クレジットが必要です。\nよろしいですか？\n[所持月面クレジット：2,500]")]
    [InlineData("Japanese", "コスモフォーチュン・ビッグバンに挑戦するには、\nビッグバンチケットが1枚必要です。\nよろしいですか？\n[所持チケット数：3]")]
    [InlineData("Japanese", "1,000月面クレジットを消費して、\nもう一度コスモフォーチュンに挑戦しますか？\n[所持月面クレジット：1,500]")]
    [InlineData("Japanese", "ビッグバンチケットを消費して、\nもう一度コスモフォーチュン・ビッグバンに挑戦しますか？\n[所持チケット数：2]")]
    public void The_price_question_is_known_by_its_text_wherever_it_shows(string language, string prompt)
    {
        var (pay, leave) = Answers[language];
        Assert.Equal(0, Entry(prompt, [pay, leave], atOrbitingway: false, pay, language));
        Assert.Equal(1, Entry(prompt, [leave, pay], atOrbitingway: false, pay, language));
    }

    /// <summary>
    /// The entry that draws for credits (CtsWksLot row 7) names the price in brackets. The sheet's text has them empty, the menu
    /// filled in, so only what stands before them can be looked for in the menu.
    /// </summary>
    [Theory]
    [InlineData("Draw a cosmic fortune. ( required: )", "Draw a cosmic fortune", "Draw a cosmic fortune. (Cosmocredits required: 1,000)")]
    [InlineData("Am Kosmo-Glück versuchen ( )", "Am Kosmo-Glück versuchen", "Am Kosmo-Glück versuchen (1.000 Lunare Credits)")]
    [InlineData("Tenter votre chance à la Roue de la fortune cosmique ( )", "Tenter votre chance à la Roue de la fortune cosmique", "Tenter votre chance à la Roue de la fortune cosmique (1\u00a0000 crédits lunaires)")]
    [InlineData("コスモフォーチュンに挑戦する（）", "コスモフォーチュンに挑戦する", "コスモフォーチュンに挑戦する（1,000月面クレジット）")]
    [InlineData("Nothing.", "Nothing", "Nothing.")]
    public void An_entry_is_looked_for_by_its_text_before_the_price(string sheet, string expected, string inTheMenu)
    {
        Assert.Equal(expected, DrawMenu.Label(sheet));
        Assert.Contains(expected, inTheMenu);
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
