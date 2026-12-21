namespace TableUI.Logic;

/// <summary>One kind of Duty Finder entry a mode offers (a hall, a table), with the player's words for it.</summary>
internal sealed record EntryKind(string En, string De, string AboutEn, string AboutDe, bool GameName = false);

/// <summary>A Duty Finder entry: its ContentFinderCondition row, its kind, whether it is the quick version, and the
/// quest (short id) it needs beyond the mode's own, 0 for none.</summary>
internal sealed record DutyEntry(uint Condition, int Kind, bool Quick = false, uint Needs = 0);

/// <summary>A Gold Saucer mode: the quest chain (short quest ids, in order) up to it, the quest that opens it, and the
/// Duty Finder entries to queue for.</summary>
internal sealed record Mode(string Requester, string En, string De, uint[] Chain, uint Gate, EntryKind[] Kinds, DutyEntry[] Rows);

internal static class Modes
{
    /// <summary>The main story quest before the Gold Saucer: one per starting city (The Gridanian, Ul'dahn, Lominsan Envoy).</summary>
    public static readonly uint[] Envoys = [507, 528, 546];
    /// <summary>"It Could Happen to You": the airship ticket into the Gold Saucer.</summary>
    public const uint GoldSaucer = 434;

    public static readonly Mode Gambit = new("Gambit", "Triple Triad", "Triple Triad", [434, 437, 4030], 437,
    [
        new("Battlehall", "Battlehall", "Ranked matches against other players.", "Ranglistenpartien gegen andere Spieler.", true),
        new("Invitational Parlor", "Einladungsturnier", "Your own rules. Empty seats are filled by NPCs.",
            "Deine eigenen Regeln. Freie Plätze übernehmen NPCs.", true),
    ],
    [new(195, 0), new(756, 1, Needs: 4030)]);

    public static readonly Mode Tenpai = new("Tenpai", "Doman Mahjong", "Domanisches Mahjong", [434, 3201], 3201,
    [
        new("Novice", "Anfänger", "Ranked. Join on your own, not in a party.", "Rangliste. Melde dich allein an, nicht in einer Gruppe."),
        new("Advanced", "Fortgeschritten", "Ranked, from the first dan. Join on your own, not in a party.",
            "Rangliste, ab dem ersten Dan. Melde dich allein an, nicht in einer Gruppe."),
        new("Kuitan on", "Mit Kuitan", "Four players in one party. No effect on your rank.",
            "Vier Spieler in einer Gruppe. Kein Einfluss auf deinen Rang."),
        new("Kuitan off", "Ohne Kuitan", "Four players in one party. No effect on your rank.",
            "Vier Spieler in einer Gruppe. Kein Einfluss auf deinen Rang."),
    ],
    [
        new(643, 0), new(766, 0, true), new(644, 1), new(767, 1, true),
        new(645, 2), new(768, 2, true), new(650, 3), new(769, 3, true),
    ]);
}

internal enum SaucerCard { LoggedOut, NeedsStory, Locked, Unlocking, Queue }

/// <summary>Where Provenance's quest chain stands, from the first word of <c>Provenance.Quests.Status</c>.</summary>
internal enum RunKind { Missing, Idle, Running, Waiting, Done, Failed }

internal readonly record struct RunStatus(RunKind Kind, string Detail)
{
    /// <summary>Null means Provenance isn't there. Only the first word is compared; the detail is for showing.</summary>
    public static RunStatus Parse(string? text)
    {
        if (text == null) return new(RunKind.Missing, "");
        var cut = text.IndexOf(':');
        var word = (cut < 0 ? text : text[..cut]).Trim();
        var detail = cut < 0 ? "" : text[(cut + 1)..].Trim();
        return word switch
        {
            "running" => new(RunKind.Running, detail),
            "waiting" => new(RunKind.Waiting, detail),
            "done" => new(RunKind.Done, detail),
            "failed" => new(RunKind.Failed, detail),
            _ => new(RunKind.Idle, ""),
        };
    }
}

internal static class Unlock
{
    public static bool StoryReady(Func<uint, bool> done) => done(Modes.GoldSaucer) || Modes.Envoys.Any(done);

    public static bool Open(Mode mode, Func<uint, bool> done) => done(mode.Gate);

    /// <summary>The chain's quests not yet done, in chain order: what Provenance is asked to play.</summary>
    public static uint[] Remaining(Mode mode, Func<uint, bool> done) => mode.Chain.Where(q => !done(q)).ToArray();

    /// <summary>The card the home page shows. A run counts only when this plugin started it.</summary>
    public static SaucerCard Show(Mode mode, bool loggedIn, Func<uint, bool> done, RunKind run, bool ours)
    {
        if (!loggedIn) return SaucerCard.LoggedOut;
        if (Open(mode, done)) return SaucerCard.Queue;
        if (ours && run is RunKind.Running or RunKind.Waiting) return SaucerCard.Unlocking;
        return StoryReady(done) ? SaucerCard.Locked : SaucerCard.NeedsStory;
    }

    /// <summary>The entries the player may queue for: the mode's, less those whose own quest isn't done.</summary>
    public static DutyEntry[] Entries(Mode mode, Func<uint, bool> done) =>
        mode.Rows.Where(r => r.Needs == 0 || done(r.Needs)).ToArray();

    /// <summary>The saved entry while it is offered, otherwise the first one.</summary>
    public static DutyEntry Pick(uint saved, DutyEntry[] entries) =>
        entries.FirstOrDefault(e => e.Condition == saved) ?? entries[0];

    /// <summary>Another kind or match length: keeps the other half of the choice where such an entry exists.</summary>
    public static DutyEntry Switch(DutyEntry[] entries, DutyEntry current, int? kind, bool? quick)
    {
        var k = kind ?? current.Kind;
        var q = quick ?? current.Quick;
        return entries.FirstOrDefault(e => e.Kind == k && e.Quick == q) ?? entries.FirstOrDefault(e => e.Kind == k) ?? current;
    }
}

/// <summary>A quest by short id, with its English and German names from the game.</summary>
internal sealed record QuestLine(uint Id, string En, string De, bool Done);

/// <summary>A Duty Finder entry with its English and German names from the game.</summary>
internal sealed record NamedEntry(DutyEntry Entry, string En, string De);

/// <summary>What the player asked for on a card; carried out on the next framework tick.</summary>
internal abstract record SaucerIntent
{
    public sealed record Play(uint[] Quests) : SaucerIntent;
    public sealed record Stop : SaucerIntent;
    public sealed record Queue(uint Condition) : SaucerIntent;
}

/// <summary>Everything the unlock and queue cards show, read on the framework thread.</summary>
internal sealed record SaucerState(
    Mode Mode,
    SaucerCard Screen,
    QuestLine[] Chain,
    QuestLine[] Story,
    bool Provenance,
    RunStatus Run,
    bool Ours,
    bool Refused,
    NamedEntry[] Entries,
    NamedEntry Selected,
    NamedEntry? Registering,
    QueueStep Queue,
    QueueProblem Problem,
    bool InQueue,
    (QuestLine Quest, NamedEntry Entry)[] Later);

/// <summary>
/// Whether Provenance's quest chain is the one this plugin started: <c>Quests.Status</c> and <c>Quests.Stop</c> are
/// global, so live status and Stop are shown only for our own chain. Once ours was seen under way and then ended (or
/// read done or failed), a later run belongs to someone else.
/// </summary>
internal sealed class ChainOwner
{
    private bool seen, ended;
    public bool Ours { get; private set; }

    public void Played(bool accepted)
    {
        Ours = accepted;
        seen = ended = false;
    }

    public void Stopped() => Ours = false;

    public void Observe(RunKind run)
    {
        if (!Ours) return;
        var underway = run is RunKind.Running or RunKind.Waiting;
        if (underway && ended) Ours = false;
        else if (underway) seen = true;
        else if (seen || run is RunKind.Done or RunKind.Failed) ended = true;
    }
}
