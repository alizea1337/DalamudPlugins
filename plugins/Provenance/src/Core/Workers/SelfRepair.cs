using System;
using System.Collections.Generic;
using ECommons;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Game;
using Provenance.Core.Logic.Text;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>The game's own self-repair, one input at a time. The caller watches the gear's condition and the time limit.</summary>
internal static unsafe class SelfRepair
{
    private const uint RepairAction = 6;

    /// <summary>Self-repair's questions: Addon 863 and 17221 ("Repair as many … using the following materials?"), 14943 (a higher grade of dark matter).</summary>
    public static readonly uint[] QuestionRows = { 863, 17221, 14943 };

    private static readonly Lazy<IReadOnlyList<QuestionShape>> RepairQuestions = new(() => Questions.Addon(QuestionRows));

    public static string TimedOut => L("Couldn't repair. Self-repair needs Dark Matter of a high enough grade in your bags.");

    /// <param name="Sent">An input went to the game.</param>
    /// <param name="Wait">Seconds to wait before the next step.</param>
    /// <param name="Problem">Why the repair can't go on, or null.</param>
    public readonly record struct Result(bool Sent, double Wait, string? Problem = null);

    /// <summary>The next input. Never while a scene is busy.</summary>
    public static Result Step()
    {
        // "Repair as many … using the following materials?" (Addon 863, 17221) and "… dark matter of a higher grade …
        // Proceed?" (14943): yes. Any other Yes/No is left for the player, and the repair stops with the reason.
        switch (Questions.Answer(RepairQuestions.Value))
        {
            case QuestionAnswer.Answered: return new(true, 1.5);
            case QuestionAnswer.Held: return new(false, 0.3);
            case QuestionAnswer.NotOurs: return new(false, 0, L($"Couldn't repair: {Questions.NotOursReason}."));
            case QuestionAnswer.Unclickable: return new(false, 0, L($"Couldn't repair: {Questions.UnclickableReason}."));
        }
        if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("Repair", out var repair) && GenericHelpers.IsAddonReady(repair))
        {
            new AddonMaster.Repair((nint)repair).RepairAll();
            return new(true, 1);
        }
        return new(GameState.Use(ActionType.GeneralAction, RepairAction), 1);
    }
}
