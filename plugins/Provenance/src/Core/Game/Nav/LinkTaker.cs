using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using PlaceName = Lumina.Excel.Sheets.PlaceName;
using Warp = Lumina.Excel.Sheets.Warp;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Text;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// Takes one link in the game (<see cref="LinkTake"/> decides, this senses and acts): finds the holder
/// (<see cref="LinkHolders"/>), talks to it, picks the link's entry in a menu by the game's own text (the warp's name, the
/// stop's name, or the aethernet; <see cref="MenuText"/>) or closes a menu without it, answers Yes only when the question
/// is the link's own <c>Warp</c> question in the client's language, picks the stop in the aethernet's list, and clicks
/// through a talk. Menus and the aethernet's list are only touched while the game is not between scene steps
/// (<see cref="Scene.Busy"/>); Yes is a click on the button, and only on one that is there. Framework thread; no pointer
/// is kept.
/// </summary>
internal sealed unsafe class LinkTaker
{
    private readonly NavLink link;
    private readonly LinkTake take;
    private readonly IReadOnlyList<QuestionShape> question;
    private readonly string[] entries;

    public LinkTaker(NavLink link, double now, Vector3 at)
    {
        this.link = link;
        take = new LinkTake(link, now, at);
        question = link.Warp != 0 ? Shapes(link.Warp) : Array.Empty<QuestionShape>();
        entries = Entries(link);
    }

    public NavLink Link => link;

    /// <summary>The link whose holder this taker has actually interacted with. Its event may precede its question.</summary>
    public NavLink? InteractedLink => take.InteractedLink;

    /// <summary>One frame: the step done, or how it ended.</summary>
    public LinkStep Tick(double now)
    {
        var me = Services.Objects.LocalPlayer;
        var c = Services.Condition;
        var window = Window(out var menu);
        var holder = window == LinkWindow.None && link.Holder.Type != LinkTrigger.Pad ? LinkHolders.Find(link) : null;
        var events = EventFramework.Instance();
        if (events == null) return new LinkStep(LinkAct.Wait, Failure: L("The game's event data is unavailable."), Retryable: true);
        var sense = new LinkSense(now, me?.Position ?? Vector3.Zero,
            Loading: c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51],
            SceneBusy: Scene.Busy,
            HolderHere: holder != null,
            Window: window,
            OurQuestion: window == LinkWindow.YesNo && question.Count > 0 && QuestionShape.AnyFits(Questions.Prompt(), question),
            MenuHasOurs: window == LinkWindow.Menu && OursIn(menu) >= 0,
            Occupied: c[ConditionFlag.OccupiedInEvent] || c[ConditionFlag.OccupiedInQuestEvent] || c[ConditionFlag.OccupiedInCutSceneEvent]
                      || c[ConditionFlag.WatchingCutscene] || c[ConditionFlag.WatchingCutscene78] || c[ConditionFlag.Occupied33],
            Fighting: c[ConditionFlag.InCombat],
            SceneActor: events->SceneGameObjectId.Id,
            TargetActor: Services.Targets.Target?.GameObjectId ?? 0,
            ListHasDestination: window == LinkWindow.Aethernet && Teleporter.AethernetLists(
                link.Kind == LinkTableKind.Shard ? link.Stop : link.Place, byPlace: link.Kind != LinkTableKind.Shard));
        var step = take.Tick(sense);
        switch (step.Act)
        {
            case LinkAct.Interact when holder != null:
                take.InteractionResult(holder.GameObjectId, Talk(holder));
                break;
            case LinkAct.Yes:
                switch (Questions.Answer(question))
                {
                    case QuestionAnswer.Unclickable: take.Refused(Questions.UnclickableReason, bad: false); break;
                    case QuestionAnswer.Held: take.NotYet(); break;
                }
                break;
            case LinkAct.Choose:
                var i = OursIn(menu);
                if (i >= 0) menu![i].Select();
                break;
            case LinkAct.CloseMenu:
                Interact.Close("SelectString");
                Interact.Close("SelectIconString");
                break;
            case LinkAct.Pick:
                Pick(sense.ListHasDestination);
                break;
            case LinkAct.SkipTalk:
                Interact.SkipTalk();
                break;
        }
        return step;
    }

    /// <summary>Talks to the holder (the take paces the clicks: twice at most, seconds apart).</summary>
    private bool Talk(IGameObject holder)
    {
        var ts = TargetSystem.Instance();
        if (ts == null) return false;
        var distance = Interact.Distance(holder);
        ts->Target = (GameObjectStruct*)holder.Address;
        AnswerWatch.Clicking(holder);
        var accepted = ts->InteractWithObject((GameObjectStruct*)holder.Address, true) != 0;
        if (accepted) MoveIntent.Expect(30, "taking " + link.What);
        DebugLog.Write("nav", $"talking to {link.What}'s holder {distance:0.0} yalms away ({link}): {(accepted ? "accepted" : "refused")}");
        return accepted;
    }

    private static LinkWindow Window(out List<(string Text, Action Select)>? menu)
    {
        menu = null;
        if (Interact.Ready("SelectYesno") != null) return LinkWindow.YesNo;
        if (Interact.Ready("TelepotTown") != null) return LinkWindow.Aethernet;
        if (Interact.Menu() is { } m)
        {
            menu = m;
            return LinkWindow.Menu;
        }
        if (Interact.Ready("Talk") != null) return LinkWindow.Talk;
        return LinkWindow.None;
    }

    /// <summary>The menu entry that is the link's: the warp's own name or the stop's name, or the aethernet's entry.</summary>
    private int OursIn(List<(string Text, Action Select)>? menu)
    {
        if (menu == null) return -1;
        var texts = menu.Select(e => e.Text).ToList();
        var i = MenuText.Find(texts, entries);
        if (i >= 0) return i;
        // A main aetheryte asks first which of its services: its aethernet.
        if (link.Kind is LinkTableKind.Shard or LinkTableKind.HousingShard && MenuText.Plain(Teleporter.AethernetMenuText) is { Length: > 0 } aethernet)
            for (var k = 0; k < texts.Count; k++)
                if (MenuText.Plain(texts[k]).Contains(aethernet, StringComparison.Ordinal)) return k;
        return -1;
    }

    /// <summary>Picks the stop in the aethernet's list: a town's by its aetheryte row, a district's by its place name.</summary>
    private void Pick(bool listed)
    {
        var pick = link.Kind == LinkTableKind.Shard ? Teleporter.TakeAethernet(link.Stop) : Teleporter.TakeAethernetPlace(link.Place);
        switch (pick)
        {
            case Teleporter.AethernetPick.NotReady:
            case Teleporter.AethernetPick.Missing when listed: // The previously observed list changed before the click.
                take.NotYet();
                break;
            case Teleporter.AethernetPick.Locked:
                Interact.Close("TelepotTown");
                take.Refused(L($"The aethernet stop {Place(link.Place)} isn't attuned yet."), bad: true);
                break;
            case Teleporter.AethernetPick.Missing:
                Interact.Close("TelepotTown");
                take.Refused(L($"The aethernet here doesn't list {Place(link.Place)}."), bad: true);
                break;
        }
    }

    /// <summary>What the game charges for a <c>Warp</c> row (0: nothing); null when the game has no such row.</summary>
    public static int? Fare(uint warp)
        => Services.Data.GetExcelSheet<Warp>().GetRowOrDefault(warp) is { } row ? (int)(row.WarpCondition.ValueNullable?.Gil ?? 0) : null;

    /// <summary>The level the game asks for at a <c>Warp</c> row (0: none); null when the game has no such row.</summary>
    public static int? Level(uint warp)
        => Services.Data.GetExcelSheet<Warp>().GetRowOrDefault(warp) is { } row ? row.WarpCondition.ValueNullable?.ClassLevel ?? 0 : null;

    /// <summary>The Yes/No of a <c>Warp</c> row, in the client's language (none when it can't be read: then no question is answered).</summary>
    private static IReadOnlyList<QuestionShape> Shapes(uint warp)
    {
        try
        {
            if (Services.Data.GetExcelSheet<Warp>().GetRowOrDefault(warp) is { } row && row.Question.ExtractText().Trim().Length > 0)
                return new[] { Questions.Shape(row.Question) };
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "The question of warp {Warp} couldn't be read; it is left for the player", warp);
        }
        return Array.Empty<QuestionShape>();
    }

    /// <summary>The menu texts that are the link's, in the client's language: the warp's name, or the stop's place name.</summary>
    private static string[] Entries(NavLink link)
    {
        var texts = new List<string>();
        try
        {
            if (link.Warp != 0 && Services.Data.GetExcelSheet<Warp>().GetRowOrDefault(link.Warp)?.Name.ExtractText() is { Length: > 0 } name) texts.Add(name);
            if (link.Place != 0 && Place(link.Place) is { Length: > 0 } place) texts.Add(place);
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "The menu texts of a link couldn't be read");
        }
        return texts.Distinct().ToArray();
    }

    private static string Place(uint row) => Services.Data.GetExcelSheet<PlaceName>().GetRowOrDefault(row)?.Name.ExtractText().Trim() ?? "";
}

/// <summary>A link's holder in the object table: the one check the planner's offer and the taker both use.</summary>
internal static class LinkHolders
{
    /// <summary>The holder is this near where the table puts it (an NPC that turns, a shard on its plinth).</summary>
    public const float Within = 6f;

    /// <summary>Whether an object is the link's holder: the NPC or object of its row, or for a town's aethernet the aetheryte of its row or a shard.</summary>
    public static bool Is(IGameObject o, LinkHolder holder) => holder.Type switch
    {
        LinkTrigger.Npc => o.ObjectKind == ObjectKind.EventNpc && o.BaseId == holder.Id,
        LinkTrigger.Object => o.ObjectKind == ObjectKind.EventObj && o.BaseId == holder.Id,
        _ => o.ObjectKind == ObjectKind.Aetheryte && o.BaseId == holder.Id || Interact.IsCrystal(o),
    };

    /// <summary>The link's holder, targetable and within <see cref="Within"/> of where the table puts it; null when it isn't there.</summary>
    public static IGameObject? Find(NavLink link)
    {
        IGameObject? best = null;
        var bestAway = Within;
        foreach (var o in Services.Objects)
        {
            if (!o.IsTargetable || !Is(o, link.Holder)) continue;
            var away = Vector3.Distance(o.Position, link.From);
            if (away > bestAway) continue;
            best = o;
            bestAway = away;
        }
        return best;
    }
}
