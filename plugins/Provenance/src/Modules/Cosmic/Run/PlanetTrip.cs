using System;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using ECommons.Automation;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using Lumina.Excel;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Cosmic.Data;
using Provenance.Modules.Cosmic.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Run;

/// <summary>
/// Gets to a Cosmic Exploration planet: from anywhere through Mare Lamentorum's Bestways Burrow aetheryte ("Travel to
/// …"), and between planets with Cruisingway and the planet picker. The menu entries are found by the game's own
/// text; the picker's reply follows what Lifestream does (facts only). Ticked on the framework thread.
/// </summary>
internal sealed unsafe class PlanetTrip : Core.Data.IExchangeTrip
{
    private enum Step { Idle, ToBurrow, BurrowTalk, Landing, ToCruiser, CruiserTalk, Warping, Done, Failed }

    private readonly Travel travel = new();
    private readonly CruiserBoarding boarding = new();
    private Step step = Step.Idle;
    private Step noted = Step.Idle;
    private Planet target;
    private Planet departure;
    private const float CruiserRange = 2.5f;
    private DateTime? pausedAt;
    private Planet? resumeTo;
    private Vector3? lastBoardingPosition;
    private DateTime waitUntil;
    private DateTime deadline;
    private int tries;

    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    public bool Finished => step is Step.Done or Step.Failed;
    public bool Failed => step == Step.Failed;

    public void Begin(Planet planet)
    {
        target = planet;
        pausedAt = null;
        resumeTo = null;
        lastBoardingPosition = null;
        waitUntil = default;
        Failure = null;
        tries = 0;
        noted = Step.Idle;
        DebugLog.Write("travel", $"planet trip to {planet.Name()} from {(Game.Cosmic.CurrentPlanet is { } from ? from.Name() : "zone " + Services.ClientState.TerritoryType)}");
        if (Game.Cosmic.CurrentPlanet == planet) { step = Step.Done; Status = "On " + planet.Name(); return; }
        if (Game.Cosmic.CurrentPlanet is { } here) { ToCruiser(here); return; }
        var crystal = Teleporter.Position(CosmicData.BestwaysBurrow);
        travel.GoTo("Bestways Burrow", CosmicData.MareLamentorum, new Vector2(crystal?.X ?? 0, crystal?.Z ?? 0), 7f,
            () => Interact.Crystal(CosmicData.BestwaysBurrow)?.Position);
        step = Step.ToBurrow;
        Status = L("Going to Bestways Burrow");
    }

    public void Cancel()
    {
        pausedAt = null;
        resumeTo = null;
        StopTravel();
        if (!Finished) step = Step.Idle;
    }

    public void Pause()
    {
        if (pausedAt != null || step == Step.Idle || Finished) return;
        pausedAt = DateTime.UtcNow;
        StopTravel();
    }

    public void Resume(Planet planet)
    {
        if (pausedAt is not { } since) return;
        pausedAt = null;
        resumeTo = planet;
        var pause = DateTime.UtcNow - since;
        if (step == Step.CruiserTalk) boarding.ResumeAfter(pause);
        else if (step is Step.Warping or Step.Landing) deadline += pause;
        if (waitUntil != default) waitUntil += pause;
    }

    // Keep checking on the framework thread if a loading screen or another NPC's window hides where the visit should resume.
    private void CheckResume(Planet planet)
    {
        if (planet != target || step is not (Step.CruiserTalk or Step.Warping or Step.Landing)) { Begin(planet); return; }
        if (step == Step.Landing) { resumeTo = null; return; }
        if (ChangingArea || Services.Objects.LocalPlayer is not { } me) return;
        var here = Game.Cosmic.CurrentPlanet;
        if (here != departure && here != target) { Begin(planet); return; }
        if (here == target || lastBoardingPosition == me.Position) { resumeTo = null; return; }
        var cruiser = CosmicData.Cruiser(departure);
        var position = Interact.Nearest(ObjectKind.EventNpc, id => id == cruiser.Id)?.Position ?? cruiser.Position;
        if (Vector3.Distance(me.Position, position) <= CruiserRange) { resumeTo = null; return; }
        if (BoardingWindow() == CruiserWindow.None && !Game.Cosmic.Busy && !Scene.Busy) Begin(planet);
    }

    private void StopTravel()
    {
        if (step == Step.CruiserTalk) Interact.StopApproach(boarding.Actor);
        else if (step == Step.BurrowTalk) Interact.StopApproach();
        travel.Cancel();
    }

    public void Tick()
    {
        if (pausedAt != null) return;
        if (DateTime.UtcNow < waitUntil) return;
        if (resumeTo is { } planet) CheckResume(planet);
        // The pause button can run between framework ticks. Remember the player's position on each boarding poll.
        if (step == Step.CruiserTalk && resumeTo == null)
            lastBoardingPosition = Services.Objects.LocalPlayer?.Position;
        var before = step;
        NoteStep();
        TickStep();
        if (step != before) resumeTo = null;
        NoteStep();
    }

    /// <summary>Each step change goes into the debug log, with the status it shows.</summary>
    private void NoteStep()
    {
        if (step == noted) return;
        DebugLog.Write("travel", $"planet trip to {target.Name()}: {noted} -> {step}{(Status.Length > 0 ? " (" + Status + ")" : "")}");
        noted = step;
    }

    private void TickStep()
    {
        if (Finished || step == Step.Idle) return;
        switch (step)
        {
            case Step.ToBurrow:
            case Step.ToCruiser:
                travel.Tick();
                Status = travel.Status;
                if (travel.Current == Travel.State.Failed) { Fail(travel.Failure ?? L("Couldn't get there.")); return; }
                if (travel.Current != Travel.State.Arrived) return;
                step = step == Step.ToBurrow ? Step.BurrowTalk : Step.CruiserTalk;
                if (step == Step.CruiserTalk) boarding.Arrive(DateTime.UtcNow);
                else deadline = DateTime.UtcNow.AddSeconds(30);
                tries = 0;
                return;
            case Step.BurrowTalk: BurrowTalk(); return;
            case Step.Landing: Landing(); return;
            case Step.CruiserTalk: CruiserTalk(); return;
            case Step.Warping: Warping(); return;
        }
    }

    /// <summary>The aetheryte's menu offers "Travel to …" for the newest planet; the target's own entry when it's there.</summary>
    private void BurrowTalk()
    {
        if (Game.Cosmic.CurrentPlanet != null || Services.Condition[ConditionFlag.BetweenAreas]) { Landed(); return; }
        if (AnswerTravel()) return;
        if (Interact.Menu() is { } menu)
        {
            // A menu entry is a callback: never while the game has scene tasks pending.
            if (Scene.Busy)
            {
                if (DateTime.UtcNow > deadline) Fail(L("Couldn't use the Bestways Burrow aetheryte."));
                else Wait(0.3);
                return;
            }
            // The target's entry first, then any planet's (that's the newest; Cruisingway takes it from there).
            var labels = new System.Collections.Generic.List<string> { BurrowText(target) };
            foreach (var p in Planets.All) labels.Add(BurrowText(p));
            if (Interact.Choose(labels)) { Status = L("Travelling to the planet"); Wait(1.5); return; }
            Fail(L($"The aetheryte's menu had no way to the planets (is the quest \"{Game.Cosmic.UnlockQuestName(Planet.SinusArdorum)}\" done?)."));
            return;
        }
        if (Interact.SkipTalk()) { Wait(0.3); return; }
        var crystal = Interact.Crystal(CosmicData.BestwaysBurrow);
        if (crystal != null && Interact.RefusalOnFoot(crystal) is { } why) { Fail(L($"Couldn't use the Bestways Burrow aetheryte: {why}.")); return; }
        if (DateTime.UtcNow > deadline || tries >= VendorTalkBudget.MaxClicks) { Fail(L("Couldn't use the Bestways Burrow aetheryte.")); return; }
        // Only a click that went out counts as a try: the character may still be stepping nearer after a refused one.
        if (crystal != null && Interact.TryStart(crystal, travels: true).HasValue) tries++;
        Status = L("Using the aetheryte");
        Wait(1.5);
    }

    private void Landed()
    {
        step = Step.Landing;
        deadline = DateTime.UtcNow.AddSeconds(90);
        Status = L("Landing");
    }

    private void Landing()
    {
        if (DateTime.UtcNow >= deadline) { Fail(L("Didn't arrive on a planet.")); return; }
        if (ChangingArea || Services.Objects.LocalPlayer == null || Game.Cosmic.CurrentPlanet is not { } here) { Wait(0.5); return; }
        if (here == target) { step = Step.Done; Status = "On " + target.Name(); return; }
        Wait(2); // the planet's objects come in a moment after landing
        ToCruiser(here);
    }

    private void ToCruiser(Planet here)
    {
        departure = here;
        var npc = CosmicData.Cruiser(here);
        travel.GoTo("Cruisingway", npc.Territory, new Vector2(npc.Position.X, npc.Position.Z), CruiserRange,
            () => Interact.Nearest(ObjectKind.EventNpc, id => id == npc.Id)?.Position, npc.Position.Y, variedEnd: true);
        step = Step.ToCruiser;
        Status = L("Going to Cruisingway");
    }

    /// <summary>"Travel to another cosmic exploration area", then the planet in the picker.</summary>
    private void CruiserTalk()
    {
        var now = DateTime.UtcNow;
        if (boarding.Expired(now)) { Fail(boarding.TimeoutReason); return; }
        Wait(0.25);
        if (ChangingArea || Services.Objects.LocalPlayer == null) return;
        var here = Game.Cosmic.CurrentPlanet;
        if (here == target) { StopTravel(); Landed(); return; }
        if (here != departure) { Fail(L($"Left {departure.Name()} before boarding with Cruisingway.")); return; }

        var window = BoardingWindow();
        var events = EventFramework.Instance();
        var sceneActor = events == null ? 0UL : events->SceneGameObjectId.Id;
        var c = Services.Condition;
        var occupied = Game.Cosmic.Busy || c[ConditionFlag.InFlight] || c[ConditionFlag.Diving] || c[ConditionFlag.Mounting] || c[ConditionFlag.Mounting71];
        var action = boarding.Next(now, window, events == null || Scene.Busy, occupied, c[ConditionFlag.Mounted],
            sceneActor, Services.Targets.Target?.GameObjectId ?? 0);
        switch (action)
        {
            case CruiserAction.Dismount:
                const uint dismount = 23;
                Status = L("Getting off the mount beside Cruisingway");
                if (GameState.CanUse(ActionType.GeneralAction, dismount)) GameState.Use(ActionType.GeneralAction, dismount);
                return;
            case CruiserAction.Interact:
                var id = CosmicData.Cruiser(departure).Id;
                if (Interact.Nearest(ObjectKind.EventNpc, row => row == id) is not { } npc) return;
                var actor = npc.GameObjectId;
                var distance = Interact.Distance(npc);
                var sent = Interact.With(npc, travels: true);
                boarding.Attempted(now, actor, sent);
                DebugLog.Write("travel", $"Cruisingway at {distance:0.0} yalms on foot: interaction {(sent ? "accepted" : "withheld or declined")}");
                if (!sent && Interact.Refusal(npc) is { } why) { Fail(L($"Couldn't talk to Cruisingway: {why}.")); return; }
                Status = L("Talking to Cruisingway");
                return;
            case CruiserAction.AdvanceTalk:
                Interact.StopApproach(boarding.Actor);
                if (Interact.SkipTalk()) resumeTo = null;
                Wait(0.3);
                return;
            case CruiserAction.SelectTravel:
                Interact.StopApproach(boarding.Actor);
                if (!Interact.Choose(new[] { CruiserText })) Fail(L("Cruisingway's menu had no way to another planet."));
                else resumeTo = null;
                return;
            case CruiserAction.SelectPlanet:
                if (Interact.Ready("WKSPlanetSelect") is var picker && picker != null)
                {
                    Interact.StopApproach(boarding.Actor);
                    Callback.Fire(picker, true, 11, (int)target, 1);
                    step = Step.Warping;
                    deadline = now.AddSeconds(60);
                    Status = L($"Flying to {target.Name()}");
                    Wait(1);
                }
                return;
        }
    }

    private static CruiserWindow BoardingWindow()
    {
        if (Interact.IsOpen("SelectYesno")) return CruiserWindow.Blocked;
        if (Interact.IsOpen("WKSPlanetSelect")) return Interact.Ready("WKSPlanetSelect") != null ? CruiserWindow.Picker : CruiserWindow.Blocked;
        if (Interact.IsOpen("SelectString") || Interact.IsOpen("SelectIconString"))
            return Interact.Menu() is { Count: > 0 } ? CruiserWindow.Menu : CruiserWindow.Blocked;
        return Interact.IsOpen("Talk") ? CruiserWindow.Talk : CruiserWindow.None;
    }

    private static bool ChangingArea => Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.BetweenAreas51];

    private void Warping()
    {
        if (ChangingArea) { Landed(); return; }
        if (Game.Cosmic.CurrentPlanet == target) { step = Step.Done; Status = "On " + target.Name(); return; }
        if (DateTime.UtcNow >= deadline) { Fail(L($"The flight to {target.Name()} didn't start.")); return; }
        if (!AnswerTravel()) Wait(0.5);
    }

    /// <summary>
    /// The flight's questions: "Travel to the selected destination?" (Addon 17015) and the one about the destination's
    /// instances (17016). The aetheryte's own entries are a menu; no other Yes/No belongs to the trip.
    /// </summary>
    public static readonly uint[] TravelQuestionRows = { 17015, 17016 };

    private static readonly Lazy<System.Collections.Generic.IReadOnlyList<Core.Logic.Text.QuestionShape>> TravelQuestions = new(() => Questions.Addon(TravelQuestionRows));

    /// <summary>Yes to the flight's question; any other Yes/No is left for the player and the trip stops with the reason. True when a Yes/No was up.</summary>
    private bool AnswerTravel()
    {
        switch (Questions.Answer(TravelQuestions.Value))
        {
            case QuestionAnswer.Answered: Wait(1); return true;
            case QuestionAnswer.Held: Wait(0.3); return true;
            case QuestionAnswer.NotOurs: Fail(L($"Stopped the trip: {Questions.NotOursReason}.")); return true;
            case QuestionAnswer.Unclickable: Fail(L($"Stopped the trip: {Questions.UnclickableReason}.")); return true;
            default: return false;
        }
    }

    private void Fail(string why)
    {
        DebugLog.Write("travel", $"[!] planet trip to {target.Name()}: {why}");
        StopTravel();
        Failure = why;
        step = Step.Failed;
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);

    /// <summary>"Travel to Phaenna" (the aetheryte's entry for a planet, in the client language).</summary>
    private static string BurrowText(Planet p) => Text("transport/AetheryteBestwaysBurrow", 1 + (uint)p) is { Length: > 0 } t ? t : L($"Travel to {p.Name()}");

    /// <summary>Cruisingway's "Travel to another cosmic exploration area".</summary>
    private static string CruiserText => Text("custom/009/CtsWksEntrance_00921", 18) is { Length: > 0 } t ? t : L("another cosmic exploration area");

    private static string Text(string sheet, uint row)
    {
        try
        {
            var s = Services.Data.Excel.GetSheet<RawRow>(Dalamud.Utility.ClientLanguageExtensions.ToLumina(Services.Data.Language), sheet);
            return s.GetRowOrDefault(row)?.ReadStringColumn(1).ExtractText().Trim().TrimEnd('.') ?? "";
        }
        catch (Exception e)
        {
            Services.Log.Debug("Couldn't read {Sheet}: {Message}", sheet, e.Message);
            return "";
        }
    }
}
