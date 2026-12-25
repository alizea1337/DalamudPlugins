using System;
using System.Collections.Generic;
using Provenance.Core.Data;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Game;

internal sealed record ActionEvidence(PendingAction Action, int Held, uint Job, RequestEvidence Request);

/// <summary>Save before the action. Only its worker may confirm it in this session. After reload the player decides.</summary>
internal sealed class ActionReview(CoreContext core) : IFrameObserver
{
    private readonly Dictionary<ActionKind, Func<PendingAction, RequestEvidence>> readers = new();
    private ActionJournal Journal => core.Config.Recovery;
    private object? worker;
    private PendingAction? live;
    private DateTime nextRead;

    private static ulong Character => Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded
        ? Services.PlayerState.ContentId : 0;
    public ulong Owner { get; private set; }
    public PendingAction? Pending => Journal.For(Owner);
    public ActionEvidence? Evidence { get; private set; }
    public string? Blocker => Pending != null ? L("Check the last purchase or hand-in on the Run page first.") : null;

    public static string CouldNotRecord => L("Couldn't save this action. Check the Run page before trying again.");

    public void Register(ActionKind kind, Func<PendingAction, RequestEvidence> read) => readers[kind] = read;

    public bool Record(object source, ActionKind kind, uint item, long quantity, int before, long gil = 0,
        bool highQuality = false, uint client = 0, uint job = 0, int used = 0, long reset = 0, string? activity = null)
    {
        if (!Journal.Enabled) return Pending == null;
        if (!Services.Framework.IsInFrameworkUpdateThread || Owner == 0 || Owner != Character || !Stock.BagsReady()) return false;
        var action = new PendingAction(kind, item, quantity, before, GameState.CurrentJob, GameState.ServerTime(),
            gil, highQuality, client, job, used, reset) { Activity = activity };
        if (!Journal.TryRecord(Owner, action)) return false;
        core.Config.Save();
        worker = source;
        live = action;
        return true;
    }

    public bool StillPending(object source, PendingAction action) =>
        Services.Framework.IsInFrameworkUpdateThread && Owner == Character && ReferenceEquals(worker, source)
        && Journal.IsPending(Owner, action);

    public void Confirm(object source)
    {
        if (live == null || !ReferenceEquals(worker, source) || Owner != Character) return;
        if (Journal.Resolve(Owner, live)) core.Config.Save();
        live = null;
        worker = null;
    }

    public void Observe()
    {
        if (Owner != Character)
        {
            Owner = Character;
            Evidence = null;
            live = null;
            worker = null;
            nextRead = default;
        }
        if (Pending is not { } pending || core.Activities.AnyActive)
        {
            Evidence = null;
            return;
        }
        if (DateTime.UtcNow < nextRead) return;
        nextRead = DateTime.UtcNow.AddSeconds(1);
        Evidence = Check(pending);
    }

    private ActionEvidence? Check(PendingAction action)
    {
        if (GameState.AreaLoads.Loading || GameState.CurrentJob == 0 || !Stock.BagsReady()) return null;
        var count = action.Kind switch
        {
            ActionKind.Company => GameState.BagCount(action.Item, action.HighQuality),
            ActionKind.Delivery or ActionKind.Appraisal => GameState.Collectables(action.Item).Count,
            _ => GameState.ReceivedCount(action.Item),
        };
        var request = RequestEvidence.Unknown;
        if (readers.TryGetValue(action.Kind, out var read))
            request = action.SameAllowance(GameState.ServerTime()) ? read(action) : RequestEvidence.Reset;
        return new(action, count, GameState.CurrentJob, request);
    }

    public void Acknowledge(ActionEvidence reviewed)
    {
        if (core.Activities.AnyActive || Owner != Character || !ReferenceEquals(Pending, reviewed.Action)
            || Check(reviewed.Action) != reviewed) return;
        if (Resolve(reviewed.Action)) core.Config.Save();
    }

    // The activity saves the resolution together with its own run state.
    public bool Resolve(string activity, PendingAction action) => action.Activity == activity && Resolve(action);

    private bool Resolve(PendingAction action)
    {
        if (core.Activities.AnyActive || Owner != Character || !Journal.Resolve(Owner, action)) return false;
        live = null;
        worker = null;
        Evidence = null;
        return true;
    }
}
