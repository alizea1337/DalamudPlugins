using TableUI.Logic;

namespace Tenpai.Game;

// The bug report's part about the table: tile kinds, slot numbers, states and reasons only, from fields Observe keeps.
internal sealed partial class Mahjong
{
    public override string ReportTag => "TEN1:";

    public override void Report(ReportText report)
    {
        report.Line($"Table open: {Active}, handed to the player: {Manual}");
        report.Line($"Last reading problem: {logged.Item1} {logged.Item2} (state {logged.Item3}); now: {why} {detail}");
        report.Line($"Own called sets this hand: {sets}; danger gems by slot: {string.Join(",", risks)}");
        report.Line($"Turn clock at the last opening: {clockLogged}; look-ahead budget {clock.Budget} ms, prompt {shownPrompt}, engine's choice kept for prompt {fellBack}"
            + (failureNoted != null ? $", last failure {failureNoted}" : ""));
        report.Line($"Told from the inputs: {raise.Habits}");
        report.Line($"Own panel (0 = node 38): {own?.ToString() ?? "unsure"}; match {span.Phase}, final results shown {finalShown}");
        if (turn is { } t)
        {
            report.Line($"Hand (slot:kind): {string.Join(" ", t.Slots.Select(s => $"{s.Number}:{s.Tile.Kind}{(s.Tile.Red ? "r" : "")}{(s.Enabled ? "" : "x")}"))}");
            report.Line($"Options: {string.Join(",", t.Options)}; offered {t.Offered}, raised {string.Join("+", t.Raised ?? [])}, declared slot {t.DeclaredSlot}, "
                + $"seat wind {t.SeatWind}, round wind {t.RoundWind}, bonus kinds {string.Join(",", t.Bonus)}, own sets {string.Join(" ", t.Sets.Select(m => $"{m.Kind}:{m.Tile}"))}");
            report.Line($"Seen tiles: {t.Visible.Length}, own river {string.Join(",", t.OwnRiver)}");
        }
        else report.Line("No hand read this turn.");
        if (plan is { } p)
            report.Line($"Decision: {p.Action}, option {p.Option}, moves (slot index) {string.Join(",", p.Moves.Select(m => m.Index))}, why {p.Why}, chi low {p.Low}");
        if (look is { } l)
            report.Line($"Look-ahead: {l.Rounds} rounds in {l.Elapsed} ms, done {l.Done}, best {l.Choice.Action}; "
                + string.Join("; ", l.Tallies.Select(x => $"{x.Move.Action} {x.Move.Kind}: {x.Hands} hands, win {x.Win:0.00}, deal-in {x.DealIn:0.00}, points {x.Points:0}")));
    }
}
