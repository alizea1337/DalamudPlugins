using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Game;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.UI;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Ocean.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Ocean.UI;

/// <summary>The Statistics card: the period's figures, points by route and the last ten voyages against the average.</summary>
internal sealed partial class OceanPage
{
    private static readonly int[] PeriodDays = [7, 30, 0];
    private static string[] Periods => [L("7 days"), L("30 days"), L("All")];
    private int period = 2;
    private DateTime clearArmedUntil;
    private bool clearFailed;
    private (IReadOnlyList<VoyageRecord> Records, int Period, long Minute, VoyageSummary Summary, IReadOnlyList<VoyageComparison> Recent)? stats;

    private void DrawStatistics(OceanCatalog catalog, float width)
    {
        var s = Ui.S;
        Ui.BeginCard(width: width);
        var records = voyages.Records;
        DrawStatisticsHead(records.Count > 0);
        DrawTrouble();
        if (records.Count == 0)
        {
            if (voyages.Trouble != VoyageTrouble.Unreadable)
                Ui.Wrapped(L("No voyages recorded yet. Every voyage you finish is added here, whether Provenance fished it or you did."), Palette.TextMuted);
            Ui.EndCard();
            return;
        }

        var (summary, recent) = Stats(records);
        if (summary.Voyages == 0)
            Ui.Wrapped(PeriodDays[period] == 7 ? L("No voyages finished in the last 7 days.") : L("No voyages finished in the last 30 days."), Palette.TextMuted);
        else
        {
            ImGui.Dummy(new Vector2(0, 2 * s));
            Ui.StatRow(
                (summary.Voyages.ToString("N0", Culture), summary.Voyages == 1 ? L("Voyage") : L("Voyages"), null),
                (Number(summary.AveragePoints), L("Average points"), null),
                (summary.BestPoints is { } best ? best.ToString("N0", Culture) : "–", L("Best points"), null),
                (Number(summary.CatchesPerVoyage), L("Fish per voyage"), null),
                (summary.SpectralRate is { } rate ? rate.ToString("P0", Culture) : "–", L("Stops with a spectral current"), null));
            ImGui.Dummy(new Vector2(0, 6 * s));
            DrawRoutes(catalog, summary);
            ImGui.Dummy(new Vector2(0, 6 * s));
            DrawRecent(catalog, summary, recent);
        }
        ImGui.Dummy(new Vector2(0, 4 * s));
        DrawClear();
        Ui.EndCard();
    }

    /// <summary>
    /// The title, with the period control on its right when both fit the card's width (measured, so long German labels
    /// or a narrow card never overlap the title), else on its own row below it.
    /// </summary>
    private void DrawStatisticsHead(bool withPeriod)
    {
        var s = Ui.S;
        var title = L("Voyage statistics");
        var head = ImGui.GetCursorScreenPos();
        float titleW, titleH;
        using (Ui.F.Strong.Push())
        {
            titleW = ImGui.CalcTextSize(title).X;
            titleH = ImGui.GetTextLineHeight();
            Ui.Text(title);
        }
        if (!withPeriod) return;
        var after = ImGui.GetCursorScreenPos();
        var inner = Ui.CardInnerWidth;
        var asked = 232 * s;
        var segW = Ui.SegmentedWidth(Periods, asked);
        var segH = Ui.SegmentedHeight;
        if (titleW + 16 * s + segW <= inner)
        {
            // Centred on the title's line; the control is taller, so it reaches a little into the card's top padding.
            var top = head.Y + (titleH - segH) / 2;
            ImGui.SetCursorScreenPos(new Vector2(head.X + inner - segW, top));
            Ui.Segmented("##oceanstatsperiod", Periods, ref period, asked);
            ImGui.SetCursorScreenPos(new Vector2(after.X, MathF.Max(after.Y, top + segH + ImGui.GetStyle().ItemSpacing.Y)));
        }
        else
            Ui.Segmented("##oceanstatsperiod", Periods, ref period, MathF.Min(asked, inner - 8 * s));
    }

    /// <summary>A short warning when the voyage file couldn't be read or a voyage couldn't be saved.</summary>
    private void DrawTrouble()
    {
        switch (voyages.Trouble)
        {
            case VoyageTrouble.Unreadable:
                Ui.Wrapped(L("The voyage records couldn't be read. Check that no other program has the file open."), Palette.Warn);
                break;
            case VoyageTrouble.Unsaved:
                Ui.Wrapped(L("A finished voyage couldn't be saved. Check that no other program has the file open."), Palette.Warn);
                break;
        }
    }

    private (VoyageSummary Summary, IReadOnlyList<VoyageComparison> Recent) Stats(IReadOnlyList<VoyageRecord> records)
    {
        var now = GameState.ServerTime();
        // Worked out again when the records or the period change, and once a minute for the period's edge.
        if (stats is not { } cached || !ReferenceEquals(cached.Records, records) || cached.Period != period || cached.Minute != now / 60)
        {
            var days = PeriodDays[period];
            var summary = VoyageStats.Summarise(records, now, days);
            var recent = VoyageStats.Recent(VoyageStats.Within(records, now, days), summary.AveragePoints);
            stats = cached = (records, period, now / 60, summary, recent);
        }
        return (cached.Summary, cached.Recent);
    }

    private static string Number(double? value) => value is { } v ? v.ToString("N0", Culture) : "–";

    private static string RouteName(OceanCatalog catalog, uint id)
        => catalog.Route(id) is { Name.Length: > 0 } route ? route.Name : L("Unknown route");

    /// <summary>The route's stops' times of day, so variants of one route with the same name can be told apart.</summary>
    private static string RouteTimes(OceanCatalog catalog, uint id)
        => catalog.Route(id) is { } route ? string.Join(", ", route.Stops.Select((stop, i) => i == 0 ? TimeWord(stop.TimeOfDay) : TimeWordLower(stop.TimeOfDay))) : "";

    private void DrawRoutes(OceanCatalog catalog, VoyageSummary summary)
    {
        using (Ui.F.Strong.Push()) Ui.Text(L("Points by route"));
        foreach (var route in summary.Routes)
        {
            var count = route.Voyages == 1 ? L("1 voyage") : L($"{route.Voyages} voyages");
            var times = RouteTimes(catalog, route.Route);
            Ui.ListRow(RowLead.Of(FontAwesomeIcon.Route, Palette.SupplyColor(Core.Logic.Planning.Supply.Fish)), RouteName(catalog, route.Route),
                times.Length > 0 ? $"{times} · {count}" : count,
                value: route.AveragePoints is { } average ? L($"{average:N0} on average") : L("Points not read"),
                valueColor: route.AveragePoints != null ? Palette.Text : Palette.TextMuted);
        }
    }

    private void DrawRecent(OceanCatalog catalog, VoyageSummary summary, IReadOnlyList<VoyageComparison> recent)
    {
        using (Ui.F.Strong.Push()) Ui.Text(recent.Count == 1 ? L("Last voyage") : L($"Last {recent.Count} voyages"));
        if (summary.AveragePoints is { } average)
            Ui.Wrapped(L($"Each against the average of {average:N0} points for this period."), Palette.TextMuted);
        foreach (var row in recent)
        {
            var v = row.Voyage;
            var top = ImGui.GetCursorScreenPos();
            var details = new List<string> { DateTimeOffset.FromUnixTimeSeconds(v.At).ToLocalTime().ToString("ddd d MMM, HH:mm", Culture) };
            if (v.Caught is { } caught) details.Add(caught == 1 ? L("1 fish") : L($"{caught} fish"));
            if (v.CurrentCount is { } currents)
                details.Add(currents == 0 ? L("no spectral current") : currents == 1 ? L("1 spectral current") : L($"{currents} spectral currents"));
            if (v.Played is { } played) details.Add(played switch
            {
                VoyagePlayer.Provenance => L("fished by Provenance"),
                VoyagePlayer.Player => L("fished by you"),
                _ => L("fished by you and Provenance"),
            });
            Ui.ListRow(RowLead.Of(TimeIcon(v.Times.Count > 0 ? v.Times[^1] : VoyageTime.Unknown), Palette.SupplyColor(Core.Logic.Planning.Supply.Fish)),
                RouteName(catalog, v.Route), string.Join(" · ", details), Difference(row.Difference),
                value: v.Points is { } points ? L($"{points:N0} points") : L("Points not read"),
                valueColor: v.Points != null ? Palette.Text : Palette.TextMuted);
            if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(top, new Vector2(top.X + Ui.CardInnerWidth, ImGui.GetCursorScreenPos().Y)))
                Ui.ShowTooltip(VoyageTooltip(catalog, v));
        }
    }

    /// <summary>The difference from the average as a chip with an arrow and words, so it never rests on colour alone.</summary>
    private static RowChip? Difference(double? difference) => difference switch
    {
        null => null,
        >= 0.5 => new RowChip(L($"{difference.Value:N0} above average"), Palette.Good, FontAwesomeIcon.ArrowUp),
        <= -0.5 => new RowChip(L($"{-difference.Value:N0} below average"), Palette.TextMuted, FontAwesomeIcon.ArrowDown),
        _ => new RowChip(L("On average"), Palette.TextMuted, FontAwesomeIcon.Minus),
    };

    private static string VoyageTooltip(OceanCatalog catalog, VoyageRecord v)
    {
        var lines = new List<string>();
        if (catalog.Route(v.Route) is { } route)
            lines.Add(string.Join(" → ", route.Stops.Select(stop => $"{stop.Name} ({TimeWordLower(stop.TimeOfDay)})")));
        if (v.Points is { } points && v.FishPoints is { } fish)
            lines.Add(L($"As the results window shows: {fish:N0} points for fish, {points - fish:N0} from bonuses"));
        if (v.Missions.Count > 0)
        {
            var known = v.Missions.Where(m => catalog.Missions.ContainsKey(m.Id)).ToArray();
            var done = known.Count(m => m.Count >= catalog.Missions[m.Id].Required);
            if (known.Length > 0) lines.Add(L($"Voyage missions: {done} of {known.Length} done"));
        }
        if (v.Experience is { } exp) lines.Add(L($"{exp:N0} EXP"));
        if (v.Currents == null) lines.Add(L("Spectral currents and who fished are unknown: Provenance wasn't watching from the first stop."));
        return string.Join("\n", lines);
    }

    private void DrawClear()
    {
        if (clearFailed)
            Ui.Wrapped(L("The records couldn't be deleted. Check that no other program has the file open."), Palette.Warn);
        var armed = DateTime.UtcNow < clearArmedUntil;
        var label = armed ? L("Click again to clear") : L("Clear records");
        var w = Ui.ButtonWidth(label, FontAwesomeIcon.TrashAlt);
        var at = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(new Vector2(at.X + MathF.Max(0, Ui.CardInnerWidth - w), at.Y));
        if (Ui.Button(label, armed ? Ui.Kind.Danger : Ui.Kind.Ghost, FontAwesomeIcon.TrashAlt, id: "##oceanstatsclear",
                tooltip: L("Deletes this character's voyage records. Voyages you finish afterwards are recorded again.")))
        {
            if (!armed) clearArmedUntil = DateTime.UtcNow.AddSeconds(3);
            else
            {
                clearArmedUntil = DateTime.MinValue;
                clearFailed = false;
                Services.Framework.RunOnFrameworkThread(() => clearFailed = !voyages.Clear());
            }
        }
    }
}
