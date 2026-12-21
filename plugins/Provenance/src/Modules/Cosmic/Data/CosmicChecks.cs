using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Diagnostics;

namespace Provenance.Modules.Cosmic.Data;

/// <summary>
/// Cosmic Exploration's fragile points for <c>/prov selfcheck</c>: its two shipped tables against the game's missions
/// (a patch with new missions or areas needs them rebuilt), and the game texts its menus and the tool upgrade's
/// question are known by.
/// </summary>
internal sealed class CosmicChecks : ISelfCheckPart
{
    private const string ScoresFix = "cd tools/CosmicScores; python build.py <ICE MissionScores.csv> ../../plugins/Provenance/Resources/cosmicscores.json <yyyy-MM-dd>";
    private const string RoutesFix = "cd tools/CosmicRoutes; python build.py <ICE GatherRoutes folder> <ICE GatheringUtil.cs> <folder with the XIVAPI unit/todo/marker dumps> "
                                     + "../../plugins/Provenance/Resources/cosmicroutes.json <yyyy-MM-dd>";

    private readonly CoreContext core;

    public CosmicChecks(CoreContext core) => this.core = core;

    public string Feature => "Cosmic Exploration";

    public IEnumerable<CheckItem> Check()
    {
        var scores = ShippedTables.Ids("cosmicscores.json", r => ShippedTables.Keys(r, "scores"));
        yield return TableCheck.Ids(Feature, "cosmicscores.json", "missions", scores, ShippedTables.In<WKSMissionUnit>(),
            "the class score goal doesn't know those missions", ScoresFix);
        var routes = ShippedTables.Ids("cosmicroutes.json", r => ShippedTables.Keys(r, "routes"));
        yield return TableCheck.Ids(Feature, "cosmicroutes.json", "mission areas", routes, ShippedTables.In<WKSMissionMapMarker>(),
            "gathering missions there search their area for nodes", RoutesFix);

        if (core.Plans.Catalog?.Cosmic() is { } data)
        {
            // Missions after the last one the table knows: new in a patch (the table has a hole or two among the old ones).
            var last = scores.Count == 0 ? 0 : scores.Max();
            yield return TableCheck.Covers(Feature, "cosmicscores.json", "newer missions", scores,
                data.Missions.Select(m => m.Id).Where(id => id > last), "the class score goal doesn't know those missions", ScoresFix);
            yield return TableCheck.Covers(Feature, "cosmicroutes.json", "gathering mission areas", routes,
                data.Missions.Where(m => m.IsGatherMission && m.MapMarker != 0).Select(m => m.MapMarker),
                "gathering missions there search their area for nodes", RoutesFix);
        }
        else yield return new CheckItem(Feature, CheckKind.Table, "the tables against this game's missions", CheckState.WhenSeen, "the catalogue is still being read; run it again in a moment");

        const string asks = "that question is left alone, so the step stops at it";
        foreach (var item in GameChecks.AddonTexts(Feature, "the draw-again question", asks, Run.FortuneDrawer.AgainQuestionRows)) yield return item;
        foreach (var item in GameChecks.AddonTexts(Feature, "the flight's question", asks, Run.PlanetTrip.TravelQuestionRows)) yield return item;

        const string menus = "that step falls back to English words or stops at the menu";
        yield return GameChecks.RawSheet(Feature, "custom/009/CtsWksSdgAttendant_00920", "the tool upgrade's question isn't recognised, so it is left open for the player and the run stops");
        yield return GameChecks.RawSheet(Feature, "custom/009/CtsWksLot_00918", menus);
        yield return GameChecks.RawSheet(Feature, "custom/009/CtsWksEntrance_00921", menus);
        yield return GameChecks.RawSheet(Feature, "custom/009/CtsWksTreasure_00966", menus);
        yield return GameChecks.RawSheet(Feature, "transport/AetheryteBestwaysBurrow", menus);
    }
}
