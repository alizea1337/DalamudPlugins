using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using ECommons;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Excel;
using Lumina.Text.ReadOnly;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Text;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Game;

/// <summary>What became of a Yes/No answered only when it is one of the known questions.</summary>
internal enum QuestionAnswer
{
    /// <summary>No Yes/No is up.</summary>
    None,
    /// <summary>It was one of ours and was answered.</summary>
    Answered,
    /// <summary>A Yes/No that isn't one of ours: left alone, for the player.</summary>
    NotOurs,
    /// <summary>It was ours, but its button isn't where it should be (the game may have been updated): not clicked.</summary>
    Unclickable,
    /// <summary>It was ours, but the game holds its Yes back for now (<see cref="Questions.YesHeld"/>): look again in a moment.</summary>
    Held,
}

/// <summary>
/// The Yes/No questions Provenance may answer, read from the game's own texts in the client's language
/// (<see cref="QuestionShape"/>): a text that can't be read gives no shape, so its question is left alone. Every Yes/No
/// answered on its own goes through <see cref="Answer"/>.
/// </summary>
internal static unsafe class Questions
{
    /// <summary>The shapes of these Addon rows (missing or blank ones left out). Never throws.</summary>
    public static IReadOnlyList<QuestionShape> Addon(params uint[] rows)
    {
        var shapes = new List<QuestionShape>();
        try
        {
            var sheet = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Addon>();
            foreach (var row in rows)
                if (sheet.GetRowOrDefault(row) is { } r) shapes.Add(Shape(r.Text));
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "The game's question texts (Addon {Rows}) couldn't be read; those questions are left alone", string.Join(", ", rows));
        }
        return shapes;
    }

    /// <summary>The shapes of a sheet read by name (a quest or event text sheet): these rows, the string in <paramref name="column"/>.</summary>
    public static IReadOnlyList<QuestionShape> Raw(string sheet, int column, params uint[] rows)
    {
        var shapes = new List<QuestionShape>();
        try
        {
            var s = Services.Data.Excel.GetSheet<RawRow>(Dalamud.Utility.ClientLanguageExtensions.ToLumina(Services.Data.Language), sheet);
            foreach (var row in rows)
                if (s.GetRowOrDefault(row) is { } r) shapes.Add(Shape(r.ReadStringColumn(column)));
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "The game's question texts ({Sheet}) couldn't be read; those questions are left alone", sheet);
        }
        return shapes;
    }

    /// <summary>A game text as fixed parts and gaps, read from its macro string (<see cref="QuestionShape.FromMacro"/>).</summary>
    public static QuestionShape Shape(ReadOnlySeString text) => QuestionShape.FromMacro(text.ToMacroString());

    /// <summary>Use the same rendering as SelectYesno.Text. Refuse rows with any variable fields.</summary>
    public static QuestionShape? FixedAddon(uint row)
    {
        try
        {
            var text = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRowOrDefault(row)?.Text;
            return text is { } value && Shape(value).Parts.Count == 1
                ? QuestionShape.Exact(GenericHelpers.GetText(value)) : null;
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "The game's question text (Addon {Row}) couldn't be read; that question is left alone", row);
            return null;
        }
    }

    /// <summary>The text of the Yes/No that's up, or null (none up, or its text can't be read).</summary>
    public static string? Prompt() => Prompt(0);

    /// <summary>When a caller owns a particular window, read only that instance.</summary>
    public static string? Prompt(uint expectedId)
    {
        var yesno = Interact.Ready("SelectYesno");
        if (yesno == null || expectedId != 0 && yesno->Id != expectedId) return null;
        try { return new AddonMaster.SelectYesno((nint)yesno).Text; }
        catch (Exception) { return null; }
    }

    private static readonly YesHold yesHold = new();

    /// <summary>
    /// The Yes of the question that's up is still greyed out, and only just: wait, bounded (<see cref="YesHold"/>). A caller whose
    /// confirmation is used up by the click looks here before it. False with no question up, or its button not where it should be.
    /// </summary>
    public static bool YesHeld()
    {
        var yesno = (AddonSelectYesno*)Interact.Ready("SelectYesno");
        var button = yesno == null ? null : yesno->YesButton;
        return yesHold.Held(DateTime.UtcNow, yesno == null ? 0u : yesno->Id, enabled: !Interact.Greyed(button));
    }

    private static readonly GreyedYes greyedYes = new();
    private static string greyedBy = "";

    /// <summary>
    /// From <see cref="Interact"/>: the Yes of the question that's up is being clicked (<see cref="YesHold.Clicked"/>). One still greyed
    /// out is noted in the log with the file that asked for it (<paramref name="by"/>), and so is what comes of it.
    /// </summary>
    public static void YesClicked(bool greyed, string by)
    {
        yesHold.Clicked();
        if (greyed)
        {
            greyedBy = System.IO.Path.GetFileNameWithoutExtension(by);
            DebugLog.Write("questions", $"{greyedBy}: Yes clicked while still greyed out");
        }
        if (greyed || greyedYes.Watching) greyedYes.Clicked(DateTime.UtcNow, Interact.VisibleWindow("SelectYesno"), Prompt(), greyed);
    }

    /// <summary>Plugin.cs, every frame: what a Yes clicked while greyed out came to, for the log (no question text).</summary>
    public static void WatchGreyedYes()
    {
        if (greyedYes.Watching && greyedYes.Outcome(DateTime.UtcNow, Interact.VisibleWindow("SelectYesno"), Prompt()) is { } outcome)
            DebugLog.Write("questions", $"{greyedBy}: the question with the greyed out Yes {outcome}");
    }

    /// <summary>
    /// Answers the Yes/No that's up (<paramref name="yes"/> or no) only when its text fits one of <paramref name="known"/>;
    /// any other is left alone for the player. Never logs the text (it can name a player).
    /// </summary>
    public static QuestionAnswer Answer(IReadOnlyList<QuestionShape> known, bool yes = true, [CallerFilePath] string by = "")
    {
        var yesno = Interact.Ready("SelectYesno");
        if (yesno == null) return QuestionAnswer.None;
        string? text;
        try { text = new AddonMaster.SelectYesno((nint)yesno).Text; }
        catch (Exception) { text = null; }
        if (!QuestionShape.AnyFits(text, known)) return QuestionAnswer.NotOurs;
        if (yes && YesHeld()) return QuestionAnswer.Held;
        var clicked = yes ? Interact.Yes(yesno, by: by) : Interact.No(yesno);
        return clicked ? QuestionAnswer.Answered : QuestionAnswer.Unclickable;
    }

    /// <summary>The Addon rows of the questions after a knock-out: "Return to &lt;home point&gt;?" (111, 196), "Return to your home point?" (117), "Accept Raise?" (112), "Accept Raise from &lt;name&gt;?" (3787).</summary>
    public static readonly uint[] KnockOutRows = { 111, 196, 117, 112, 3787 };

    private static readonly Lazy<IReadOnlyList<QuestionShape>> knockOut = new(() => Addon(KnockOutRows));

    /// <summary>The questions answered Yes while the character is knocked out (a party invite or anything else is left alone).</summary>
    public static IReadOnlyList<QuestionShape> KnockOut => knockOut.Value;

    /// <summary>How long a knocked-out character waits for one of <see cref="KnockOut"/> before the run stops.</summary>
    public static readonly TimeSpan KnockOutLimit = TimeSpan.FromMinutes(3);

    /// <summary>Why a step stops at a Yes/No it doesn't know: for the step's own failure message.</summary>
    public static string NotOursReason => L("a question Provenance doesn't know is open (left for you to answer)");

    /// <summary>Why a step stops at its own question whose button isn't where it should be.</summary>
    public static string UnclickableReason => L("the game's Yes/No window isn't as Provenance expects (the game may have been updated), so it wasn't clicked");
}
