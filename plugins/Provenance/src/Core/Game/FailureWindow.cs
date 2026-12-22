using System;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using Provenance.Core.Logic.Run;

namespace Provenance.Core.Game;

/// <summary>Closes only the addon observed during this worker's own conversation, while unwinding a failure.</summary>
internal sealed unsafe class FailureWindow(string name)
{
    private ulong actor;
    private FailureWindowCleanup? cleanup;

    public void Reset() { actor = 0; cleanup = null; }
    public void Contacted(ulong id) => actor = id;
    /// <summary>The vendor took a click of this visit.</summary>
    public bool HadContact => actor != 0;
    /// <summary>Who took it (0: nobody yet).</summary>
    public ulong Actor => actor;
    public bool WithActor => actor != 0 && CurrentActor() == actor;

    public bool Open()
    {
        var open = Interact.Ready(name);
        if (open == null) return false;
        cleanup = open->Id != 0 && WithActor ? new(open->Id, actor) : null;
        return true;
    }

    internal static ulong CurrentActor(bool requireEvents = false)
    {
        var events = EventFramework.Instance();
        if (events == null && requireEvents) return 0;
        var scene = events == null ? 0 : events->SceneGameObjectId.Id;
        return scene is 0 or 0xE0000000 ? Services.Targets.Target?.GameObjectId ?? 0 : scene;
    }

    public bool Begin() => cleanup?.Begin(DateTime.UtcNow, Interact.VisibleWindow(name), CurrentActor()) == true;
    public bool Expired => cleanup?.Expired(DateTime.UtcNow) == true;

    public bool Finished(bool otherPurchase = false)
        => cleanup?.Finished(DateTime.UtcNow, Interact.VisibleWindow(name), CurrentActor(), otherPurchase || Scene.Busy,
            () => Interact.Close(name)) ?? true;
}
