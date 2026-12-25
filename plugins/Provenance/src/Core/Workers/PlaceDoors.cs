using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.SavedPlaces;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>
/// The ways in: a house's own door, the apartment building's entrance, the innkeeper's menu entry for the room, and the
/// questions on the way, all known by the game's own data and texts (in the client language), never by guessed words
/// or a menu position. Framework thread.
/// </summary>
internal static unsafe class PlaceDoors
{
    /// <summary>The Warp row behind every house's door: "Enter the estate hall?".</summary>
    private const uint HouseEnterWarp = 131148;
    /// <summary>An apartment building's entrance (EObj); the others are found by sharing its event.</summary>
    private const uint ApartmentEntrance = 2007402;
    /// <summary>The apartment entrance's menu, outside (row 0) and in the lobby (row 4): "Go to your apartment".</summary>
    private const string ApartmentMenuSheet = "custom/003/HouFixMansionEntrance_00359";
    private static readonly int[] ApartmentMenuRows = { 0, 4 };
    /// <summary>Addon row: "Enter your room?", the one question the apartment entrance may ask.</summary>
    private const uint ApartmentRoomQuestion = 6782;

    private static HashSet<uint>? houseDoors, apartmentDoors;
    private static readonly Dictionary<uint, string?> InnEntries = new();
    private static readonly Lazy<string> HouseQuestion = new(() =>
        Squash(Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Warp>().GetRowOrDefault(HouseEnterWarp)?.Question.ExtractText() ?? ""));
    private static readonly Lazy<string> ApartmentQuestion = new(() =>
        Squash(Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRowOrDefault(ApartmentRoomQuestion)?.Text.ExtractText() ?? ""));

    private static string Squash(string text) => new(text.Where(c => !char.IsWhiteSpace(c)).ToArray());

    /// <summary>For <c>/prov selfcheck</c>: the game's texts the door questions and the apartment menu are known by (a missing one is refused, never accepted).</summary>
    public static IEnumerable<Logic.Diagnostics.CheckItem> SelfCheck()
    {
        const string feature = "Places";
        const string effect = "trips into a house or apartment stop at the door's question";
        var warp = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Warp>().GetRowOrDefault(HouseEnterWarp)?.Question.ExtractText() ?? "";
        yield return warp.Trim().Length > 0
            ? Logic.Diagnostics.CheckItem.Ok(feature, Logic.Diagnostics.CheckKind.Data, $"Warp {HouseEnterWarp} (the house door's question)")
            : Logic.Diagnostics.CheckItem.Broken(feature, Logic.Diagnostics.CheckKind.Data, $"Warp {HouseEnterWarp}", $"the game text Warp {HouseEnterWarp} (the house door's question) is missing", effect);
        foreach (var item in GameChecks.AddonTexts(feature, "the apartment's question", effect, ApartmentRoomQuestion)) yield return item;
        yield return GameChecks.RawSheet(feature, ApartmentMenuSheet, "trips into an apartment don't find \"Go to your apartment\"");
    }

    /// <summary>
    /// The door to go through: the saved plot's own door at its loaded entrance, or the apartment
    /// building's entrance where the estate's teleport lands. Null when it isn't in sight.
    /// </summary>
    public static IGameObject? EntranceFromHere(SavedPlace s, bool usedEstateTeleport, Teleporter.Destination? estate)
    {
        if (!PlaceReach.OutsideInWard(s, estate)) return null;
        var atApartmentBuilding = false;
        if (s.Kind == PlaceKind.Apartment)
        {
            if ((s.ApartmentDivision ?? estate?.Address?.ApartmentDivision) is { } division)
            {
                if (PlaceReach.WardHere()?.Division != division + 1) return null;
                atApartmentBuilding = true;
            }
            else if (!usedEstateTeleport) return null;
        }
        var door = Door(s);
        return door != null && EstateApproach.CanWalkToDoor(s.Kind, usedEstateTeleport, Interact.Distance(door), atApartmentBuilding) ? door : null;
    }

    /// <summary>
    /// The saved house's plot entrance, seen from outside in its ward: known from the loaded ward before the door itself
    /// is in sight. Null for an apartment, elsewhere, or while the plot isn't loaded.
    /// </summary>
    public static Vector3? PlotEntrance(SavedPlace s, Teleporter.Destination? estate)
    {
        if (s.Kind != PlaceKind.House || !PlaceReach.OutsideInWard(s, estate)) return null;
        var plots = Plots(s);
        return plots.IsEmpty ? null : plots[s.Plot!.Value].EntrancePosition;
    }

    /// <summary>The way in from here, and where to walk for it (null when it needs no walk).</summary>
    public static (WayIn Way, Vector3? At) NextWayIn(SavedPlace s, bool usedEstateTeleport, bool walkFailed, Teleporter.Destination? estate)
    {
        var door = EntranceFromHere(s, usedEstateTeleport, estate)?.Position;
        var entrance = PlotEntrance(s, estate);
        float? far = entrance is { } e && Services.Objects.LocalPlayer is { } me ? Vector3.Distance(me.Position, e) : null;
        var way = EstateApproach.Next(door != null, far, usedEstateTeleport, walkFailed);
        return (way, way switch { WayIn.Door => door, WayIn.PlotEntrance => entrance, _ => null });
    }

    private static IGameObject? Door(SavedPlace s)
    {
        if (s.Kind == PlaceKind.Apartment)
        {
            apartmentDoors ??= SameEvent(ApartmentEntrance);
            return Interact.Nearest(ObjectKind.EventObj, apartmentDoors.Contains);
        }
        var plots = Plots(s);
        if (plots.IsEmpty) return null;
        var plot = s.Plot!.Value;
        // The fixed-size array has one entrance per plot. Unloaded houses have a zero entrance.
        Span<Vector3> entrances = stackalloc Vector3[plots.Length];
        for (var i = 0; i < entrances.Length; i++) entrances[i] = plots[i].EntrancePosition;
        houseDoors ??= WithEvent(HouseEnterWarp);
        IGameObject? best = null;
        var nearest = float.MaxValue;
        foreach (var obj in Services.Objects)
        {
            if (obj.ObjectKind != ObjectKind.EventObj || !obj.IsTargetable || !houseDoors.Contains(obj.BaseId)) continue;
            var pos = obj.Position;
            if (!EstateApproach.IsPlotDoor(entrances, plot, pos)) continue;
            var distance = Vector3.DistanceSquared(entrances[plot], pos);
            if (distance >= nearest) continue;
            best = obj;
            nearest = distance;
        }
        return best;
    }

    /// <summary>The loaded ward's plots; empty when the saved plot's own entrance isn't known.</summary>
    private static Span<OutdoorPlotLayoutData> Plots(SavedPlace s)
    {
        if (s.Plot is not { } plot || plot < 0) return default;
        var world = LayoutWorld.Instance();
        var layout = world == null ? null : world->ActiveLayout;
        if (layout == null || layout->InitState != 7 || layout->TerritoryTypeId != s.District ||
            layout->HousingLayoutDataUpdatePending || layout->OutdoorAreaData == null) return default;
        var plots = layout->OutdoorAreaData->Plots;
        return plot >= plots.Length || (Vector3)plots[plot].EntrancePosition == Vector3.Zero ? default : plots;
    }

    /// <summary>Every EObj whose event is this one (a house's door is the warp into the estate hall).</summary>
    private static HashSet<uint> WithEvent(uint data)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.EObj>().Where(r => r.Data.RowId == data).Select(r => r.RowId).ToHashSet();

    /// <summary>Every EObj with the same event as this one.</summary>
    private static HashSet<uint> SameEvent(uint eobj)
    {
        var data = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.EObj>().GetRowOrDefault(eobj)?.Data.RowId ?? 0;
        return data == 0 ? new HashSet<uint> { eobj } : WithEvent(data);
    }

    /// <summary>"Go to your apartment", outside and in the lobby, in the client language.</summary>
    public static string[] ApartmentEntry()
    {
        var labels = new List<string>();
        try
        {
            var sheet = Services.Data.GetExcelSheet<Lumina.Excel.RawRow>(name: ApartmentMenuSheet);
            foreach (var r in ApartmentMenuRows)
                if (sheet.GetRowOrDefault((uint)r) is { } row && row.ReadStringColumn(1).ExtractText().Trim() is { Length: > 0 } text && !labels.Contains(text))
                    labels.Add(text);
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "Couldn't read the apartment entrance menu text");
        }
        return labels.ToArray();
    }

    /// <summary>
    /// The innkeeper's menu entry for the room ("Retire to an inn room."), from the innkeeper's own texts in the client
    /// language (<see cref="InnTexts.RoomEntry"/>); null when they can't be read.
    /// </summary>
    public static string? InnRoomEntry(GameCatalog.Inn inn)
    {
        if (InnEntries.TryGetValue(inn.NpcId, out var known)) return known;
        string? entry = null;
        try
        {
            var logic = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Warp>().GetRowOrDefault(inn.Warp)?.WarpLogic.ValueNullable?.WarpName.ExtractText() ?? "";
            if (logic.Length > 0)
            {
                var sheet = Services.Data.GetExcelSheet<Lumina.Excel.RawRow>(name: "warp/" + logic);
                entry = InnTexts.RoomEntry(sheet.Select(r => (r.ReadStringColumn(0).ExtractText(), r.ReadStringColumn(1).ExtractText())).ToList());
            }
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "Couldn't read an innkeeper's texts");
        }
        InnEntries[inn.NpcId] = entry;
        return entry;
    }

    /// <summary>"Enter the estate hall?" (a house's door).</summary>
    public static bool IsHouseQuestion(string text) => HouseQuestion.Value.Length > 0 && Squash(text).Contains(HouseQuestion.Value, StringComparison.Ordinal);

    /// <summary>"Enter your room?" (the apartment entrance).</summary>
    public static bool IsApartmentQuestion(string text) => ApartmentQuestion.Value.Length > 0 && Squash(text).Contains(ApartmentQuestion.Value, StringComparison.Ordinal);

    /// <summary>Why a trip stops when the Yes/No window's button isn't where it should be.</summary>
    public static string UnclickableReason => L("The game's Yes/No window isn't as Provenance expects (the game may have been updated), so it wasn't clicked.");

    /// <summary>What a Yes/No that's up came to.</summary>
    public enum Answer { NoQuestion, Yes, Declined, NotOurs, Unclickable, Held }

    /// <summary>
    /// Only answers a question from the trip's own click. Yes requires the matching text from the game.
    /// The text itself is never logged (it can name a player).
    /// </summary>
    public static Answer AnswerQuestion(Func<string, bool> ours, bool fromOurClick)
    {
        var yesno = Interact.Ready("SelectYesno");
        if (yesno == null) return Answer.NoQuestion;
        if (!fromOurClick) return Answer.NotOurs;
        string text;
        try { text = new AddonMaster.SelectYesno((nint)yesno).Text ?? ""; }
        catch (Exception) { text = ""; }
        if (ours(text))
        {
            if (Questions.YesHeld()) return Answer.Held;
            // A Yes button the game moved isn't clicked: the trip stops with the reason.
            return Interact.Yes(yesno) ? Answer.Yes : Answer.Unclickable;
        }
        // A No to the game's ticket question pays gil and teleports: never the trip's to give.
        if (Teleporter.IsTicketQuestion(yesno->Id, text)) return Answer.NotOurs;
        if (!Interact.No(yesno)) return Answer.Unclickable;
        DebugLog.Write("travel", "[!] a question that isn't on the list was declined");
        return Answer.Declined;
    }

    /// <summary>Picks the menu entry that reads exactly like one of these game texts (ignoring case and the spaces around it).</summary>
    public static bool ChooseExactly(IEnumerable<string> texts)
    {
        var menu = Interact.Menu();
        if (menu == null) return false;
        foreach (var label in texts.Select(t => t.Trim()).Where(t => t.Length > 0))
        foreach (var (text, select) in menu)
            if (string.Equals(text.Trim(), label, StringComparison.CurrentCultureIgnoreCase)) { select(); return true; }
        return false;
    }
}
