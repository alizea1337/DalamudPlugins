using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons;
using ECommons.Automation.UIInput;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;
using BGCollisionModule = FFXIVClientStructs.FFXIV.Common.Component.BGCollision.BGCollisionModule;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Provenance.Core.Game;

/// <summary>Finding NPCs and objects nearby, talking to them, and the menus that follow.</summary>
internal static unsafe class Interact
{
    public static IGameObject? Nearest(ObjectKind kind, Func<uint, bool> baseId)
    {
        var me = Services.Objects.LocalPlayer?.Position ?? Vector3.Zero;
        return Services.Objects
            .Where(o => o.ObjectKind == kind && baseId(o.BaseId) && o.IsTargetable)
            .OrderBy(o => Vector3.DistanceSquared(o.Position, me))
            .FirstOrDefault();
    }

    /// <summary>Event object names of an aethernet shard, in the client's language ("Aethernet shard", "aetheryte shard").</summary>
    private static readonly Lazy<HashSet<string>> ShardNames = new(() =>
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sheet = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.EObjName>();
        foreach (var id in new uint[] { 2000151, 2014665, 2003395 })
            if (sheet.GetRowOrDefault(id)?.Singular.ExtractText() is { Length: > 0 } name) names.Add(name);
        return names;
    });

    /// <summary>An aetheryte or an aethernet shard (where a teleport or an aethernet hop arrives).</summary>
    public static bool IsCrystal(IGameObject o)
        => o.ObjectKind == ObjectKind.Aetheryte || o.ObjectKind == ObjectKind.EventObj && ShardNames.Value.Contains(o.Name.TextValue);

    /// <summary>
    /// The crystal of an Aetheryte row, to talk to for the aethernet. A city's main aetheryte is an aetheryte
    /// object with the row as its id. An aethernet shard is an event object named "Aethernet shard" with an id of
    /// its own, so it is found by where the game's data puts that shard.
    /// </summary>
    public static IGameObject? Crystal(uint aetheryteId)
    {
        if (Nearest(ObjectKind.Aetheryte, id => id == aetheryteId) is { } main) return main;
        if (Teleporter.Position(aetheryteId) is not { } at) return null;
        var spot = new Vector2(at.X, at.Z);
        return Services.Objects
            .Where(o => o.IsTargetable && (o.ObjectKind == ObjectKind.Aetheryte
                                           || (o.ObjectKind == ObjectKind.EventObj && ShardNames.Value.Contains(o.Name.TextValue))))
            .Select(o => (Object: o, Away: Vector2.Distance(new Vector2(o.Position.X, o.Position.Z), spot)))
            .Where(x => x.Away <= CrystalWithin)
            .OrderBy(x => x.Away)
            .Select(x => x.Object)
            .FirstOrDefault();
    }

    /// <summary>A crystal this close to where the data puts it (a map marker, so not exact) is the one meant.</summary>
    private const float CrystalWithin = 15f;

    public static float Distance(IGameObject o)
        => Services.Objects.LocalPlayer is { } p ? Vector3.Distance(p.Position, o.Position) : float.MaxValue;

    /// <summary>The targetable object standing at a spot (within a few hand-widths of it), other than the character; null when none.</summary>
    public static IGameObject? At(Vector3 spot)
    {
        var me = Services.Objects.LocalPlayer?.Address ?? nint.Zero;
        return Services.Objects
            .Where(o => o.IsTargetable && o.Address != me && Vector3.DistanceSquared(o.Position, spot) <= SameSpot * SameSpot)
            .OrderBy(o => Vector3.DistanceSquared(o.Position, spot))
            .FirstOrDefault();
    }

    private const float SameSpot = 0.3f;

    /// <summary>
    /// The game's own check whether the character can interact with the object from where it stands (its reach for
    /// talking, across and up or down, and the object's size), with the interaction kind other plugins pass for talking
    /// and using objects (1). Null when it can't be asked (the check isn't there in this game version, no character):
    /// unknown, not "no". Framework thread.
    /// </summary>
    public static bool? InReach(IGameObject o)
    {
        if (Services.Objects.LocalPlayer is not { } me || EventFramework.MemberFunctionPointers.CheckInteractRange == null) return null;
        var events = EventFramework.Instance();
        if (events == null) return null;
        return events->CheckInteractRange((GameObjectStruct*)me.Address, (GameObjectStruct*)o.Address, 1, false);
    }

    /// <summary>
    /// Talks to the NPC or uses the object. The clicks are guarded (<see cref="TalkTries"/>): at most one a second, and after
    /// the game's "Unable to execute action from this location." none from the same spot; the character steps nearer instead
    /// (once or twice), and in the end gives up (<see cref="Refusal"/> says why). True when the game starts the interaction.
    /// </summary>
    /// <param name="travels">Talking to it can take the character elsewhere (an aetheryte, a door, an innkeeper, a ferry NPC).</param>
    /// <param name="mayRide">
    /// A step nearer may mount up and fly, where walking can't get nearer (stranded on a roof or a ledge beside it with
    /// no small drop down). Only for a caller that leaves such a step alone while it lands (the tribe stepper): no other
    /// caller holds off meanwhile, and a step cut short in the air drops the mount wherever it is.
    /// </param>
    /// <param name="rules">The links a step nearer never takes.</param>
    public static bool With(IGameObject o, bool travels = false, bool mayRide = false, bool mayStep = true, LinkRules rules = default)
        => TryStart(o, travels, mayRide, mayStep, rules) == true;

    /// <summary>Null when no click was sent. Otherwise the game's answer to the click, including a refusal.</summary>
    public static bool? TryStart(IGameObject o, bool travels = false, bool mayRide = false, bool mayStep = true, LinkRules rules = default)
    {
        // Seated, the game refuses the click: no click goes out, the character stands up first and the caller tries again.
        if (Seat.StandFirst("talking to " + o.Name.TextValue)) return null;
        var guarded = Services.Objects.LocalPlayer is { } me ? me.Position : (Vector3?)null;
        var noSight = false;
        if (guarded is { } from && !Guard(o, from, mayRide, mayStep, rules, out noSight)) return null;
        if (travels) MoveIntent.Expect(30, "talking to " + o.Name.TextValue);
        var ts = TargetSystem.Instance();
        if (ts == null) return null;
        ts->Target = (GameObjectStruct*)o.Address;
        if (guarded is { } at) Tries.Clicked(DateTime.UtcNow, o.GameObjectId, at, OnMount, noSight);
        var busy = GameState.Occupied;
        AnswerWatch.Clicking(o);
        var taken = ts->InteractWithObject((GameObjectStruct*)o.Address, !noSight) != 0;
        // Not taken while the game is busy (a shop or a talk still winding down) says nothing about the spot.
        if (!taken && !busy) Tries.NotTaken();
        if (noSight)
            DebugLog.Write("travel", $"clicked {o.Name.TextValue} once without the game's sight check, {Distance(o):0.0} yalms away "
                + $"(in its reach): {(taken ? "taken" : "not taken")}");
        return taken;
    }

    /// <summary>
    /// What may be clicked once without the game client's sight check (<see cref="TalkTries"/>): an NPC or a crystal, never a
    /// gathering node or another object (owner, 2026-12-14).
    /// </summary>
    private static bool MayClickBlind(IGameObject o) => o.ObjectKind == ObjectKind.EventNpc || IsCrystal(o);

    /// <summary>The clicks on an NPC or object (with Provenance's own navigation), and the game's refusals heard for them.</summary>
    private static readonly TalkTries Tries = new();
    private static bool listening;
    /// <summary>The movement request issued for the guarded step nearer.</summary>
    private static ulong? stepRequest;
    /// <summary>The map spot the running step was sent to, if it was sent to one.</summary>
    private static Vector3? stepSpot;

    /// <summary>Whether a click may go out now; otherwise steps nearer, waits or gives up (said once in the debug log).</summary>
    private static bool Guard(IGameObject o, Vector3 me, bool mayRide, bool mayStep, LinkRules rules, out bool noSight)
    {
        noSight = false;
        Listen();
        var now = DateTime.UtcNow;
        if (offMount.Settling(now)) return false;
        // A step nearer that ended: the navigation's reason when it couldn't make it (each trip starts without one).
        // A step that flies is never stopped while it lands: its trip's own limits bound it.
        var activeRequest = Navigator.ActiveRequest;
        var stepRunning = activeRequest.HasValue && activeRequest == stepRequest;
        var failure = Navigator.Failure;
        var d = Tries.Next(now, o.GameObjectId, me, stepRunning, failure?.Text, stepLanding: stepRunning && Travel.OwnTripLanding,
            otherWalkRunning: activeRequest.HasValue && !stepRunning, waitingForMap: stepRunning && Navigator.WaitingForRouteMap,
            pathfinding: stepRunning && Navigator.Pathfinding, stepMapExpired: failure?.MapExpiredFor(stepRequest) == true, mounted: OnMount,
            // Across only: the map's ground sits a little above the floor the character stands on (0.2 at Engerrand's stall).
            stepReachedSpot: !stepRunning && stepSpot is { } sent && Vector2.Distance(new(me.X, me.Z), new(sent.X, sent.Z)) <= SpotArrive + 0.1f,
            clickBlind: MayClickBlind(o) && !GameState.Occupied && InReach(o) == true, mayStep: mayStep);
        if (d.Move != TalkMove.Wait && d.Move != TalkMove.StopStep) { stepRequest = null; stepSpot = null; }
        switch (d.Move)
        {
            case TalkMove.Click:
                noSight = d.NoSight;
                return true;
            case TalkMove.Step:
                Step(o, me, d, mayRide, rules);
                return false;
            case TalkMove.StopStep:
                StopStep();
                DebugLog.Write("travel", $"the step nearer to {o.Name.TextValue} took too long; stopped");
                return false;
            case TalkMove.GiveUp:
                if (lastGaveUp != (o.GameObjectId, d.Reason)) DebugLog.Write("travel", $"[!] not talking to {o.Name.TextValue} again, {Distance(o):0.0} yalms away: {d.Reason}");
                lastGaveUp = (o.GameObjectId, d.Reason);
                return false;
            default:
                return false;
        }
    }

    /// <summary>
    /// Steps after a refusal: to a spot on the map's ground by the target (<see cref="StepSpots"/>), walked to exactly, so a step of
    /// less than a yalm isn't over before it starts; nearer first, then to another side. Without a spot, the nearer step walks
    /// towards the target as near as the ground reaches, as it always did; another side without a spot is no step (the next look
    /// gives up). Walked, over a small drop off a roof or ledge beside it; flown only where the walk can't get nearer.
    /// </summary>
    private static void Step(IGameObject o, Vector3 me, TalkDecision d, bool mayRide, LinkRules rules)
    {
        var target = o.Position;
        var ground = new List<Vector3>();
        var asked = StepSpots.Around(target);
        // The target itself first, asked wide: the nearest ground overall. Then each point round it, asked narrow.
        for (var i = 0; i < asked.Count; i++)
            if (Navigator.NearestPoint(asked[i], i == 0 ? StepSpots.MostFrom : SpotHalfAcross, SpotHalfHeight) is { } p) ground.Add(p);
        // "Unable from this location": something stands between (a stall's front, a counter's end), so the step goes where the
        // target can be seen, whichever side that is.
        var blocked = new List<(float Distance, string Hit)>();
        var spot = StepSpots.Pick(target, ground, Tries.RefusedFrom, d.OtherSide,
            Tries.LastRefusal == TalkTries.UnableFromHere ? at =>
            {
                if (SightBlock(at + SightLift, target + SightLift) is not { } hit) return true;
                blocked.Add((Vector3.Distance(at, target), $"from {at.X:0.0} {at.Y:0.0} {at.Z:0.0}: {hit}"));
                return false;
            } : null);
        if (spot == null && blocked.Count > 0)
            DebugLog.Write("travel", $"no spot by {o.Name.TextValue} sees it: {blocked.Count} blocked, nearest "
                + string.Join("; ", blocked.OrderBy(b => b.Distance).Take(3).Select(b => b.Hit)));
        var heard = Tries.LastRefusal switch
        {
            TalkTries.UnableFromHere => "unable from this location",
            TalkTries.TooFar => "too far away",
            TalkTries.TooFarAbove => "too far above",
            TalkTries.TooFarBelow => "too far below",
            _ => "no refusal heard",
        };
        var across = Vector2.Distance(new Vector2(me.X, me.Z), new Vector2(target.X, target.Z));
        DebugLog.Write("travel", $"the game didn't let the character talk to {o.Name.TextValue} from {Distance(o):0.0} yalms "
            + $"({across:0.0} across, {target.Y - me.Y:0.0} up; the game said {heard}; its own reach check says {Reach(o)}{(OnMount ? "; on the mount" : "")}); "
            + (spot is { } at
                ? $"stepping {(d.OtherSide ? "to another side" : "nearer")}, to {at.X:0.0} {at.Y:0.0} {at.Z:0.0} ({Vector3.Distance(at, target):0.0} yalms from it)"
                : d.OtherSide ? "no ground on another side" : $"stepping nearer (to within {d.Within:0.0})"));
        bool walking;
        if (spot is { } stand) walking = Navigator.MoveCloseTo(stand, mayRide, SpotArrive, mayMount: mayRide, preciseEnd: true, rules: rules);
        else if (!d.OtherSide) walking = Navigator.MoveCloseTo(target, mayRide, d.Within, mayMount: mayRide, rules: rules);
        else walking = false;
        if (walking)
        {
            stepRequest = Navigator.ActiveRequest;
            stepSpot = spot;
        }
    }

    /// <summary>Sight for a step is checked this far above the spot and the target (as NavLab's sight check is run).</summary>
    private static readonly Vector3 SightLift = new(0, 1.5f, 0);

    /// <summary>The sight line ends this short of the target: an NPC stands inside its stall's own boxes.</summary>
    private const float SightShortOf = 0.5f;

    /// <summary>
    /// What stops the straight line between the two points (the game's collision, framework thread), or null when nothing does.
    /// The plain filter on purpose: it passes ordinary terrain marked only 0x2000, and the game's own check passes it too. Engerrand
    /// in Limsa Lominsa Lower Decks is talked to from (-130.7, 25.8) (the player's saved spot), across his stall front's terrain
    /// that a filter naming every collision kind calls solid.
    /// </summary>
    private static string? SightBlock(Vector3 from, Vector3 to)
    {
        var ray = to - from;
        var length = ray.Length() - SightShortOf;
        if (length < 1e-3f) return null;
        return BGCollisionModule.RaycastMaterialFilter(from, Vector3.Normalize(ray), out var hit, length)
            ? $"hit at {hit.Point.X:0.0} {hit.Point.Y:0.0} {hit.Point.Z:0.0}, material {hit.Material:X}" : null;
    }

    /// <summary>The map's ground for a step is looked for this far round each point asked, across and up or down (yalms).</summary>
    private const float SpotHalfAcross = 0.4f, SpotHalfHeight = 3f;
    /// <summary>A step ends this near its spot (an exact end).</summary>
    private const float SpotArrive = 0.3f;

    private static bool OnMount => Services.Condition[ConditionFlag.Mounted] || Services.Condition[ConditionFlag.InFlight];

    private static string Reach(IGameObject o) => InReach(o) switch { true => "in reach", false => "out of reach", null => "can't tell" };

    /// <summary>The give-up last written to the debug log (once per target and reason).</summary>
    private static (ulong, string)? lastGaveUp;

    /// <summary>
    /// The clicks on this NPC or object were given up on (the game kept refusing, nowhere nearer to try from): why,
    /// in plain words, for the caller's own failure message. Outside an activity, sitting also holds the click back.
    /// </summary>
    public static string? Refusal(IGameObject o)
    {
        if (activities?.AnyWorking != true && Seat.Current() != null) return L("you are sitting");
        return Services.Objects.LocalPlayer is { } me ? Tries.GivenUp(o.GameObjectId, me.Position, DateTime.UtcNow, OnMount) : null;
    }

    private static readonly MountedRefusal offMount = new();

    /// <summary>
    /// <see cref="Refusal"/> for a worker that may leave its mount to talk: refused on the mount, the character gets off and the clicks
    /// start again on foot (<see cref="MountedRefusal"/>). Null meanwhile: no click goes out then, as during a step nearer.
    /// </summary>
    public static string? RefusalOnFoot(IGameObject o)
    {
        var why = Refusal(o);
        var next = offMount.Next(DateTime.UtcNow, refused: why != null, Services.Condition[ConditionFlag.Mounted], Services.Condition[ConditionFlag.InFlight]);
        if (next == AfterRefusal.GetOff && !Scene.Busy)
        {
            DebugLog.Write("travel", $"{o.Name.TextValue} couldn't be talked to from the mount: getting off to try on foot");
            Travel.GetOff();
        }
        return next == AfterRefusal.Fail ? why : null;
    }

    private static ActivityHost? activities;
    public static void WatchActivities(ActivityHost host) => activities = host;

    /// <summary>Stops the guarded walk for this interaction when its window opens or the visit ends.</summary>
    public static void StopApproach(ulong actor)
    {
        if (Tries.CancelStep(actor)) StopStep();
    }

    /// <summary>
    /// Stops the guarded walk whoever it was for, when a visit ends without its NPC at hand. A walk that isn't the guard's
    /// own goes on, and nothing happens when there is none.
    /// </summary>
    public static void StopApproach()
    {
        Tries.CancelStep();
        StopStep();
    }

    private static void StopStep()
    {
        if (stepRequest is { } ours && Navigator.ActiveRequest == ours) Navigator.Stop();
        stepRequest = null;
        stepSpot = null;
    }

    private static void Listen()
    {
        if (listening) return;
        listening = true;
        lastGaveUp = null;
        Services.Chat.LogMessage += OnLogMessage;
    }

    /// <summary>Plugin.cs, on unload.</summary>
    public static void Forget()
    {
        activities = null;
        if (!listening) return;
        listening = false;
        Services.Chat.LogMessage -= OnLogMessage;
    }

    private static void OnLogMessage(ILogMessage message)
    {
        if (!TalkTries.IsRefusal(message.LogMessageId)) return;
        Tries.Seen(DateTime.UtcNow, message.LogMessageId);
    }

    public static AtkUnitBase* Ready(string name)
    {
        if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>(name, out var a) || !GenericHelpers.IsAddonReady(a)) return null;
        WindowWatch.Saw(name);
        return a;
    }

    public static bool IsOpen(string name)
        => GenericHelpers.TryGetAddonByName<AtkUnitBase>(name, out var a) && a->IsVisible;

    public static void Close(string name)
    {
        if (GenericHelpers.TryGetAddonByName<AtkUnitBase>(name, out var a) && a->IsVisible && !Scene.Busy) a->Close(true);
    }

    internal static ushort VisibleWindow(string name)
        => GenericHelpers.TryGetAddonByName<AtkUnitBase>(name, out var addon) && addon->IsVisible ? addon->Id : (ushort)0;

    /// <summary>A button that's there, enabled and wired to its event (each pointer checked before it's followed).</summary>
    public static bool ButtonReady(AtkComponentButton* b)
        => b != null && b->AtkComponentBase.OwnerNode != null && b->AtkResNode != null && b->IsEnabled && b->AtkResNode->IsVisible()
           && b->AtkComponentBase.OwnerNode->AtkResNode.AtkEventManager.Event != null;

    /// <summary>A button that's there and greyed out; false for one not where it should be (<see cref="Present"/> tells that).</summary>
    public static bool Greyed(AtkComponentButton* b) => b != null && b->AtkComponentBase.OwnerNode != null && !b->IsEnabled;

    /// <summary>Clicks through a Talk window if one is open.</summary>
    public static bool SkipTalk()
    {
        if (Ready("Talk") is var talk && talk != null)
        {
            new AddonMaster.Talk((nint)talk).Click();
            return true;
        }
        return false;
    }

    /// <summary>Confirms a Yes/No dialog if one is open (see <see cref="Yes(AtkUnitBase*, bool)"/>).</summary>
    public static bool Yes([CallerFilePath] string by = "")
        => Ready("SelectYesno") is var yn && yn != null && Yes(yn, by: by);

    /// <summary>Declines a Yes/No dialog if one is open (see <see cref="No(AtkUnitBase*)"/>).</summary>
    public static bool No()
        => Ready("SelectYesno") is var yn && yn != null && No(yn);

    /// <summary>
    /// Clicks Yes on this Yes/No window, only when its Yes button is where it should be: otherwise nothing is clicked
    /// (<see cref="WindowWatch"/> notes it once) and false comes back. <paramref name="respectDisabled"/>: never a
    /// disabled button (ECommons otherwise enables it first). <paramref name="by"/>: the calling file, for the log.
    /// </summary>
    public static bool Yes(AtkUnitBase* window, bool respectDisabled = false, [CallerFilePath] string by = "")
    {
        if (window == null || !Present("SelectYesno", "Yes button", ((AddonSelectYesno*)window)->YesButton)) return false;
        var greyed = !respectDisabled && Greyed(((AddonSelectYesno*)window)->YesButton);
        Questions.YesClicked(greyed, by);
        new AddonMaster.SelectYesno((nint)window) { RespectDisabledButtons = respectDisabled }.Yes();
        return true;
    }

    /// <summary>
    /// Ticks the box some Yes/No windows hold their Yes back with ("Purchase despite being unable to equip."): a click, then
    /// the box drawn ticked, as ECommons' own tick does (the click alone leaves it drawn empty). Call once per window: a
    /// second click would untick it. False when there is no box to tick (none, hidden or disabled).
    /// </summary>
    public static bool TickConfirm(AtkUnitBase* window)
    {
        if (window == null) return false;
        var box = ((AddonSelectYesno*)window)->ConfirmCheckBox;
        if (box == null || box->AtkResNode == null || !box->AtkResNode->IsVisible() || !box->IsEnabled) return false;
        if (box->IsChecked) return true;
        box->ClickCheckBox(window);
        box->SetChecked(true);
        return true;
    }

    /// <summary>Clicks No on this Yes/No window, only when its No button is where it should be.</summary>
    public static bool No(AtkUnitBase* window)
    {
        if (window == null || !Present("SelectYesno", "No button", ((AddonSelectYesno*)window)->NoButton)) return false;
        new AddonMaster.SelectYesno((nint)window).No();
        return true;
    }

    /// <summary>
    /// For <c>/prov selfcheck</c>: ECommons' button clicks need the game's event function, found by its own pattern the
    /// first time a button is clicked; without it every click on a window's button fails.
    /// </summary>
    public static IEnumerable<CheckItem> SelfCheck()
    {
        const string what = "ECommons' click on a window's button";
        try
        {
            var listener = typeof(ECommons.Automation.UIInput.ClickHelper).GetProperty("Listener",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            if (listener == null) return new[] { new CheckItem("Window clicks", CheckKind.Function, what, CheckState.WhenSeen, "can't be told in this ECommons") };
            listener.GetValue(null);
            return new[] { CheckItem.Ok("Window clicks", CheckKind.Function, what) };
        }
        catch (Exception e)
        {
            var inner = e is System.Reflection.TargetInvocationException { InnerException: { } x } ? x : e;
            return new[]
            {
                CheckItem.Broken("Window clicks", CheckKind.Function, what, $"the game function ECommons clicks buttons with wasn't found ({inner.GetType().Name})",
                    "no button in any window can be clicked (wait for an ECommons update in a plugin update)"),
            };
        }
    }

    /// <summary>
    /// A window's button is there to be clicked (the button and the node it hangs on): what every click on a button
    /// checks first, so a button the game moved in an update is never clicked blindly (see <see cref="WindowWatch"/>).
    /// </summary>
    public static bool Present(string window, string button, AtkComponentButton* b)
        => WindowWatch.Found(window, button, b != null && b->AtkComponentBase.OwnerNode != null && b->AtkResNode != null);

    /// <summary>Entries of the open SelectString or SelectIconString menu, or null when none is open.</summary>
    public static List<(string Text, Action Select)>? Menu()
    {
        if (Ready("SelectIconString") is var icon && icon != null)
            return new AddonMaster.SelectIconString((nint)icon).Entries.Select(e => (e.Text, (Action)(() => e.Select()))).ToList();
        if (Ready("SelectString") is var str && str != null)
            return new AddonMaster.SelectString((nint)str).Entries.Select(e => (e.Text, (Action)(() => e.Select()))).ToList();
        return null;
    }

    /// <summary>Selects the first menu entry whose text contains any of the labels (ignoring case).</summary>
    public static bool Choose(IEnumerable<string> labels)
    {
        var menu = Menu();
        if (menu == null) return false;
        foreach (var label in labels.Where(l => l.Length > 0))
        foreach (var (text, select) in menu)
            if (text.Contains(label, StringComparison.CurrentCultureIgnoreCase)) { select(); return true; }
        return false;
    }
}
