using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using PlaceName = Lumina.Excel.Sheets.PlaceName;
using Warp = Lumina.Excel.Sheets.Warp;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Text;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// Takes one link in the game (<see cref="LinkTake"/> decides, this senses and acts): finds the holder in the object
/// table near where the table puts it, talks to it, picks the link's entry in a menu (the warp's own name, the stop's
/// name, or the aethernet), answers Yes only when the question is the link's own <c>Warp</c> question in the client's
/// language, picks the stop in the aethernet's list, and clicks through a talk. Menus and the aethernet's list are only
/// touched while the game is not between scene steps (<see cref="Scene.Busy"/>); Yes is a click on the button, and only
/// on one that is there. A link with a fare says so in the chat once taken. Framework thread; no pointer is kept.
/// </summary>
internal sealed unsafe class LinkTaker
{
    /// <summary>The holder is this near where the table puts it (an NPC that turns, a shard on its plinth).</summary>
    private const float HolderWithin = 6f;

    private readonly NavLink link;
    private readonly LinkTake take;
    private readonly IReadOnlyList<QuestionShape> question;
    private readonly string[] entries;
    private bool farePaid;

    public LinkTaker(NavLink link, double now, Vector3 at)
    {
        this.link = link;
        take = new LinkTake(link, now, at);
        question = link.Warp != 0 ? Shapes(link.Warp) : Array.Empty<QuestionShape>();
        entries = Entries(link);
    }

    public NavLink Link => link;

    /// <summary>One frame: the step done, or how it ended.</summary>
    public LinkStep Tick(double now)
    {
        var me = Services.Objects.LocalPlayer;
        var c = Services.Condition;
        var holder = Holder();
        var window = Window(out var menu);
        var sense = new LinkSense(now, me?.Position ?? Vector3.Zero,
            Loading: c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51],
            SceneBusy: Scene.Busy,
            HolderHere: holder != null,
            Window: window,
            OurQuestion: window == LinkWindow.YesNo && question.Count > 0 && QuestionShape.AnyFits(Questions.Prompt(), question),
            MenuHasOurs: window == LinkWindow.Menu && OursIn(menu) >= 0,
            Occupied: c[ConditionFlag.OccupiedInEvent] || c[ConditionFlag.OccupiedInQuestEvent] || c[ConditionFlag.OccupiedInCutSceneEvent]);
        var step = take.Tick(sense);
        if (step.Done || step.Failure != null) return step;
        switch (step.Act)
        {
            case LinkAct.Interact when holder != null:
                Talk(holder);
                break;
            case LinkAct.Yes:
                var answer = Questions.Answer(question);
                if (answer == QuestionAnswer.Unclickable) take.Refused(Questions.UnclickableReason);
                else if (answer == QuestionAnswer.Answered && link.Gil > 0 && !farePaid)
                {
                    farePaid = true;
                    Services.Chat.Print($"[Provenance] Taking {link.What} ({link.Gil} gil): it's the quicker way there.");
                }
                break;
            case LinkAct.Choose:
                var i = OursIn(menu);
                if (i >= 0) menu![i].Select();
                break;
            case LinkAct.Pick:
                Pick();
                break;
            case LinkAct.SkipTalk:
                Interact.SkipTalk();
                break;
        }
        return step;
    }

    /// <summary>The holder in the object table, near where the table puts it; null when it isn't there.</summary>
    private IGameObject? Holder()
    {
        var at = link.From;
        IGameObject? best = null;
        var bestAway = HolderWithin;
        foreach (var o in Services.Objects)
        {
            if (!o.IsTargetable) continue;
            var fits = link.Holder.Type switch
            {
                LinkTrigger.Npc => o.ObjectKind == ObjectKind.EventNpc && o.BaseId == link.Holder.Id,
                LinkTrigger.Object => o.ObjectKind == ObjectKind.EventObj && o.BaseId == link.Holder.Id,
                _ => o.ObjectKind == ObjectKind.Aetheryte && o.BaseId == link.Holder.Id || Interact.IsCrystal(o),
            };
            if (!fits) continue;
            var away = Vector3.Distance(o.Position, at);
            if (away > bestAway) continue;
            best = o;
            bestAway = away;
        }
        return best;
    }

    /// <summary>Talks to the holder (the take paces the clicks: twice at most, seconds apart).</summary>
    private void Talk(IGameObject holder)
    {
        var ts = TargetSystem.Instance();
        if (ts == null) return;
        MoveIntent.Expect(30, "taking " + link.What);
        ts->Target = (GameObjectStruct*)holder.Address;
        ts->InteractWithObject((GameObjectStruct*)holder.Address, true);
        DebugLog.Write("nav", $"talking to {link.What}'s holder {Interact.Distance(holder):0.0} yalms away ({link})");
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

    /// <summary>The menu entry that is the link's: the warp's own name or the stop's name exactly, or the aethernet's entry.</summary>
    private int OursIn(List<(string Text, Action Select)>? menu)
    {
        if (menu == null) return -1;
        for (var i = 0; i < menu.Count; i++)
        {
            var text = menu[i].Text.Trim();
            foreach (var e in entries)
                if (string.Equals(text, e, StringComparison.CurrentCultureIgnoreCase)) return i;
        }
        // A main aetheryte asks first which of its services: its aethernet.
        if (link.Kind is LinkTableKind.Shard or LinkTableKind.HousingShard && Teleporter.AethernetMenuText is { Length: > 0 } aethernet)
            for (var i = 0; i < menu.Count; i++)
                if (menu[i].Text.Contains(aethernet, StringComparison.CurrentCultureIgnoreCase)) return i;
        return -1;
    }

    /// <summary>Picks the stop in the aethernet's list: a town's by its aetheryte row, a district's by its place name.</summary>
    private void Pick()
    {
        var pick = link.Kind == LinkTableKind.Shard ? Teleporter.TakeAethernet(link.Stop) : Teleporter.TakeAethernetPlace(link.Place);
        switch (pick)
        {
            case Teleporter.AethernetPick.NotReady:
                take.NotYet();
                break;
            case Teleporter.AethernetPick.Locked:
                Interact.Close("TelepotTown");
                take.Refused($"The aethernet stop {Place(link.Place)} isn't attuned yet.");
                break;
            case Teleporter.AethernetPick.Missing:
                Interact.Close("TelepotTown");
                take.Refused($"The aethernet here doesn't list {Place(link.Place)}.");
                break;
        }
    }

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
            if (link.Warp != 0 && Services.Data.GetExcelSheet<Warp>().GetRowOrDefault(link.Warp)?.Name.ExtractText().Trim() is { Length: > 0 } name) texts.Add(name);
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
