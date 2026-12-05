using System;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Logic;

internal enum CruiserWindow { None, Talk, Menu, Picker, Blocked }
internal enum CruiserAction { Wait, Dismount, Interact, AdvanceTalk, SelectTravel, SelectPlanet }

/// <summary>Boarding one flight with Cruisingway, from the end of the walk until the destination picker opens.</summary>
internal sealed class CruiserBoarding
{
    private enum Stage { Contact, Dialogue, AwaitPicker }

    private Stage stage;
    private DateTime nextAttempt;
    private DateTime deadline;
    private int accepted;
    private bool actorAccepted;
    public ulong Actor { get; private set; }

    public void Arrive(DateTime now)
    {
        stage = Stage.Contact;
        nextAttempt = now.AddSeconds(0.5); // let the character finish stopping
        deadline = now.AddSeconds(25);
        accepted = 0;
        actorAccepted = false;
        Actor = 0;
    }

    public bool Expired(DateTime now) => now >= deadline;

    public string TimeoutReason => stage switch
    {
        Stage.AwaitPicker => L("Cruisingway's planet list didn't open in time."),
        Stage.Dialogue => L("Cruisingway's dialogue didn't finish in time."),
        _ => L("Couldn't open Cruisingway's dialogue in time."),
    };

    public void ResumeAfter(TimeSpan pause)
    {
        deadline += pause;
        nextAttempt += pause;
    }

    public CruiserAction Next(DateTime now, CruiserWindow window, bool sceneBusy, bool occupied, bool mounted,
        ulong sceneActor, ulong targetActor)
    {
        if (window != CruiserWindow.None)
        {
            if (window == CruiserWindow.Blocked || !OwnsWindow(window, sceneActor, targetActor)) return CruiserAction.Wait;
            if (stage == Stage.Contact)
            {
                stage = Stage.Dialogue;
                deadline = now.AddSeconds(15);
            }
            // Talk advances through its button. The menu and picker send events and must wait for the scene.
            if (window == CruiserWindow.Talk) return CruiserAction.AdvanceTalk;
            if (sceneBusy) return CruiserAction.Wait;
            if (window == CruiserWindow.Picker) return CruiserAction.SelectPlanet;
            if (stage == Stage.AwaitPicker) return CruiserAction.Wait;
            stage = Stage.AwaitPicker;
            deadline = now.AddSeconds(15);
            return CruiserAction.SelectTravel;
        }

        if (stage != Stage.Contact || sceneBusy || occupied || now < nextAttempt || accepted >= 6) return CruiserAction.Wait;
        nextAttempt = now.AddSeconds(1.2);
        return mounted ? CruiserAction.Dismount : CruiserAction.Interact;
    }

    public void Attempted(DateTime now, ulong actor, bool sent)
    {
        if (Actor != actor) actorAccepted = false;
        Actor = actor;
        if (!sent) return; // the interaction guard may still be walking nearer
        actorAccepted = true;
        accepted++;
        nextAttempt = now.AddSeconds(4);
        if (deadline < nextAttempt) deadline = nextAttempt;
    }

    private bool OwnsWindow(CruiserWindow window, ulong sceneActor, ulong targetActor)
    {
        if (Actor == 0) return false;
        if (HasActor(sceneActor)) return sceneActor == Actor;
        if (HasActor(targetActor)) return actorAccepted && targetActor == Actor;
        // After our travel entry is selected the game can clear both IDs as the picker opens.
        return stage == Stage.AwaitPicker && window == CruiserWindow.Picker;
    }

    private static bool HasActor(ulong id) => id is not (0 or 0xE0000000);
}
