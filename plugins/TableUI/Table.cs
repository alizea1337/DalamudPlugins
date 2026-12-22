using Dalamud.Configuration;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Component.GUI;
using TableUI.Logic;

namespace TableUI;

[Serializable]
public sealed class Preferences : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public bool Light;
    public bool Compact;
    public bool Autoplay;
    public bool Highlight = true;
    /// <summary>The highlight closes in, glows and breathes; off: it stands still.</summary>
    public bool Animate = true;
    public int Language;
    public int DoraMode;
    /// <summary>Tenpai: seconds the look-ahead may think per decision; 0 leaves it to the engine alone.</summary>
    public int ThinkSeconds = 10;
    /// <summary>The Duty Finder entry (ContentFinderCondition row) the Queue card registers for; 0 for the first offered.</summary>
    public uint QueueRow;
    /// <summary>Register for the same entry again when a match that followed this plugin's queue ends.</summary>
    public bool Requeue;
    /// <summary>Gambit: the NPC tour challenges only while the fee leaves at least this much MGP.</summary>
    public uint KeepMgp = 10_000;
}

internal abstract class Table(IGameGui gui, string addonName)
{
    public Preferences Settings { get; set; } = new();
    private TurnGate gate = new();
    public bool Active { get; private set; }
    public bool Manual { get; private set; }
    public abstract string Name { get; }
    /// <summary>The boxed letter of the plugin's server info bar entry.</summary>
    public abstract Dalamud.Game.Text.SeIconChar Mark { get; }
    /// <summary>What the table runs beyond a match (Gambit's NPC tour), for the server info bar; null when nothing.</summary>
    public virtual string? Busy(Panel ui) => null;
    public abstract string[] Pages(Panel ui);
    /// <summary>A FontAwesome glyph per page for the sidebar, in the order of <see cref="Pages"/>.</summary>
    public virtual Dalamud.Interface.FontAwesomeIcon[] PageIcons => [];
    public abstract void Draw(Panel ui, int page);
    public abstract void Highlight();
    public virtual void Options(Panel ui) { }
    /// <summary>The bug report's part about the table: what was read and decided, from fields kept by Observe (ids, numbers, states only).</summary>
    public virtual void Report(ReportText report) { }
    /// <summary>Marks this plugin's compressed bug report ("TEN1:"); a later format gets a new tag.</summary>
    public abstract string ReportTag { get; }
    /// <summary>Milliseconds the current match has run (it stops at the result); null outside a match.</summary>
    public virtual long? MatchTime(long now) => null;
    /// <summary>The game's windows, for a table that looks at another window than its own.</summary>
    protected IGameGui Gui => gui;
    /// <summary>The Gold Saucer mode this table unlocks and queues for.</summary>
    public abstract Mode Mode { get; }
    /// <summary>The unlock and queue cards' state, refreshed by the host every tick; null before the first.</summary>
    public SaucerState? Saucer { get; set; }
    /// <summary>Hands a card's request to the host, which carries it out on the next framework tick.</summary>
    public Action<SaucerIntent> Act { get; set; } = _ => { };
    /// <summary>
    /// Switches autoplay off as /stop does (re-queueing disarmed too), for a table that saw its input go wrong; the reason
    /// (English, German) goes to the player in chat.
    /// </summary>
    public Action<string, string> Halt { get; set; } = (_, _) => { };
    protected abstract unsafe void Observe(AtkUnitBase* addon, long now, bool auto);
    protected abstract void Clear();
    protected virtual void Refresh(long now) { }
    protected virtual void EndMatch() { }
    /// <summary>Ends anything the table runs on its own beyond the match (the stop command, a fault, unloading). Framework thread.</summary>
    public virtual void Stop() { }

    public void Reset()
    {
        Clear();
        EndMatch();
        Active = Manual = false;
        gate = new();
    }

    public unsafe void Tick(long now, bool auto)
    {
        Refresh(now);
        var addon = (AtkUnitBase*)gui.GetAddonByName(addonName).Address;
        if (gate.Detached(addon != null, now)) { Reset(); return; }
        if (addon == null || !addon->IsVisible || !addon->IsReady || addon->RootNode == null)
        {
            if (Active)
            {
                Clear();
                gate.HandOver();
            }
            Active = Manual = false;
            return;
        }
        Active = true;
        Manual = false;
        Observe(addon, now, auto && addon->NumBlockingAddons == 0 && !addon->ShouldIgnoreInputs());
    }

    internal static unsafe bool SceneClear()
    {
        var framework = EventFramework.Instance();
        return framework != null && framework->EventSceneModule.TaskManager.Tasks.LongCount == 0;
    }

    protected bool MayAct(long stage, long now, bool auto, long? snapshot = null)
    {
        if (!auto) return false;
        var act = gate.Take(stage, now, SceneClear(), snapshot);
        if (gate.Stalled(now)) HandOver();
        return act;
    }

    /// <summary>An input the window seems not to have taken may go out once more (<see cref="TurnGate.Again"/>).</summary>
    protected bool MayRepeat(long stage, long now) => SceneClear() && gate.Again(stage, now);

    /// <summary>The player keeps the input back for now: the gate's time for it starts anew afterwards.</summary>
    protected void Pause() => gate.Pause();

    protected bool BeginTurn(long id)
    {
        Manual = !gate.Begin(id);
        return !Manual;
    }

    protected void HandOver()
    {
        gate.HandOver();
        Manual = true;
    }
}
