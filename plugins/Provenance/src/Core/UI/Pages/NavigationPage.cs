using System;
using System.Diagnostics;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Game.Nav;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Planning;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI.Pages;

/// <summary>
/// Everything for Provenance's navigation: "Show the path and map", the camera setting, how hard map building may work, the
/// saved maps, and this zone's map.
/// </summary>
internal sealed class NavigationPage : Page
{
    private static string[] Speeds => new[] { L("Gentle"), L("Normal"), L("Fast") };

    private readonly Stopwatch sinceSize = new();
    private (int Zones, long Bytes) saved;
    /// <summary>"Clear saved maps" was clicked once: it asks before it deletes, until this time.</summary>
    private DateTime confirmUntil;
    private DateTime clearedAt;
    /// <summary>The last clearing, once done: false when some saved maps couldn't be deleted.</summary>
    private Task<bool>? clearTask;
    /// <summary>When the last clear finished (its message shows for a few seconds from then, however long it took).</summary>
    private DateTime clearDoneAt = DateTime.MinValue;

    public NavigationPage(CoreContext core) : base(core) { }

    private NavMaps Maps => Context.Maps;

    public override string Title => L("Navigation");
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Map;
    public override (string Text, Vector4 Color)? Status => (L("Changes are saved as you make them"), Palette.TextFaint);

    /// <summary>A pulsing dot in the sidebar while this zone is being mapped.</summary>
    public override (Vector4 Color, bool Pulse)? Live
        => Maps.Progress.Phase is MapPhase.Reading or MapPhase.Building ? (Palette.Accent, true) : null;

    public override void Draw()
    {
        var s = Ui.S;
        var w = MathF.Min(Ui.RemainingWidth(), 720 * s);
        Ui.Heading(L("Navigation"), L("Provenance maps every zone you enter, in the background, keeps the maps for next time, and moves your character on its trips. A trip it can't make stops with the reason."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        DrawMovement(w);
        DrawZone(w);
        DrawBuilding(w);
    }

    private void DrawMovement(float w)
    {
        var s = Ui.S;
        var nav = Config.Navigation;
        Ui.BeginCard(width: w);
        // The navigator looks for the movement hooks on its first frame after loading (OwnNavigator.Tick); not found, the page says so.
        if (Context.Mover.MoveFailure != null)
        {
            Ui.Wrapped(L("Right now Provenance can't move your character: the game's movement wasn't found (the game may have been updated), so runs that move don't start and trips stop at once. Wait for a Provenance update."), Palette.Danger);
            ImGui.Dummy(new Vector2(0, 4 * s));
        }
        var show = nav.ShowPathAndMap;
        if (Ui.Checkbox(L("Show the path and map"), ref show,
                L("Draws the path of the trip under way, and the mapped ground round your character, into the game world. For checking the map; nothing else changes.")))
        {
            nav.ShowPathAndMap = show;
            Config.Save();
        }
        using (var drawn = Ui.Reveal(nav.ShowPathAndMap, Ui.Last))
        {
            if (drawn)
            {
                ImGui.Dummy(new Vector2(0, 2 * s));
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * s);
                var ground = nav.ShowMapGround;
                if (Ui.Checkbox(L("Also draw the mapped ground"), ref ground,
                        L("The ground Provenance can walk on round your character, as faint shapes. Off: only the path is drawn.")))
                {
                    nav.ShowMapGround = ground;
                    Config.Save();
                }
            }
        }
        ImGui.Dummy(new Vector2(0, 2 * s));
        var camera = nav.TurnCamera;
        if (Ui.Checkbox(L("Turn the camera the way the character is going"), ref camera,
                L("While Provenance moves your character, the camera turns slowly round behind it, unless you turn it yourself. Off, the camera is left alone.")))
        {
            nav.TurnCamera = camera;
            Config.Save();
        }
        ImGui.Dummy(new Vector2(0, 8 * s));
        var ticketHint = L("When the game asks whether to spend an Aetheryte Ticket on a teleport. Ask me: the trip waits for your answer.");
        using (Ui.Setting(L("Aetheryte Tickets"), L("Ask me, Use a ticket, Pay gil. ") + ticketHint))
        {
            var pick = (int)nav.TicketUse;
            if (Ui.Segmented("##ticketuse", TicketChoices, ref pick, 360 * s))
            {
                nav.TicketUse = (TicketUse)pick;
                Config.Save();
            }
            ImGui.Dummy(new Vector2(0, 2 * s));
            Ui.Wrapped(Ui.Collecting ? ticketHint : nav.TicketUse switch
            {
                TicketUse.UseTicket => L("Provenance answers the game's ticket question with Yes and uses a ticket."),
                TicketUse.PayGil => L("Provenance answers the game's ticket question with No and pays gil."),
                _ => ticketHint,
            }, Palette.TextMuted);
        }
        ImGui.Dummy(new Vector2(0, 10 * s));
        var cityHint = L("Limsa Lominsa, Gridania or Ul'dah: when that city sells what a run needs to buy for gil, it buys there. A vendor the run visits anyway, or one where your character already is outside the three cities, comes first. Automatic: the nearest vendor.");
        using (Ui.Setting(L("Preferred city for shopping"), cityHint))
        {
            var pick = (int)nav.ShopCity;
            if (Ui.Segmented("##shopcity", ShopCityChoices, ref pick, 360 * s))
            {
                nav.ShopCity = (ShopCity)pick;
                Config.Save();
            }
            ImGui.Dummy(new Vector2(0, 2 * s));
            Ui.Wrapped(cityHint, Palette.TextMuted);
        }
        Ui.EndCard();
    }

    /// <summary>In the order of <see cref="ShopCity"/>; the names are the game's.</summary>
    private static string[] ShopCityChoices => [L("Automatic"), TownName(ShopCity.LimsaLominsa), TownName(ShopCity.Gridania), TownName(ShopCity.Uldah)];

    private static string TownName(ShopCity city)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Town>().GetRowOrDefault((uint)city)?.Name.ExtractText() ?? city.ToString();

    private static string[] TicketChoices => [L("Ask me"), L("Use a ticket"), L("Pay gil")];

    /// <summary>This zone's map: what it is doing, how far it has got, and the flight map.</summary>
    private void DrawZone(float w)
    {
        var s = Ui.S;
        Ui.BeginCard(width: w);
        using (Ui.Section(L("This zone's map"), L("Building, ready, not mapped, or no flight here: how far the map of the zone you're in has got.")))
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            // The search only reads the part's name: the state is the game's, not a setting.
            if (!Ui.Collecting) DrawState();
        }
        Ui.EndCard();
    }

    private void DrawState()
    {
        var s = Ui.S;
        var progress = Maps.Progress;
        var word = progress.State;
        var (colour, icon) = progress.Phase switch
        {
            MapPhase.Off => (Palette.TextMuted, FontAwesomeIcon.PowerOff),
            MapPhase.Waiting => (Palette.TextMuted, FontAwesomeIcon.HourglassHalf),
            MapPhase.Reading => (Palette.Accent, FontAwesomeIcon.HourglassHalf),
            MapPhase.Building => (Palette.Accent, FontAwesomeIcon.Map),
            MapPhase.Ready => (Palette.Accent, FontAwesomeIcon.Check),
            MapPhase.NotMapped => (Palette.TextMuted, FontAwesomeIcon.Ban),
            _ => (Palette.Danger, FontAwesomeIcon.ExclamationTriangle),
        };
        // The zone's name with its state beside it, the chip centred on the name's line.
        using (Ui.F.Strong.Push()) Ui.Text(ZoneName(Maps.Territory));
        var nameMin = ImGui.GetItemRectMin();
        var nameMax = ImGui.GetItemRectMax();
        ImGui.SetCursorScreenPos(new Vector2(nameMax.X + 10 * s, nameMin.Y + (nameMax.Y - nameMin.Y - 20 * s) / 2));
        Ui.Chip(word, colour, icon);
        ImGui.SetCursorScreenPos(new Vector2(nameMin.X, MathF.Max(nameMax.Y, ImGui.GetItemRectMax().Y) + 4 * s));
        ImGui.Dummy(Vector2.Zero);

        switch (progress.Phase)
        {
            case MapPhase.Off:
                Ui.Wrapped(L("Switch on Provenance's own navigation above to map the zones you visit."), Palette.TextMuted);
                break;
            case MapPhase.Waiting:
                Ui.Wrapped(L("The map is started once the zone has finished loading."), Palette.TextMuted);
                break;
            case MapPhase.NotMapped:
                Ui.Wrapped(L("There's nothing to walk on here, or it's a kind of place Provenance's navigation doesn't cover."), Palette.TextMuted);
                break;
            case MapPhase.Failed:
                Ui.Wrapped(L("Something went wrong reading or mapping this zone. A bug report (Settings › General) carries what happened."), Palette.TextMuted);
                break;
            default:
                DrawProgress(progress);
                break;
        }
    }

    private void DrawProgress(MapProgress progress)
    {
        var s = Ui.S;
        ImGui.Dummy(new Vector2(0, 4 * s));
        var inner = Ui.CardInnerWidth;
        var percent = $"{progress.Percent}%";
        var percentW = ImGui.CalcTextSize(percent).X;
        var barTop = ImGui.GetCursorScreenPos();
        Ui.Bar("##mapbar", progress.Percent / 100f, Palette.Accent, inner - percentW - 12 * s);
        ImGui.SetCursorScreenPos(new Vector2(barTop.X + inner - percentW, barTop.Y + (6 * s - ImGui.GetTextLineHeight()) / 2));
        Ui.Text(percent, progress.Phase == MapPhase.Ready ? Palette.Accent : Palette.Text);
        ImGui.SetCursorScreenPos(new Vector2(barTop.X, MathF.Max(barTop.Y + 6 * s, ImGui.GetItemRectMax().Y) + 8 * s));

        var counts = Maps.Counts;
        var ground = progress.Phase == MapPhase.Reading
            ? L("Reading what the zone holds and its collision files.")
            : L($"{progress.TilesDone:N0} of {progress.TilesTotal:N0} parts of the ground mapped, the ones round you first.");
        Ui.Wrapped(ground);
        var flight = progress.Flight switch
        {
            FlightState.NotHere => L("No flight map: nobody flies in this zone."),
            FlightState.Waiting => L("The flight map is made once the ground round you is mapped."),
            FlightState.Building => L("The flight map is being made."),
            FlightState.Ready => counts.FlightLoaded ? L("Flight map ready, from the saved map.") : L("Flight map ready."),
            _ => L("The flight map couldn't be made. A bug report carries why."),
        };
        Ui.Wrapped(flight, progress.Flight == FlightState.Failed ? Palette.Warn : Palette.TextMuted);
        if (counts.Built + counts.Loaded > 0)
        {
            var parts = counts.Problems + counts.Failed > 0
                ? L($"{counts.Loaded:N0} taken from the saved map, {counts.Built:N0} mapped now, {counts.Problems + counts.Failed:N0} to try again next time.")
                : L($"{counts.Loaded:N0} taken from the saved map, {counts.Built:N0} mapped now.");
            using (Ui.F.Small.Push()) Ui.Wrapped(parts, Palette.TextMuted);
        }
    }

    /// <summary>How hard map building works, and the saved maps.</summary>
    private void DrawBuilding(float w)
    {
        var s = Ui.S;
        var nav = Config.Navigation;
        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(L("Map building"));
        ImGui.Dummy(new Vector2(0, 2 * s));
        var speedHint = L("How much of your PC map building may use while you play. The game always comes first.");
        using (Ui.Setting(L("Map building speed"), L("Gentle, Normal, Fast. ") + speedHint))
        {
            var pick = (int)nav.BuildSpeed;
            if (Ui.Segmented("##mapspeed", Speeds, ref pick, 360 * s))
            {
                nav.BuildSpeed = (MapBuildSpeed)pick;
                Config.Save();
            }
            ImGui.Dummy(new Vector2(0, 2 * s));
            Ui.Wrapped(Ui.Collecting ? speedHint : SpeedWords(nav.BuildSpeed), Palette.TextMuted);
        }
        ImGui.Dummy(new Vector2(0, 10 * s));
        DrawSaved();
        Ui.EndCard();
    }

    private static string SpeedWords(MapBuildSpeed speed)
    {
        var plan = CpuCores.Plan(speed);
        var cores = CpuCores.Physical;
        var threads = plan.Workers == 1 ? L("1 thread") : L($"{plan.Workers} threads");
        return speed switch
        {
            MapBuildSpeed.Gentle => plan.EfficiencyCoresOnly
                ? L($"{threads} at the lowest priority, kept on your processor's efficiency cores so the game has the fast ones to itself. A big zone takes a few minutes.")
                : L($"{threads} at the lowest priority (your PC has {cores} cores). A big zone takes a few minutes."),
            MapBuildSpeed.Fast => L($"{threads} at low priority (your PC has {cores} cores): the quickest maps, and the busiest PC while a new zone is mapped."),
            _ => L($"{threads} at low priority (your PC has {cores} cores). Recommended."),
        };
    }

    /// <summary>How much is saved, and "Clear saved maps" (asks first: every zone is then mapped again).</summary>
    private void DrawSaved()
    {
        var s = Ui.S;
        var hint = L("Maps are kept for each zone and only the parts a game patch changed are made again. Clearing them maps every zone afresh when you next enter it.");
        using (Ui.Section(L("Saved maps"), hint))
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            if (!Ui.Collecting && (!sinceSize.IsRunning || sinceSize.ElapsedMilliseconds > 5000))
            {
                saved = Maps.SavedSize();
                sinceSize.Restart();
            }
            var size = saved.Zones == 0 ? L("No maps saved yet.")
                : saved.Zones == 1 ? L($"{saved.Zones:N0} zone saved, {Megabytes(saved.Bytes)}.") : L($"{saved.Zones:N0} zones saved, {Megabytes(saved.Bytes)}.");
            var now = DateTime.UtcNow;
            var clearing = !Ui.Collecting && Maps.Clearing;
            if (now < confirmUntil && !Ui.Collecting)
            {
                Ui.Text(L("Delete every saved map?"), Palette.Warn);
                if (Ui.Button(L("Clear them"), Ui.Kind.Danger, FontAwesomeIcon.TrashAlt, id: "##clearmapsyes"))
                {
                    confirmUntil = DateTime.MinValue;
                    clearedAt = now;
                    clearTask = Maps.ClearSaved();
                    sinceSize.Reset();
                }
                ImGui.SameLine(0, 8 * s);
                if (Ui.Button(L("Keep them"), Ui.Kind.Ghost, id: "##clearmapsno")) confirmUntil = DateTime.MinValue;
            }
            else
            {
                if (Ui.Button(L("Clear saved maps"), Ui.Kind.Secondary, FontAwesomeIcon.TrashAlt, enabled: !clearing && saved.Zones > 0, id: "##clearmaps",
                        tooltip: saved.Zones > 0 ? null : L("Nothing is saved yet."))
                    && !Ui.Collecting)
                    confirmUntil = now.AddSeconds(8);
                ImGui.SameLine(0, 12 * s);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (34 * s - ImGui.GetTextLineHeight()) / 2);
                if (clearTask is { IsCompleted: true } && clearDoneAt < clearedAt) clearDoneAt = now;
                var cleared = clearDoneAt >= clearedAt && now - clearDoneAt < TimeSpan.FromSeconds(6);
                var failed = clearTask is { IsCompletedSuccessfully: true, Result: false };
                if (clearing) Ui.Text(L("Clearing…"), Palette.TextMuted);
                else if (cleared && failed) Ui.Text(L("Some saved maps couldn't be deleted (in use?). Try again later."), Palette.Warn);
                else Ui.Text(cleared ? L("Cleared. This zone is being mapped again.") : size, cleared ? Palette.Accent : Palette.TextMuted);
            }
        }
    }

    private static string Megabytes(long bytes)
        => bytes < 1024 * 1024 ? L($"{Math.Max(1, bytes / 1024):N0} KB") : L($"{bytes / (1024.0 * 1024.0):0.0} MB");

    private static string ZoneName(uint territory)
    {
        if (territory == 0) return L("No zone yet");
        var name = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory)?.PlaceName.ValueNullable?.Name.ExtractText();
        return string.IsNullOrEmpty(name) ? L($"Zone {territory}") : name;
    }
}
