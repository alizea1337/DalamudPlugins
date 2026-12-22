using System;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Nav.Links;

/// <summary>The game's window that is up, as taking a link sees it.</summary>
public enum LinkWindow : byte
{
    None,
    /// <summary>A Yes/No (<c>SelectYesno</c>).</summary>
    YesNo,
    /// <summary>A menu (<c>SelectString</c>, <c>SelectIconString</c>).</summary>
    Menu,
    /// <summary>The aethernet's list (<c>TelepotTown</c>).</summary>
    Aethernet,
    /// <summary>Someone talking (<c>Talk</c>): what the game plays instead of the question when a condition isn't met.</summary>
    Talk,
}

/// <summary>What the game side reads each frame while a link is taken.</summary>
/// <param name="Loading">Between areas (a loading screen).</param>
/// <param name="SceneBusy">The game is between event-script steps: nothing may be sent to a window now.</param>
/// <param name="HolderHere">The link's holder (its NPC, object or shard) is in the object table near where the table puts it.</param>
/// <param name="OurQuestion">The Yes/No up is the link's own question (its <c>Warp</c> row's, in the client's language).</param>
/// <param name="MenuHasOurs">The menu up has the link's entry (the warp's name, the stop's name, the aethernet).</param>
/// <param name="Occupied">Busy with an event or a scene (talking, a ride under way, a cutscene) with no window up.</param>
/// <param name="Fighting">In combat.</param>
/// <param name="SceneActor">The game object's instance ID for the current scene, if the game supplies one.</param>
/// <param name="TargetActor">The selected game object's instance ID, if any.</param>
/// <param name="ListHasDestination">The open aethernet list contains this network's destination row.</param>
public readonly record struct LinkSense(double Time, Vector3 Position, bool Loading, bool SceneBusy, bool HolderHere, LinkWindow Window, bool OurQuestion,
    bool MenuHasOurs, bool Occupied, bool Fighting = false, ulong SceneActor = 0, ulong TargetActor = 0, bool ListHasDestination = false);

public enum LinkAct : byte
{
    Wait,
    /// <summary>Talk to the holder (or use it).</summary>
    Interact,
    /// <summary>Click Yes on the Yes/No up (it is the link's own question).</summary>
    Yes,
    /// <summary>Pick the link's entry in the menu up.</summary>
    Choose,
    /// <summary>Pick the link's stop in the aethernet's list.</summary>
    Pick,
    /// <summary>Click through the talk.</summary>
    SkipTalk,
    /// <summary>Close the menu up (the game's own close): it doesn't offer the link.</summary>
    CloseMenu,
}

/// <summary>Who handles dialogue on a walk that takes a transport link.</summary>
public enum LinkEventState : byte { None, Taking, LeftForPlayer }

/// <summary>What to do this frame, or how the take ended (<see cref="Done"/>, or <see cref="Failure"/> with the reason).</summary>
/// <param name="Bad">The failure is the link's own (its holder missing, its ride not coming, put down elsewhere): it is not offered again this session.</param>
/// <param name="Retryable">The failure passes (a fight, another window, a long scene): asking again later may work.</param>
/// <param name="EntryMissing">
/// The holder's menu had no entry for the link: not held against it once, but counted (<see cref="MenuMisses"/>), as a
/// link whose entry is never found would otherwise be planned and fail on every trip.
/// </param>
/// <param name="HolderRefused">The game refused every talk to the holder: passing at first, counted for the session by the game side.</param>
/// <param name="ForCharacter">With <paramref name="Bad"/>: the link said no to this character (a quest, the fare); another one may take it.</param>
public readonly record struct LinkStep(LinkAct Act, bool Done = false, string? Failure = null, bool Bad = false, bool Retryable = false,
    bool EntryMissing = false, bool LeftForPlayer = false, bool HolderRefused = false, bool ForCharacter = false)
{
    public static LinkStep Wait => default;
}

/// <summary>
/// Taking one link, frame by frame, without the game: talk to its holder; pick its entry in a menu (a menu without it is
/// closed); answer Yes only to its own question (any other Yes/No is left for the player, waited out a while, and the
/// link goes on once it is gone); pick its stop in the aethernet's list; click through a talk (what the game plays when a
/// quest or the gil is missing); then wait for the character to be put down at the far end (a fade or a loading screen)
/// and any scene there to end. Nothing is sent while the game is between scene steps, and no link is started or gone on
/// with in a fight. Every wait is bounded and the whole is tried twice; then it ends with a plain reason. Only the link's
/// own failures (<see cref="LinkStep.Bad"/>) keep it from being offered again this session.
/// </summary>
public sealed class LinkTake
{
    /// <summary>The holder must be found within this.</summary>
    public const double HolderWait = 3;
    /// <summary>A talk opens a window (or something happens) within this, else it is tried again.</summary>
    public const double WindowWait = 6;
    /// <summary>A talk the game refused opened nothing: it is tried again after this, well inside the trip's stuck watch.</summary>
    public const double RefusedWait = 2;
    /// <summary>After the answer, the character is put down at the far end within this (loading screens included).</summary>
    public const double ArriveWait = 45;
    /// <summary>A window outside this interaction (a party invite, another plugin's) is left up for the player this long at most.</summary>
    public const double ForeignWait = 60;
    /// <summary>Time allowed for scenes before the ride, and again for scenes or dialogue after it.</summary>
    public const double SceneWait = 60;
    /// <summary>The whole take ends after this at the latest (waits for another window or a scene not counted).</summary>
    public const double Limit = 120;
    /// <summary>
    /// The longest a take can last, its own waits included: <see cref="Limit"/>, other windows left up
    /// (<see cref="ForeignWait"/> in all), busy scenes before and after the ride, and the settling after arrival.
    /// Loading screens aren't counted: the game ends those.
    /// </summary>
    public const double Longest = Limit + ForeignWait + 2 * SceneWait + Settle;
    /// <summary>Put down this near the far end, across (and <see cref="ArriveRise"/> up or down), is arriving.</summary>
    public const float ArriveWithin = 10f, ArriveRise = 10f;
    /// <summary>A cosmoliner's far end is its stop's shard (the game's data has no arrival point): anywhere this near it.</summary>
    public const float CosmolinerWithin = 40f;
    /// <summary>A move this long in one frame is the game putting the character down elsewhere.</summary>
    private const float Jump = 3f;
    /// <summary>Put down elsewhere and not loading for this long: it went somewhere else.</summary>
    private const double Settle = 2;
    /// <summary>A window still up this long after its click is clicked again; until then the game may be closing it.</summary>
    private const double ClickAgain = 0.3;
    private const int MostTries = 2;

    private readonly NavLink link;
    private readonly double start;
    private Vector3 last;
    private double padStillSince = double.NaN;
    private double lastClick = double.NaN;
    private double lastActivity;
    private double answeredAt = double.NaN, answeredBefore = double.NaN;
    private LinkWindow clicked;
    private double clickedAt;
    private double foreignSince = double.NaN;
    private double missingSince = double.NaN;
    private double held;
    private double lastSeen, sceneTime;
    private bool waitingForScene;
    private bool talked;
    private bool moved;
    private double movedAt;
    private LinkStep? end;
    private ulong actor;
    private bool refused;
    private bool anyAccepted;

    public LinkTake(NavLink link, double now, Vector3 at)
    {
        this.link = link;
        start = now;
        lastActivity = now;
        lastSeen = now;
        last = at;
    }

    /// <summary>Talks to the holder so far.</summary>
    public int Tries { get; private set; }

    /// <summary>The link whose holder accepted the latest interaction. Its event may precede its first window.</summary>
    public NavLink? InteractedLink => actor != 0 ? link : null;

    /// <summary>The game accepted or refused the interaction requested by <see cref="LinkAct.Interact"/>.</summary>
    public void InteractionResult(ulong holder, bool accepted)
    {
        actor = accepted && HasActor(holder) ? holder : 0;
        refused = !accepted;
        anyAccepted |= accepted;
    }

    /// <summary>
    /// The game side couldn't do the step asked for: the take ends with this. <paramref name="bad"/>: the link's own
    /// (a stop not attuned, not listed); not: the game's (a button not where it should be).
    /// </summary>
    public void Refused(string why, bool bad) => end ??= new LinkStep(LinkAct.Wait, Failure: why, Bad: bad);

    /// <summary>
    /// The aethernet's list wasn't filled in yet, or the game still held the Yes back: it is asked for again. An answer given before
    /// counts on (its question can close with the Yes greyed out).
    /// </summary>
    public void NotYet() => answeredAt = answeredBefore;

    public LinkStep Tick(LinkSense s)
    {
        if (end is { } over) return over;
        // The pad carries the character continuously. No interaction, window or single-frame jump.
        if (link.Holder.Type == LinkTrigger.Pad)
        {
            if (s.Fighting) return Interrupted(L($"A fight started at {link.What}; it wasn't taken"));
            const double rideLimit = 15, settle = .25;
            var free = !s.Loading && !s.SceneBusy && !s.Occupied;
            if (free && link.NearPadLanding(s.Position))
            {
                // A ride can cross the wider arrival area in mid-air. Require an offset
                // landing to hold still before handing movement back to the walking leg.
                if (double.IsNaN(padStillSince) || Vector3.DistanceSquared(last, s.Position) > .25f * .25f)
                    (padStillSince, last) = (s.Time, s.Position);
                if (Vector3.DistanceSquared(s.Position, link.To) <= 4 || s.Time - padStillSince >= settle)
                    return new LinkStep(LinkAct.Wait, Done: true);
            }
            else padStillSince = double.NaN;
            // A landing first observed just before the deadline gets its full settling window.
            if (s.Time - start < rideLimit || padStillSince - start <= rideLimit && s.Time - start < rideLimit + settle)
                return LinkStep.Wait;
            if (free && !link.NearPadLanding(s.Position) && Vector3.Distance(s.Position, link.From) > ArriveWithin)
                return Elsewhere(s.Position);
            return Bad(L($"Taking {link.What} at {NavText.Where(link.From)} took too long"));
        }
        var dt = Math.Max(0, s.Time - lastSeen);
        lastSeen = s.Time;
        if (waitingForScene)
        {
            sceneTime += dt;
            dt = 0;
        }
        var jumped = Vector3.Distance(s.Position, last) > Jump;
        last = s.Position;
        if (!moved && (jumped || s.Loading))
        {
            moved = true;
            movedAt = s.Time;
            sceneTime = 0;
        }
        var dialogue = s.Occupied || s.Window != LinkWindow.None;
        waitingForScene = !s.Loading && (s.SceneBusy || moved && dialogue);
        s = s with { Time = s.Time - sceneTime };
        if (s.Loading) return LinkStep.Wait;

        if (moved)
        {
            var across = Vector2.Distance(new Vector2(s.Position.X, s.Position.Z), new Vector2(link.To.X, link.To.Z));
            var within = link.Kind == LinkTableKind.Cosmoliner ? CosmolinerWithin : ArriveWithin;
            if (!dialogue && across <= within && MathF.Abs(s.Position.Y - link.To.Y) <= ArriveRise)
                return new LinkStep(LinkAct.Wait, Done: true);
            if (sceneTime >= SceneWait)
                return Interrupted(L($"A scene kept the character busy after {link.What}"), leftForPlayer: s.Window != LinkWindow.None && !OwnsWindow(s));
            if (waitingForScene) return LinkStep.Wait;
            if (s.Time - movedAt >= Settle)
                return Elsewhere(s.Position);
            return LinkStep.Wait;
        }

        if (sceneTime >= SceneWait)
            return Interrupted(L($"A scene kept the character busy at {link.What}"), leftForPlayer: s.Window != LinkWindow.None && !OwnsWindow(s));
        if (s.SceneBusy) return LinkStep.Wait;

        if (s.Fighting) return Interrupted(L($"A fight started at {link.What}; it wasn't taken"));

        // A window already up, or one after the holder refused, belongs to someone else even if its words match.
        if (s.Window != LinkWindow.None && !OwnsWindow(s))
        {
            if (double.IsNaN(foreignSince)) foreignSince = s.Time;
            held += dt;
            lastActivity = s.Time;
            if (s.Time - foreignSince >= ForeignWait) return Interrupted(L($"A window at {link.What} stayed open (left for you to answer)"), leftForPlayer: true);
            return LinkStep.Wait;
        }
        foreignSince = double.NaN;

        if (s.Time - start - held > Limit) return Bad(L($"Taking {link.What} at {NavText.Where(link.From)} took too long"));

        if (s.Window != LinkWindow.None || s.Occupied) lastActivity = s.Time;
        if (s.Window != clicked) clicked = LinkWindow.None;
        else if (clicked != LinkWindow.None && s.Time - clickedAt < ClickAgain) return LinkStep.Wait;
        switch (s.Window)
        {
            case LinkWindow.YesNo:
                (answeredBefore, answeredAt) = (answeredAt, s.Time);
                return Click(s, LinkAct.Yes);
            case LinkWindow.Menu:
                if (!s.MenuHasOurs)
                {
                    end = new LinkStep(LinkAct.Wait, Failure: L($"{Capital(link.What)}'s menu entry wasn't found (a quest may be needed, the stop may not be open yet, or the game words it otherwise)."), EntryMissing: true);
                    return end.Value with { Act = LinkAct.CloseMenu };
                }
                return Click(s, LinkAct.Choose);
            case LinkWindow.Aethernet:
                if (!double.IsNaN(answeredAt)) return LinkStep.Wait;
                (answeredBefore, answeredAt) = (answeredAt, s.Time);
                return new LinkStep(LinkAct.Pick);
            case LinkWindow.Talk:
                talked = true;
                return Click(s, LinkAct.SkipTalk);
        }
        if (s.Occupied) return LinkStep.Wait;

        // Nothing up: the ride is coming, or the talk opened nothing (yet).
        if (!double.IsNaN(answeredAt))
        {
            if (s.Time - answeredAt < ArriveWait) return LinkStep.Wait;
            answeredAt = double.NaN;
            if (Tries >= MostTries) return Bad(L($"{Capital(link.What)} didn't take the character across"));
        }
        else if (!double.IsNaN(lastClick))
        {
            var wait = refused ? RefusedWait : WindowWait;
            if (s.Time - lastClick < wait || s.Time - lastActivity < wait) return LinkStep.Wait;
        }
        // Refused every time: the character couldn't talk just then (a passing lock), not the link's fault. The game side counts
        // these per link, so a holder that always refuses is ruled out the second time.
        if (Tries >= MostTries && !anyAccepted)
        {
            end = Interrupted(L($"The game wouldn't let the character talk to {link.What}'s {Holder} just then")) with { HolderRefused = true };
            return end.Value;
        }
        if (Tries >= MostTries && talked)
        {
            end = Bad(L($"The game said no to {link.What} (a quest or the fare may be needed)")) with { ForCharacter = true };
            return end.Value;
        }
        if (Tries >= MostTries) return Bad(L($"Talking to {link.What}'s {Holder} opened nothing"));
        // The holder only needs to be targetable for the interaction itself. Boarding can hide it.
        if (!s.HolderHere)
        {
            if (double.IsNaN(missingSince)) missingSince = s.Time;
            if (s.Time - missingSince >= HolderWait)
                return Bad(L($"{Capital(link.What)}'s {Holder} isn't there at {NavText.Where(link.From)} (a quest or the area's development may be needed first)"));
            return LinkStep.Wait;
        }
        missingSince = double.NaN;
        Tries++;
        actor = 0;
        lastClick = s.Time;
        lastActivity = s.Time;
        return new LinkStep(LinkAct.Interact);
    }

    private LinkStep Click(LinkSense s, LinkAct act)
    {
        (clicked, clickedAt) = (s.Window, s.Time);
        return new LinkStep(act);
    }

    private bool HasAethernetDestination => link.Stop != 0 && (link.Kind == LinkTableKind.Shard
        || (link.Kind is LinkTableKind.HousingShard or LinkTableKind.Cosmoliner) && link.Place != 0);

    private bool OwnsWindow(LinkSense s)
    {
        if (actor == 0) return false;
        var owner = HasActor(s.SceneActor) ? s.SceneActor : s.TargetActor;
        if (HasActor(owner) && owner != actor) return false;
        // The game can clear both IDs as the holder disappears. The warp's exact question and a network's named
        // destination still identify their windows. Generic talk and menus need a matching actor.
        return s.Window switch
        {
            LinkWindow.YesNo => s.OurQuestion,
            LinkWindow.Aethernet => HasAethernetDestination && (owner == actor || s.ListHasDestination),
            _ => owner == actor,
        };
    }

    private static bool HasActor(ulong id) => id is not (0 or 0xE000_0000);

    private string Holder => link.Holder.Type switch
    {
        LinkTrigger.Npc => L("attendant"),
        LinkTrigger.Aetheryte => L("aetheryte"),
        _ => link.Kind is LinkTableKind.Shard or LinkTableKind.HousingShard or LinkTableKind.Cosmoliner ? L("shard") : L("lever"),
    };

    private LinkStep Elsewhere(Vector3 at)
        => Bad(L($"{Capital(link.What)} put the character down elsewhere ({NavText.Where(at)}), not where Provenance's table has it ({NavText.Where(link.To)})"));

    /// <summary>The link's own failure: not offered again this session.</summary>
    private LinkStep Bad(string why)
    {
        end = new LinkStep(LinkAct.Wait, Failure: why + ".", Bad: true);
        return end.Value;
    }

    /// <summary>Something else got in the way: the link stays offered, and the trip can be asked for again.</summary>
    private LinkStep Interrupted(string why, bool leftForPlayer = false)
    {
        end = new LinkStep(LinkAct.Wait, Failure: why + ".", Retryable: true, LeftForPlayer: leftForPlayer);
        return end.Value;
    }

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
