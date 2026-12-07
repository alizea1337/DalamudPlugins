using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Ocean.Data;
using Provenance.Modules.Ocean.Logic;
using Provenance.Modules.Ocean.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Ocean.UI;

internal sealed class OceanPage(CoreContext core, OceanRun run) : Page(core), ICompactView
{
    private static string[] Families => [L("Indigo route"), L("Ruby route")];
    private string? startProblem;
    private bool showAchievements;
    private DateTime watchUntil, readAfter;
    private ulong lastCharacter;
    private IReadOnlyList<VoyageAchievement> achievements = [];
    public override string Title => L("Ocean Fishing");
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Ship;
    public override (Vector4 Color, bool Pulse)? Live => run.Active ? (Palette.Accent, true) : null;
    public override (string Text, Vector4 Color)? Status
        => run.Status.Length == 0 ? null : (run.Status, run.Problem ? Palette.Warn : Palette.TextMuted);

    public override IEnumerable<FooterAction> Actions
    {
        get
        {
            if (run.Active)
                yield return new(L("Stop"), Ui.Kind.Danger, FontAwesomeIcon.Stop,
                    () => Services.Framework.RunOnFrameworkThread(() => run.Stop()),
                    Tooltip: L("Stops Provenance. You can finish the voyage yourself."));
            else
                yield return new(L("Start voyage"), Ui.Kind.Primary, FontAwesomeIcon.Play,
                    () => Services.Framework.RunOnFrameworkThread(() =>
                    {
                        startProblem = run.Start();
                        if (startProblem != null) Services.Chat.PrintError("[Provenance] " + startProblem);
                    }), Enabled: !Context.Activities.AnyActive && Plans.Catalog != null,
                    Tooltip: Context.Activities.AnyActive ? L("Stop the current expedition first.")
                        : Plans.Catalog == null ? L("Wait for the sailing schedule to load.") : L("Register for one voyage, or fish on the voyage you are already on."));
        }
    }

    public override void Draw()
    {
        var s = Ui.S;
        var width = MathF.Min(ImGui.GetContentRegionAvail().X, 760 * s);
        Ui.Heading(L("Ocean Fishing"), L("Registers for a voyage on the Endeavor and fishes all three stops, for the best score, your voyage missions or the Fish Guide."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        if (!Ui.Collecting)
        {
            OtherPluginsNotice.Draw(Context, width);
            if (startProblem != null && !run.Active)
            {
                Ui.Icon(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, small: true);
                ImGui.SameLine(0, 8 * s);
                Ui.Wrapped(L($"Can't start: {startProblem}"), Palette.Warn, width);
                ImGui.Dummy(new Vector2(0, 2 * s));
            }
            if (run.Status.Length > 0) DrawRun(width);
        }
        DrawRoute(width);
        if (Ui.Collecting) return;
        if (Plans.Catalog?.Part<OceanCatalog>() is not { Routes.Count: > 0 } catalog)
        {
            Ui.Wrapped(L("Reading the sailing schedule…"), Palette.TextMuted, width);
            return;
        }
        DrawSchedule(catalog, width);
        DrawAchievements(width);
    }

    // ------------------------------------------------------------------ under way

    private void DrawRun(float width)
    {
        var s = Ui.S;
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(run.Active ? L("Under way") : L("Last voyage"));
        Ui.Wrapped(run.Status, run.Problem ? Palette.Warn : Palette.Text);
        if (run.Detail.Length > 0) Ui.Wrapped(run.Detail, Palette.TextMuted);
        if (run.StopNumber > 0 && run.Route is { Stops.Count: > 0 } route)
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            DrawStops(route, run.StopNumber);
        }
        ImGui.Dummy(new Vector2(0, 4 * s));
        if (run.StopNumber > 0 || run.Points > 0) { Ui.Chip(L($"{run.Points:N0} points"), Palette.Accent, FontAwesomeIcon.Star); ImGui.SameLine(0, 6 * s); }
        if (run.Active && run.ForGuide) { Ui.Chip(L("Fish Guide voyage"), Palette.SupplyColor(Core.Logic.Planning.Supply.Fish), FontAwesomeIcon.BookOpen); ImGui.SameLine(0, 6 * s); }
        ImGui.NewLine();
        if (run.Rewards.Length > 0) Ui.Wrapped(run.Rewards, Palette.Text);
        if (run.MissionLines.Count > 0)
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            using (Ui.F.Strong.Push()) Ui.Text(L("Voyage missions"));
            foreach (var mission in run.MissionLines)
            {
                Ui.Icon(FontAwesomeIcon.Fish, Palette.SupplyColor(Core.Logic.Planning.Supply.Fish), small: true);
                ImGui.SameLine(0, 8 * s);
                Ui.Wrapped(mission, Palette.TextMuted);
            }
        }
        Ui.EndCard();
    }

    /// <summary>The voyage's three stops in a row: done ones ticked, the current one in the accent, the rest quiet.</summary>
    private static void DrawStops(OceanRoute route, int current)
    {
        var s = Ui.S;
        var dl = ImGui.GetWindowDrawList();
        var inner = Ui.CardInnerWidth;
        var gap = 8 * s;
        var count = route.Stops.Count;
        var w = (inner - gap * (count - 1)) / count;
        var h = 46 * s;
        var origin = ImGui.GetCursorScreenPos();
        for (var i = 0; i < count; i++)
        {
            var stop = route.Stops[i];
            var at = origin + new Vector2(i * (w + gap), 0);
            var done = i + 1 < current;
            var now = i + 1 == current;
            var tint = now ? Palette.WithAlpha(Palette.Accent, 0.14f) : Palette.Raised;
            dl.AddRectFilled(at, at + new Vector2(w, h), Palette.U32(tint), 12 * s);
            var c = at + new Vector2(20 * s, h / 2);
            dl.AddCircleFilled(c, 11 * s, Palette.U32(done ? Palette.WithAlpha(Palette.Good, 0.2f) : now ? Palette.Accent : Palette.RaisedHover));
            using (Ui.F.IconSmall.Push())
            {
                var glyph = done ? FontAwesomeIcon.Check.ToIconString() : null;
                if (glyph != null)
                {
                    var gs = ImGui.CalcTextSize(glyph);
                    dl.AddText(c - gs / 2, Palette.U32(Palette.Good), glyph);
                }
            }
            if (!done)
                using (Ui.F.Strong.Push())
                {
                    var n = (i + 1).ToString();
                    var ns = ImGui.CalcTextSize(n);
                    dl.AddText(c - ns / 2, Palette.U32(now ? Palette.OnAccent : Palette.TextMuted), n);
                }
            var tx = at.X + 38 * s;
            var room = w - 38 * s - 10 * s;
            var lh = ImGui.GetTextLineHeight();
            using (Ui.F.Strong.Push())
                dl.AddText(new Vector2(tx, at.Y + h / 2 - lh), Palette.U32(now || done ? Palette.Text : Palette.TextMuted), Ui.Fit(stop.Name, room));
            using (Ui.F.Small.Push())
                dl.AddText(new Vector2(tx, at.Y + h / 2 + 1 * s), Palette.U32(Palette.TextMuted), TimeWord(stop.TimeOfDay));
        }
        ImGui.Dummy(new Vector2(inner, h));
    }

    private static string TimeWordLower(VoyageTime time) => time switch
    {
        VoyageTime.Day => L("day"),
        VoyageTime.Sunset => L("sunset"),
        VoyageTime.Night => L("night"),
        _ => L("time unknown"),
    };

    private static string TimeWord(VoyageTime time) => time switch
    {
        VoyageTime.Day => L("Day"),
        VoyageTime.Sunset => L("Sunset"),
        VoyageTime.Night => L("Night"),
        _ => L("Time unknown"),
    };

    private static FontAwesomeIcon TimeIcon(VoyageTime time) => time switch
    {
        VoyageTime.Day => FontAwesomeIcon.Sun,
        VoyageTime.Sunset => FontAwesomeIcon.CloudSun,
        VoyageTime.Night => FontAwesomeIcon.Moon,
        _ => FontAwesomeIcon.Clock,
    };

    // ------------------------------------------------------------------ route

    private void DrawRoute(float width)
    {
        var s = Ui.S;
        Ui.BeginCard(width: width);
        using (Ui.Setting(L("Route"), string.Join(", ", Families)))
        {
            using (Ui.F.Strong.Push()) Ui.Text(L("Route"));
            var family = Config.Ocean.RubyRoute ? 1 : 0;
            ImGui.BeginDisabled(run.Active);
            if (Ui.Segmented("##oceanroute", Families, ref family, 320 * s))
            {
                Config.Ocean.RubyRoute = family == 1;
                Config.Save();
            }
            ImGui.EndDisabled();
            Ui.Wrapped(Config.Ocean.RubyRoute ? L("The Ruby route sails from Limsa Lominsa towards the Far East: Kugane, the Ruby Sea and One River.")
                : L("The Indigo route sails the waters of La Noscea and beyond: Galadion Bay, the Rhotano Sea, the Bloodbrine and more."), Palette.TextMuted);
            // Players may use AutoHook's own voyages otherwise: say why it goes off for Provenance's.
            if (OtherPlugins.State.AutoHook)
                Ui.Wrapped(L("AutoHook is paused during the voyage, as Provenance does the fishing, and switched back on afterwards."), Palette.TextMuted);
        }
        ImGui.Dummy(new Vector2(0, 6 * s));
        using (Ui.F.Strong.Push()) Ui.Text(L("Options"));
        var focus = Config.Ocean.FocusVoyageMissions;
        if (Ui.Checkbox(L("Focus on voyage missions"), ref focus,
                L("Favour catches for your unfinished voyage missions. Otherwise fish for the highest voyage score.")))
        {
            Config.Ocean.FocusVoyageMissions = focus;
            Config.Save();
        }
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ schedule

    /// <summary>The next three sailings: when registration opens (or how long it stays open), and the route's stops.</summary>
    private void DrawSchedule(OceanCatalog catalog, float width)
    {
        var s = Ui.S;
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(L("Sailing schedule"));
        ImGui.Dummy(new Vector2(0, 2 * s));
        var now = DateTimeOffset.UtcNow;
        var dl = ImGui.GetWindowDrawList();
        var inner = Ui.CardInnerWidth;
        var first = true;
        foreach (var sailing in catalog.Sailings(now, 3))
        {
            if (!first)
            {
                var ly = ImGui.GetCursorScreenPos().Y;
                dl.AddLine(new Vector2(ImGui.GetCursorScreenPos().X, ly), new Vector2(ImGui.GetCursorScreenPos().X + inner, ly), Palette.U32(Palette.Line), 1 * s);
                ImGui.Dummy(new Vector2(0, 8 * s));
            }
            first = false;
            var route = Config.Ocean.RubyRoute ? sailing.Ruby : sailing.Indigo;
            var open = sailing.Opens <= now;
            var closes = sailing.Opens.AddMinutes(15);
            var row = ImGui.GetCursorScreenPos();
            using (Ui.F.Strong.Push())
                dl.AddText(row, Palette.U32(Palette.Text), sailing.Opens.ToLocalTime().ToString("ddd HH:mm", Provenance.Core.Logic.Text.Loc.Culture));
            using (Ui.F.Small.Push())
                dl.AddText(row + new Vector2(0, ImGui.GetTextLineHeight() + 6 * s), Palette.U32(Palette.TextMuted), Ui.Fit(route.Name, 150 * s));
            var chip = open ? L($"Registration open, {CompactText.Span(closes - now)} left") : L($"Opens in {CompactText.Span(sailing.Opens - now)}");
            var cw = Ui.ChipWidth(chip, open ? FontAwesomeIcon.DoorOpen : FontAwesomeIcon.Clock);
            ImGui.SetCursorScreenPos(new Vector2(row.X + inner - cw, row.Y));
            Ui.Chip(chip, open ? Palette.Accent : Palette.TextMuted, open ? FontAwesomeIcon.DoorOpen : FontAwesomeIcon.Clock);
            // The stops, in order, each with its time of day.
            var x = row.X + 160 * s;
            var y = row.Y + 26 * s;
            for (var i = 0; i < route.Stops.Count; i++)
            {
                var stop = route.Stops[i];
                var label = stop.Name;
                var w = Ui.ChipWidth(label, TimeIcon(stop.TimeOfDay));
                if (x + w > row.X + inner) { x = row.X + 160 * s; y += 24 * s; }
                ImGui.SetCursorScreenPos(new Vector2(x, y));
                Ui.Chip(label, Palette.SupplyColor(Core.Logic.Planning.Supply.Fish), TimeIcon(stop.TimeOfDay));
                if (ImGui.IsItemHovered()) Ui.ShowTooltip(L($"Stop {i + 1}: {stop.Name}, {TimeWordLower(stop.TimeOfDay)}"));
                x += w + 6 * s;
            }
            ImGui.SetCursorScreenPos(new Vector2(row.X, y + 28 * s));
            ImGui.Dummy(new Vector2(inner, 0));
        }
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ achievements

    private void DrawAchievements(float width)
    {
        var s = Ui.S;
        Ui.BeginCard(width: width);
        var head = ImGui.GetCursorScreenPos();
        using (Ui.F.Strong.Push()) Ui.Text(L("Voyage achievements"));
        var label = showAchievements ? L("Hide") : L("Show");
        var lw = Ui.LinkButtonSize(label, showAchievements ? FontAwesomeIcon.AngleUp : FontAwesomeIcon.AngleDown).X;
        var after = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(new Vector2(head.X + Ui.CardInnerWidth - lw, head.Y - 2 * s));
        if (Ui.LinkButton(label, Palette.Accent, showAchievements ? FontAwesomeIcon.AngleUp : FontAwesomeIcon.AngleDown, id: "##oceanach"))
            showAchievements = !showAchievements;
        ImGui.SetCursorScreenPos(after);
        if (!showAchievements)
        {
            Ui.Wrapped(L("The titles and mounts the Endeavor's voyages award, and which you have earned."), Palette.TextMuted);
            Ui.EndCard();
            return;
        }
        watchUntil = DateTime.UtcNow.AddSeconds(1);
        if (achievements.Count == 0) { Ui.Wrapped(L("Reading the voyage achievements…"), Palette.TextMuted); Ui.EndCard(); return; }
        if (achievements[0].Complete == null) Ui.Wrapped(L("Open Achievements in the game once to see which you have earned."), Palette.TextMuted);
        else
        {
            var earned = achievements.Count(a => a.Complete == true);
            Ui.Text(L($"{earned} of {achievements.Count} earned"));
            Ui.Bar("##oceanachbar", (float)earned / achievements.Count, Palette.Accent, Ui.CardInnerWidth);
        }
        ImGui.Dummy(new Vector2(0, 4 * s));
        foreach (var entry in achievements)
        {
            var (icon, color) = entry.Complete switch
            {
                true => (FontAwesomeIcon.CheckCircle, Palette.Good),
                false => (FontAwesomeIcon.Circle, Palette.TextMuted),
                null => (FontAwesomeIcon.QuestionCircle, Palette.TextMuted),
            };
            Ui.Icon(icon, color, small: true);
            ImGui.SameLine(0, 10 * s);
            using (Ui.Group())
            {
                using (Ui.F.Strong.Push()) Ui.Text(entry.Name, entry.Complete == true ? Palette.Text : Palette.TextMuted);
                Ui.Wrapped(entry.Reward.Length == 0 ? entry.Requirement : L($"{entry.Requirement} Reward: {entry.Reward}."), Palette.TextMuted);
            }
            ImGui.Dummy(new Vector2(0, 2 * s));
        }
        Ui.EndCard();
    }

    public void ObserveAchievements()
    {
        var who = Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
        if (who != lastCharacter) { lastCharacter = who; achievements = []; readAfter = default; }
        var now = DateTime.UtcNow;
        if (who == 0 || !showAchievements || now >= watchUntil || now < readAfter) return;
        achievements = VoyageAchievements.Read();
        readAfter = now.AddSeconds(5);
    }

    // ------------------------------------------------------------------ compact card

    CompactClaim ICompactView.Claim => new(run.Active, false, OceanRun.Key, false);
    CompactState ICompactView.State => new(run.Problem ? Palette.Warn : Palette.Accent, L("Ocean Fishing"), run.Status,
        run.StopNumber == 0 ? null : run.StopNumber / 3f, run.StopNumber == 0 ? "" : L($"Stop {run.StopNumber} of 3, {run.Points:N0} points"));
    IReadOnlyList<FooterAction> ICompactView.Actions => Actions.ToArray();

    /// <summary>The stop fished now, the stops after it, and the run's log.</summary>
    CompactDetails ICompactView.Details
    {
        get
        {
            if (!run.Active) return CompactDetails.Empty with { Glyph = Icon };
            var log = CompactText.Latest(run.Lines, newestFirst: false, 4, l => new CompactLine(l.At, l.Text, l.Problem));
            CompactNow? current = null;
            IReadOnlyList<CompactStep> next = [];
            if (run.Route is { } route && run.StopNumber is > 0 and var n && n <= route.Stops.Count)
            {
                var stop = route.Stops[n - 1];
                current = new(stop.Name, run.Status);
                next = route.Stops.Skip(n).Select((st, i) => new CompactStep(st.Name, L($"Stop {n + i + 1}, {TimeWordLower(st.TimeOfDay)}"))).ToArray();
            }
            return new(Icon, current, next, log, "");
        }
    }
}
