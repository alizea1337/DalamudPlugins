using System;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;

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
/// <param name="Occupied">Busy with an event (talking, a ride under way) with no window up.</param>
public readonly record struct LinkSense(double Time, Vector3 Position, bool Loading, bool SceneBusy, bool HolderHere, LinkWindow Window, bool OurQuestion,
    bool MenuHasOurs, bool Occupied);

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
}

/// <summary>What to do this frame, or how the take ended (<see cref="Done"/>, or <see cref="Failure"/> with the reason).</summary>
public readonly record struct LinkStep(LinkAct Act, bool Done = false, string? Failure = null)
{
    public static LinkStep Wait => default;
}

/// <summary>
/// Taking one link, frame by frame, without the game: talk to its holder; pick its entry in a menu; answer Yes only to
/// its own question (any other Yes/No is left for the player and ends the take); pick its stop in the aethernet's list;
/// click through a talk (what the game plays when a quest or the gil is missing); then wait for the character to be put
/// down at the far end (a fade or a loading screen). Nothing is sent while the game is between scene steps. Every wait is
/// bounded and the whole is tried twice; then it ends with a plain reason, and the caller marks the link bad for the
/// session. Landing far from where the table says is a failure too.
/// </summary>
public sealed class LinkTake
{
    /// <summary>The holder must be found within this.</summary>
    public const double HolderWait = 3;
    /// <summary>A talk opens a window (or something happens) within this, else it is tried again.</summary>
    public const double WindowWait = 6;
    /// <summary>After the answer, the character is put down at the far end within this (loading screens included).</summary>
    public const double ArriveWait = 45;
    /// <summary>The whole take ends after this at the latest.</summary>
    public const double Limit = 120;
    /// <summary>Put down this near the far end, across (and <see cref="ArriveRise"/> up or down), is arriving.</summary>
    public const float ArriveWithin = 10f, ArriveRise = 10f;
    /// <summary>A cosmoliner's far end is its stop's shard (the game's data has no arrival point): anywhere this near it.</summary>
    public const float CosmolinerWithin = 40f;
    /// <summary>A move this long in one frame is the game putting the character down elsewhere.</summary>
    private const float Jump = 3f;
    /// <summary>Put down elsewhere and not loading for this long: it went somewhere else.</summary>
    private const double Settle = 2;
    private const int MostTries = 2;

    private readonly NavLink link;
    private readonly double start;
    private Vector3 last;
    private double lastClick = double.NaN;
    private double lastActivity;
    private double answeredAt = double.NaN;
    private bool talked;
    private bool moved;
    private double movedAt;
    private string? failure;

    public LinkTake(NavLink link, double now, Vector3 at)
    {
        this.link = link;
        start = now;
        lastActivity = now;
        last = at;
    }

    /// <summary>Talks to the holder so far.</summary>
    public int Tries { get; private set; }

    /// <summary>The game side couldn't do the step asked for (a button not where it should be, a stop not attuned): the take ends with this.</summary>
    public void Refused(string why) => failure ??= why;

    /// <summary>The aethernet's list wasn't filled in yet: the pick is asked for again.</summary>
    public void NotYet() => answeredAt = double.NaN;

    public LinkStep Tick(LinkSense s)
    {
        if (failure != null) return new LinkStep(LinkAct.Wait, Failure: failure);
        var jumped = Vector3.Distance(s.Position, last) > Jump;
        last = s.Position;
        if (jumped || s.Loading)
        {
            if (!moved) movedAt = s.Time;
            moved = true;
            lastActivity = s.Time;
        }
        if (s.Loading) return LinkStep.Wait;

        if (moved)
        {
            var across = Vector2.Distance(new Vector2(s.Position.X, s.Position.Z), new Vector2(link.To.X, link.To.Z));
            var within = link.Kind == LinkTableKind.Cosmoliner ? CosmolinerWithin : ArriveWithin;
            if (across <= within && MathF.Abs(s.Position.Y - link.To.Y) <= ArriveRise) return new LinkStep(LinkAct.Wait, Done: true);
            if (s.Time - movedAt >= Settle)
                return End($"{Capital(link.What)} put the character down elsewhere ({NavText.Where(s.Position)}), not where Provenance's table has it ({NavText.Where(link.To)})");
            return LinkStep.Wait;
        }

        if (s.Time - start > Limit) return End($"Taking {link.What} at {NavText.Where(link.From)} took too long");

        if (!s.HolderHere)
        {
            if (s.Time - start >= HolderWait)
                return End($"{Capital(link.What)}'s {Holder} isn't there at {NavText.Where(link.From)} (a quest or the area's development may be needed first)");
            return LinkStep.Wait;
        }

        if (s.Window != LinkWindow.None || s.Occupied) lastActivity = s.Time;
        if (s.Window != LinkWindow.None && s.SceneBusy) return LinkStep.Wait;
        switch (s.Window)
        {
            case LinkWindow.YesNo:
                if (!s.OurQuestion) return End($"A question Provenance doesn't know came up at {link.What} (left for you to answer)");
                answeredAt = s.Time;
                return new LinkStep(LinkAct.Yes);
            case LinkWindow.Menu:
                if (!s.MenuHasOurs) return End($"{Capital(link.What)}'s menu doesn't offer the way (a quest may be needed, or the stop isn't open yet)");
                return new LinkStep(LinkAct.Choose);
            case LinkWindow.Aethernet:
                if (!double.IsNaN(answeredAt)) return LinkStep.Wait;
                answeredAt = s.Time;
                return new LinkStep(LinkAct.Pick);
            case LinkWindow.Talk:
                talked = true;
                return new LinkStep(LinkAct.SkipTalk);
        }
        if (s.Occupied) return LinkStep.Wait;

        // Nothing up: the ride is coming, or the talk opened nothing (yet).
        if (!double.IsNaN(answeredAt))
        {
            if (s.Time - answeredAt < ArriveWait) return LinkStep.Wait;
            answeredAt = double.NaN;
            if (Tries >= MostTries) return End($"{Capital(link.What)} didn't take the character across");
        }
        else if (!double.IsNaN(lastClick) && (s.Time - lastClick < WindowWait || s.Time - lastActivity < WindowWait)) return LinkStep.Wait;
        if (Tries >= MostTries)
            return End(talked ? $"The game said no to {link.What} (a quest or the fare may be needed)" : $"Talking to {link.What}'s {Holder} opened nothing");
        Tries++;
        lastClick = s.Time;
        lastActivity = s.Time;
        return new LinkStep(LinkAct.Interact);
    }

    private string Holder => link.Holder.Type switch
    {
        LinkTrigger.Npc => "attendant",
        LinkTrigger.Aetheryte => "aetheryte",
        _ => link.Kind is LinkTableKind.Shard or LinkTableKind.HousingShard or LinkTableKind.Cosmoliner ? "shard" : "lever",
    };

    private LinkStep End(string why)
    {
        failure = why + ".";
        return new LinkStep(LinkAct.Wait, Failure: failure);
    }

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
