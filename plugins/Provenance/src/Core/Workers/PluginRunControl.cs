using System.Collections.Generic;
using Provenance.Core.Game;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>
/// Another plugin's pause, resume and stop of the activity under way (<c>Provenance.Run.Pause</c>, <c>Resume</c>, <c>Stop</c>), and
/// what it may read of it (<c>Provenance.Run.IsBusy</c>, <c>Current</c>). The requests go the way the activity's own buttons go
/// (<see cref="IActivity.PauseFor"/>, <see cref="IActivity.ResumeFor"/>, <see cref="IActivity.Stop"/>), with the requester's name in
/// its log and the chat; only the plugin that paused it may resume it (<see cref="RunPauseClaim"/>). The rules decide from the last
/// frame's view (<see cref="RunRequests"/>), and again on the framework thread when the request is carried out. Any thread may call
/// <see cref="Request"/>, <see cref="Busy"/> and <see cref="CurrentText"/>; the rest runs on the framework thread.
/// </summary>
internal sealed class PluginRunControl : IFrameObserver
{
    /// <summary>Requests waiting for the next frame at most; more are refused.</summary>
    private const int MaxQueued = 8;

    private readonly CoreContext core;
    private readonly object gate = new();
    private readonly List<(RunAsk Ask, string Requester)> queued = new();
    private readonly RunPauseClaim claim = new();
    /// <summary>The last frame's view, with the requests queued since then counted in (under the lock).</summary>
    private RunView view;
    private volatile string currentText = RunRequests.CurrentText(null, false, null);

    public PluginRunControl(CoreContext core) => this.core = core;

    /// <summary>Queues the request for the next frame. False when <see cref="RunRequests.Accepts"/> refuses it.</summary>
    public bool Request(RunAsk ask, string? requester)
    {
        var name = QuestChainRequest.Requester(requester);
        lock (gate)
        {
            if (queued.Count >= MaxQueued || !RunRequests.Accepts(ask, view, name)) return false;
            queued.Add((ask, name));
            // What the request will do counts for the next one this frame: a second pause, or a resume after a stop, is refused.
            view = ask switch
            {
                RunAsk.Pause => view with { PausedBy = name },
                RunAsk.Resume => view with { PausedBy = null },
                _ => view with { Active = false, Working = false },
            };
            return true;
        }
    }

    /// <summary><c>Provenance.Run.IsBusy</c>: an activity is under way (paused counts), as of the last frame.</summary>
    public bool Busy { get { lock (gate) return view.Active; } }

    /// <summary><c>Provenance.Run.Current</c> (<see cref="RunRequests.CurrentText"/>).</summary>
    public string CurrentText => currentText;

    public void Observe()
    {
        List<(RunAsk Ask, string Requester)>? take = null;
        lock (gate)
        {
            if (queued.Count > 0)
            {
                take = new(queued);
                queued.Clear();
            }
        }
        if (take != null)
            foreach (var (ask, requester) in take)
            {
                // One that throws doesn't lose the others, nor the view below.
                try { Carry(ask, requester); }
                catch (System.Exception e) { Services.Log.Error(e, "Carrying out another plugin's run {Ask} failed", ask); }
            }
        var current = core.Activities.Current;
        claim.Observe(current, current != null, current?.Paused == true, current?.Pausing == true);
        var now = ViewOf(current);
        var text = RunRequests.CurrentText(current?.Name, current?.Paused == true, current?.StatusLine);
        lock (gate)
        {
            view = now;
            currentText = text;
        }
    }

    private RunView ViewOf(IActivity? a)
        => a == null ? default : new RunView(a.Active, a.Working, a.Paused, a.Pausing, a.Pausable, claim.ByFor(a));

    private void Carry(RunAsk ask, string requester)
    {
        var a = core.Activities.Current;
        if (a == null || !RunRequests.Accepts(ask, ViewOf(a), requester))
        {
            DebugLog.Write("ipc", $"run {ask} for {requester}: no longer applies ({a?.Name ?? "nothing"} under way)");
            return;
        }
        switch (ask)
        {
            case RunAsk.Pause:
            {
                var text = L($"Paused by {requester}.");
                // Paused or pausing afterwards, or it didn't pause (a stop on its way, for one).
                if (!a.PauseFor(text) || !a.Paused && !a.Pausing) { DebugLog.Write("ipc", $"run pause for {requester}: {a.Name} didn't pause"); return; }
                claim.Paused(a, requester);
                DebugLog.Write("ipc", $"{a.Name} paused for {requester}");
                Services.Chat.Print("[Provenance] " + L($"{requester} paused Provenance. Resume it from its page, or {requester} resumes it."));
                return;
            }
            case RunAsk.Resume:
            {
                var text = L($"Resumed by {requester}.");
                if (!a.ResumeFor(text)) { DebugLog.Write("ipc", $"run resume for {requester}: {a.Name} didn't carry on"); return; }
                claim.Forget();
                DebugLog.Write("ipc", $"{a.Name} resumed for {requester}");
                // Like the pause: another plugin moving Provenance is always said in the chat, whatever the chat setting.
                Services.Chat.Print("[Provenance] " + text);
                return;
            }
            default:
                claim.Forget();
                DebugLog.Write("ipc", $"{a.Name} stopped for {requester}");
                a.Stop(L($"Stopped by {requester}."));
                return;
        }
    }
}
