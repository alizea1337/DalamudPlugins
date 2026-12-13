using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Modules.Tribes.Game;

namespace Provenance.Modules.Tribes.Data;

/// <summary>
/// The allied societies' fragile points for <c>/prov selfcheck</c>: the game texts the quests' Yes/No questions and
/// menu entries are known by (a missing one leaves its question unanswered, never accepted), and the shipped portals
/// against the game's warps and zones.
/// </summary>
internal sealed class TribeChecks : ISelfCheckPart
{
    private const string PortalsFix = "cd tools/QuestPortals; dotnet run -- <sqpack> ../../plugins/Provenance/Resources/portals.json";

    public string Feature => "Allied societies";

    public IEnumerable<CheckItem> Check()
    {
        const string asks = "the quest stops at that question instead of answering it";
        foreach (var item in GameChecks.AddonTexts(Feature, "a quest question", asks, QuestSteps.KnownQuestionRows)) yield return item;
        foreach (var item in GameChecks.AddonTexts(Feature, "the reward warning", asks, QuestSteps.RewardWarningRow)) yield return item;
        foreach (var item in GameChecks.AddonTexts(Feature, "starting a battle", asks, QuestSteps.CommenceRows)) yield return item;
        foreach (var item in GameChecks.AddonTexts(Feature, "knocked out", "after a knock-out only a question that came up later is answered", Questions.KnockOutRows))
            yield return item;
        foreach (var item in GameChecks.AddonTexts(Feature, "skipping a cutscene", "cutscenes aren't skipped from their menu", QuestSteps.SkipRows)) yield return item;
        foreach (var item in GameChecks.AddonTexts(Feature, "leaving a menu", "a menu without the quest's entry isn't left", QuestSteps.LeaveRows)) yield return item;

        const string portals = "quest steps behind those portals aren't reached";
        yield return TableCheck.Ids(Feature, "portals.json", "warps", ShippedTables.Ids("portals.json", r => ShippedTables.Field(r, "portals", "warp")),
            ShippedTables.In<Warp>(), portals, PortalsFix);
        yield return TableCheck.Ids(Feature, "portals.json", "zones", ShippedTables.Ids("portals.json", r =>
                ShippedTables.Field(r, "portals", "territory").Concat(ShippedTables.Field(r, "portals", "to"))),
            ShippedTables.In<TerritoryType>(), portals, PortalsFix);
    }
}
