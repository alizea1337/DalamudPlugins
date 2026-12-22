using FFXIVClientStructs.FFXIV.Component.GUI;
using TableUI;
using TableUI.Logic;
using Lumina.Excel.Sheets;
using Tenpai.Logic;

namespace Tenpai.Game;

// Records each finished match once for the Statistics page, and probes the result screens so their layout can be
// learnt. Only numbers are kept: scores, the rating, placement. Never a name.
internal sealed partial class Mahjong
{
    // After every hand: 32 the end of the hand, 29 its result, 27 the scores moving. The match ends only at the game's
    // final result windows (EmjRankResult, EmjTotalResult).
    private static readonly int[] KnownStates = [EmjState.Deal, EmjState.OwnTurn, 7, 9, 12, EmjState.Others, 22,
        EmjState.ScoreTransfer, EmjState.AfterCall, EmjState.Result, EmjState.Selecting, EmjState.HandEnd];
    private readonly MatchSpan span = new();
    private readonly MatchTrack standing = new();
    private string standingLogged = "";
    private Steady<string> settle = new();
    private MahjongMatch draft = new();
    private bool written;
    private int lastState = -1;
    private long seatsRead, goneSince = -1;
    private bool finalShown;
    // Which of the four panels (nodes 38, 40, 42, 44) is the player's own, from their places; null when unsure.
    private int? own;
    // The last full reading of all four scores taken on the results screen; play-time readings are never final.
    private int?[] scores = new int?[4];
    private long othersUntil, othersRead;
    private string othersSeen = "";
    private int?[] latest = new int?[4];
    // The states whose texts were logged: a hand's result once per hand, a state not known yet once per match.
    private readonly HashSet<int> probedStates = [];
    private HashSet<string>? labels;
    private string[]? ratingLabels;

    public override long? MatchTime(long now) => span.Since == null ? null : span.Elapsed(now);

    protected override void Refresh(long now)
    {
        records.Character = player.ContentId;
        inputs.Watch(Gui.GetAddonByName("Emj").Address);
        List<string> shown = [];
        foreach (var name in (string[])["EmjRankResult", "EmjTotalResult"])
            if (Visible(name)) shown.Add(name);
        finalShown = MahjongStats.MatchOver(shown);
        // The result windows are probed while they show, so their layout can be learnt.
        if (finalShown) othersUntil = now + 10000;
        ProbeOthers(now);
        if (span.Phase == MatchPhase.Idle) { goneSince = -1; return; }
        // The final results can cover the table: the match ends there even when the table is not drawn.
        if (finalShown) span.Seen(true, now);
        // Only a table that is gone for a few seconds ends the match: hiding the game's interface keeps the window.
        if (Gui.GetAddonByName("Emj").Address != 0) { goneSince = -1; return; }
        if (goneSince < 0) goneSince = now;
        if (now - goneSince < 3000) return;
        var was = span.Gone();
        if (was == MatchPhase.Over && !written) Write(1);
        else if (was == MatchPhase.Playing && MahjongStats.EndedAfterHand(lastState)) Write(2);
        else if (was == MatchPhase.Playing) Story(() => story.Finish(new int?[4], standing.Scores));
    }

    private unsafe void Track(AtkUnitBase* addon, int state, long now)
    {
        if (state < 0) return;
        var step = span.Seen(finalShown, now);
        if (step == MatchStep.Started)
        {
            uint row = duty.ContentFinderCondition.RowId;
            draft = new MahjongMatch { Duty = row, Ranked = MahjongStats.IsRanked(row), Autoplay = Settings.Autoplay };
            written = false;
            scores = new int?[4];
            own = null;
            refused = Reason.None;
            settle = new();
            lastState = -1;
            latest = new int?[4];
            raise = new();
            standing.Start(EastOnly(row));
            standingLogged = "";
            probedStates.Clear();
            untold = landed = false;
            cap.Start();
            Story(story.Start);
        }
        Probe(addon, state);
        if (span.Phase == MatchPhase.Playing)
        {
            lastState = state;
            if (Settings.Autoplay && !draft.Autoplay) draft = draft with { Autoplay = true };
            if (draft.Duty == 0 && duty.ContentFinderCondition.RowId is var row and not 0) draft = draft with { Duty = row, Ranked = MahjongStats.IsRanked(row) };
            standing.Length(EastOnly(draft.Duty));
            // The last hand's scores are only at the table for a moment.
            if (now - seatsRead >= (state == EmjState.ScoreTransfer ? 250 : 1000)) { seatsRead = now; ReadSeats(addon, false); }
        }
        else if (span.Phase == MatchPhase.Over && !written)
        {
            othersUntil = now + 10000;
            if (now - seatsRead >= 250) { seatsRead = now; ReadSeats(addon, true); }
            if (settle.Settled(string.Join(",", latest) + "|" + draft.RatingAfter, now)) Write(1);
        }
    }

    // The player panels are nodes 38, 40, 42 and 44. Each shows the score and, in ranked play from a rating of 1,600,
    // "Rtg: 1874" (the live probe confirmed both). The own panel is told by its place, the bottom-right one (node 38 in
    // the live report); when the places do not show it clearly, nothing is credited to the player.
    private unsafe void ReadSeats(AtkUnitBase* addon, bool over)
    {
        ratingLabels ??= [Label(216), Label(200)];
        var places = new (float X, float Y)[4];
        for (int seat = 0; seat < 4; seat++)
        {
            var panel = addon->GetNodeById((uint)(38 + seat * 2));
            places[seat] = panel == null ? (float.NaN, float.NaN) : (panel->ScreenX, panel->ScreenY);
        }
        // A clear reading stays for the match: one read while the panels slide must not lose it.
        if (!places.Any(p => float.IsNaN(p.X)) && MahjongStats.OwnPanel(places) is { } found) own = found;
        for (int seat = 0; seat < 4; seat++)
        {
            int? score = null, rating = null;
            int digits = 0;
            Faces.Text(addon->GetNodeById((uint)(38 + seat * 2)), text =>
            {
                foreach (var label in ratingLabels) rating ??= Readout.Labelled(text, label);
                if (Readout.Number(text) is { } n && text.Count(char.IsAsciiDigit) > digits) { score = n; digits = text.Count(char.IsAsciiDigit); }
                return false;
            });
            latest[seat] = score;
            if (seat != own || rating == null) continue;
            if (!over) draft = draft with { RatingBefore = draft.RatingBefore ?? rating };
            // A rating shown at the end counts only once it differs from the one at the start: then it has been updated.
            else if (rating != draft.RatingBefore) draft = draft with { RatingAfter = rating };
        }
        if (over && latest.All(s => s != null)) scores = (int?[])latest.Clone();
    }

    // East-only (the Quick entries) or with the South round, from the Duty Finder entry; null for a table outside it.
    private static bool? EastOnly(uint row) => row == 0 ? null : Modes.Tenpai.Rows.FirstOrDefault(r => r.Condition == row)?.Quick;

    // Where the match stands for the look-ahead and the last-hand rules: the panels' scores (read once a second by
    // ReadSeats, own panel first: nodes 38, 40, 42, 44 are the player and then turn order), the seat wind, the honba
    // banner. Null unless the own panel is node 38 and the match was seen from its start.
    private unsafe Standing? Stand(AtkUnitBase* addon, Reading table, int state)
    {
        if (span.Phase != MatchPhase.Playing) return null;
        standing.Observe(state, table.SeatWind, latest);
        if (reader.Honba(addon) is { } honba) standing.Banner(honba);
        var now = own == 0 ? standing.Standing() : null;
        // Numbers only, once per change of hand, honba or sticks.
        var key = now == null ? "unknown" : $"hand {now.Hand}, dealer seat {now.Dealer}, honba {now.Honba}, sticks {now.Sticks}";
        if (key != standingLogged)
        {
            standingLogged = key;
            log.Information("Tenpai standing: {Standing}{Scores}", key, now == null ? "" : $", scores {string.Join("/", now.Scores)}");
        }
        return now;
    }

    private unsafe bool Visible(string name)
    {
        var addon = (AtkUnitBase*)Gui.GetAddonByName(name).Address;
        return addon != null && addon->IsVisible;
    }

    // A row a patch removed reads as no text: the rating is then not read, and nothing throws.
    private string Label(uint row) => data.GetExcelSheet<EmjAddon>().GetRowOrDefault(row)?.Text.ExtractText().Trim() ?? "";

    private void Write(int end)
    {
        written = true;
        // Only the final results give a placement: a table that closed between hands may have been left mid-match.
        if (end != 1) scores = new int?[4];
        Story(() => story.Finish(scores, standing.Scores));
        int? mine = own is { } o ? scores[o] : null;
        int? placement = mine is { } m && scores.All(s => s != null)
            ? MahjongStats.Placement(m, scores.Where((_, i) => i != own).Select(s => s!.Value).ToArray()) : null;
        var match = draft with { At = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), End = end, Points = mine, Placement = placement };
        // Numbers only; the character's id is never logged.
        log.Information("Tenpai match finished: ranked {Ranked} (entry {Duty}), placement {Placement}, points {Points}, rating {Before} to {After}, autoplay {Autoplay}, end seen by {End}",
            match.Ranked, match.Duty, match.Placement?.ToString() ?? "unread", match.Points?.ToString() ?? "unread",
            match.RatingBefore?.ToString() ?? "unread", match.RatingAfter?.ToString() ?? "unread", match.Autoplay, end == 1 ? "results screen" : "table closed");
        if (records.Character == 0) { log.Information("Tenpai match not saved: no character logged in"); return; }
        records.Add(match with { Character = records.Character });
    }

    // The player panels and the winner's line show names: a probe never looks into them. What they hold besides is read by
    // ReadSeats and the reader's Result.
    private static readonly uint[] Named = [38, 40, 42, 44, 57];

    // Diagnostic for the result screens: a hand's result (29) and a state not known yet, the shown numbers and labels, each
    // logged once.
    private unsafe void Probe(AtkUnitBase* addon, int state)
    {
        if (state == EmjState.Deal) probedStates.Remove(EmjState.Result);
        if (state != EmjState.Result && KnownStates.Contains(state) || !probedStates.Add(state)) return;
        labels ??= Readout.Labels(data.GetExcelSheet<EmjAddon>().Select(r => r.Text.ExtractText()));
        log.Information("Tenpai result probe (state {State}, match {Phase}): {Texts}", state, span.Phase, TableUI.Probe.Texts(addon, labels, Named));
    }

    // Diagnostic: other Emj windows (a results or rank window may be its own) while the result shows and for ten seconds
    // after, their numbers logged once a second when they change. Where these windows show names isn't known, so no words.
    private unsafe void ProbeOthers(long now)
    {
        if (now >= othersUntil || now - othersRead < 1000) return;
        othersRead = now;
        var text = new System.Text.StringBuilder();
        foreach (var name in TableUI.Probe.Windows("Emj").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (name == "Emj") continue;
            text.Append($"[{name}] {TableUI.Probe.Texts((AtkUnitBase*)Gui.GetAddonByName(name).Address, [])}");
        }
        var seen = text.ToString();
        var key = Readout.ProbeKey(seen);
        if (key == othersSeen) return;
        othersSeen = key;
        if (seen.Length > 0) log.Information("Tenpai other windows probe: {Texts}", seen);
    }
}
