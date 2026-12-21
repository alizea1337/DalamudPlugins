using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Gambit.Logic;
using TableUI;
using TableUI.Logic;

namespace Gambit.Game;

// Records each finished match once for the Statistics page: the result from the last full board, MGP from the balance
// before and after, and probes the results window so cards won can be read later. Numbers only, never a name.
//
// Whether the board closes before the results open, or stays for a rematch, is not known yet, so a decided match ends
// at the first of: the results window showing, the board dealt again, or the board closing.
internal sealed partial class Triad
{
    // The results window after a match (name not yet confirmed in game); its layout is unknown, so it is only probed.
    private const string ResultsWindow = "TripleTriadResult";
    private static readonly HashSet<string> NoLabels = [];
    private readonly MatchSpan span = new();
    private FinalBoard board = new();
    private TriadMatch draft = new();
    private uint mgpBefore;
    private bool? suddenDeath;
    // The finished match waiting for its results window to close, kept apart so a next match can already start.
    private (TriadMatch Match, uint MgpBefore) finished;
    private long goneSince = -1, pendingSince = -1, probeRead, windowsRead;
    private bool resultsSeen;
    // The result of the match that ended last, for the NPC tour; cleared when the next one starts.
    private int? lastOutcome;
    private string probed = "", windowsSeen = "";

    // The clock runs from the first deal until the match is decided and has ended.
    public override long? MatchTime(long now) => span.Since is { } since ? now - since : null;

    private unsafe void Track(AddonTripleTriad* game, int played, int mine, int theirs, long now)
    {
        if (span.Phase != MatchPhase.Idle)
        {
            if (Settings.Autoplay && !draft.Autoplay) draft = draft with { Autoplay = true };
            // The rules are read on our turns; they hold for the whole match.
            if (position != null) suddenDeath = (position.Rules & Rules.SuddenDeath) != 0;
            int blue = 0, red = 0;
            foreach (var piece in game->Board)
            {
                if (!piece.HasCard) continue;
                if ((int)piece.CardOwner == 1) blue++;
                else if ((int)piece.CardOwner == 2) red++;
            }
            if (board.Observe(played, blue, mine, red, theirs, suddenDeath)) End(board.Ended, now, "new deal");
        }
        // A full board seen first (a reload during the result, or the board left open after it) never starts a match.
        if (span.Seen(played == 9, now) == MatchStep.Started)
        {
            board = new();
            suddenDeath = null;
            draft = new TriadMatch { Duty = duty.ContentFinderCondition.RowId, Autoplay = Settings.Autoplay };
            lastOutcome = null;
            mgpBefore = Mgp();
        }
    }

    private static unsafe uint Mgp()
    {
        var inventory = InventoryManager.Instance();
        return inventory == null ? 0 : inventory->GetGoldSaucerCoin();
    }

    private bool ResultsShown()
    {
        var window = Gui.GetAddonByName(ResultsWindow);
        return window.Address != 0 && window.IsVisible;
    }

    private void Follow(long now)
    {
        records.Character = player.ContentId;
        if (pendingSince >= 0) Results(now);
        if (span.Phase == MatchPhase.Idle) { goneSince = -1; return; }
        if (board.Outcome() is { } outcome)
        {
            // Diagnostic: which Triple Triad windows are open once the board is decided, logged when they change.
            if (now - windowsRead >= 1000)
            {
                windowsRead = now;
                var names = TableUI.Probe.Windows("TripleTriad");
                if (names != windowsSeen) { windowsSeen = names; log.Information("Gambit windows open after the last card: {Windows}", names); }
            }
            if (ResultsShown()) { End(outcome, now, "results window"); return; }
        }
        // Only a board gone for a moment ends the match: hiding the game's interface keeps the window.
        if (Gui.GetAddonByName("TripleTriad").Address != 0) { goneSince = -1; return; }
        if (goneSince < 0) goneSince = now;
        if (now - goneSince < 1500) return;
        goneSince = -1;
        if (board.Outcome() is { } last) End(last, now, "board closed");
        else
        {
            span.Gone();
            log.Information("Gambit match closed before its last card; not counted");
        }
    }

    // The match is decided and over: it waits for the results window to close (MGP is paid by then) and is saved once.
    private void End(int? outcome, long now, string how)
    {
        if (pendingSince >= 0) Save();
        finished = (draft with { Outcome = outcome }, mgpBefore);
        lastOutcome = outcome;
        span.Gone();
        windowsSeen = "";
        pendingSince = now;
        resultsSeen = false;
        log.Information("Gambit match ended ({How})", how);
    }

    // Probes the results window while it shows; saves once it has closed, or after 30 seconds.
    private unsafe void Results(long now)
    {
        var window = Gui.GetAddonByName(ResultsWindow);
        bool shown = window.Address != 0 && window.IsVisible;
        if (shown)
        {
            resultsSeen = true;
            if (now - probeRead >= 1000)
            {
                probeRead = now;
                var addon = (AtkUnitBase*)window.Address;
                var seen = $"values {TableUI.Probe.Values(addon, NoLabels)}| texts {TableUI.Probe.Texts(addon, NoLabels)}";
                if (seen != probed)
                {
                    probed = seen;
                    log.Information("Gambit results probe: {Seen}", seen);
                }
            }
        }
        if (now - pendingSince < 30000 && (shown || now - pendingSince < 2000)) return;
        Save();
    }

    private void Save()
    {
        pendingSince = -1;
        uint after = Mgp();
        var (done, before) = finished;
        var match = done with
        {
            At = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Mgp = after >= before && before > 0 ? (int)Math.Min(after - before, int.MaxValue) : null,
        };
        log.Information("Gambit match finished: outcome {Outcome}, MGP {Mgp}, entry {Duty}, autoplay {Autoplay}, results window seen {Seen}",
            match.Outcome switch { 1 => "won", -1 => "lost", 0 => "drawn", _ => "unread" }, match.Mgp?.ToString() ?? "unread", match.Duty, match.Autoplay, resultsSeen);
        if (records.Character == 0) { log.Information("Gambit match not saved: no character logged in"); return; }
        records.Add(match with { Character = records.Character });
    }
}
