using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI.Pages;

/// <summary>
/// Getting unstuck, trades from other players, other automation plugins (paused, or a run steps aside), the tripwire
/// (being moved, players around), and limits that keep a run from going too far.
/// </summary>
internal sealed class SecurityPage : Page
{
    public SecurityPage(CoreContext core) : base(core) { }

    public override string Title => L("Security");
    public override FontAwesomeIcon Icon => FontAwesomeIcon.ShieldAlt;

    public override (string Text, Vector4 Color)? Status => (L("Changes are saved as you make them"), Palette.TextFaint);

    public override void Draw()
    {
        var s = Ui.S;
        var c = Config.Security;
        var w = MathF.Min(Ui.RemainingWidth(), 720 * s);
        Ui.Heading(L("Security"), L("How a run gets itself out of trouble, what it refuses, and where it stops."));

        // Unstuck
        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(L("Getting unstuck"));
        Ui.Wrapped(L("Applies to all of Provenance's walking and flying: gathering nodes, vendors, exchanges, bells, monsters and inns."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        var v = c.AdvancedUnstuck;
        if (Ui.Checkbox(L("Advanced unstuck"), ref v, L("Stuck once: find another path. Twice: jump and back off. Three times: side-step to a nearby spot. Then teleport to the zone's aetheryte, and only then give up. Off: find another path, teleport, give up.")))
        { c.AdvancedUnstuck = v; Save(); }
        Slider(L("Stuck after"), "##stuck", c.StuckSeconds, 3, 30, L("%d seconds without progress"), x => c.StuckSeconds = x,
            L("How long the character may go without getting closer before the run counts it as stuck."));
        Ui.EndCard();

        // Trades
        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(L("Trades"));
        Ui.Wrapped(L("A trade window another player opens is cancelled straight away and noted in the run log and chat, so nothing changes hands while a run moves items around."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        SettingRows.Trades(Context);
        Ui.EndCard();

        // Other plugins: YesAlready and TextAdvance paused while a run works, and what each loaded one is doing
        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(L("Other plugins"));
        Ui.Wrapped(L("Plugins that click through the game's windows or play by themselves get in a run's way."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        SettingRows.PauseOtherPlugins(Context);
        SettingRows.OtherPluginStatuses(c.PauseOtherPlugins);
        Ui.EndCard();

        // Away from keyboard: the game's inactivity timers while a run works
        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(L("Away from keyboard"));
        Ui.Wrapped(L("The game counts only your own keys, clicks and buttons as activity, never what Provenance does for you."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        var active = c.StayActiveDuringRuns;
        if (Ui.Checkbox(L("Stay active during runs"), ref active, L("While a run is working or Provenance is moving you, it keeps the game from marking you away from keyboard (AFK) or logging you out for inactivity. When you stop the run, the game's own AFK timer applies as normal. Your own /afk is never changed.")))
        { c.StayActiveDuringRuns = active; Save(); }
        Ui.EndCard();

        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(L("Interrupted runs"));
        var recovery = Config.Recovery.Enabled;
        if (Ui.Checkbox(L("Keep progress for review"), ref recovery,
                L("Save order targets, starting counts and any unconfirmed vendor purchase, Grand Company hand-in or custom delivery for this character. Review them on the Run page after an interruption."),
                enabled: !Context.Activities.AnyActive))
        {
            Config.Recovery.Enabled = recovery;
            Save();
        }
        Ui.EndCard();

        // Tripwire: being moved and players around
        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(L("Tripwire"));
        Ui.Wrapped(L("While a run or the Cosmic loop works, any of these stops everything at once: walking, flying, gathering, fishing and even a craft under way. The chat says what set it off. Your own teleports and your party never count."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        SettingRows.Tripwire(Context);
        Ui.EndCard();

        // Limits
        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(L("Limits for a run"));
        Ui.Wrapped(L("A run stops itself when it reaches one of these. 0 means no limit."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        SettingRows.GilLimit(Context);
        SettingRows.TimeLimit(Context);
        Slider(L("Knock-outs"), "##ko", c.MaxKnockOuts, 0, 10, c.MaxKnockOuts == 0 ? L("stop at the first") : L("get back up %d times"), x => c.MaxKnockOuts = x,
            L("How many times the character gets back up after being knocked out before the run stops."));
        SettingRows.FreeSlots(Context);
        Ui.Wrapped(L("The time limit waits for the item being crafted, so no materials are lost."), Palette.TextMuted);
        Ui.EndCard();
    }

    /// <param name="text">What it means, for the search (the page shows the slider's own words).</param>
    private void Slider(string label, string id, int value, int min, int max, string format, Action<int> set, string text)
        => SettingRows.Slider(Context, label, id, value, min, max, format, x => { set(x); Save(); }, text);

    private void Save()
    {
        Config.Save();
        Game.Travel.AdvancedUnstuck = Config.Security.AdvancedUnstuck;
        Game.Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(Config.Security.StuckSeconds, 3, 30));
    }
}
