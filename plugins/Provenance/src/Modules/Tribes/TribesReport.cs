using System.Linq;
using Provenance.Core;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Modules.Tribes.Data;
using Provenance.Modules.Tribes.Game;

namespace Provenance.Modules.Tribes;

/// <summary>
/// The allied societies' part of the bug report: the day as the game has it with every society, the run with the
/// plan it goes by (or would) and its log, and the enemies of the society quests in the journal.
/// </summary>
internal sealed class TribesReport : IReportSection
{
    private readonly CoreContext core;
    private readonly TribesModule module;

    public TribesReport(CoreContext core, TribesModule module)
    {
        this.core = core;
        this.module = module;
    }

    public int Order => 30;
    public string What => "The allied societies' part";

    public void Write(ReportWriter r)
    {
        if (core.Plans.Catalog?.Tribes() is not { Tribes.Count: > 0 } tribes) return;

        r.Part("Tribes", () =>
        {
            r.Section("Tribes");
            var ready = Game.Tribes.Ready;
            r.Line($"State from the game: {(ready ? "yes" : "no")}, seed {Game.Tribes.Seed}, {Game.Tribes.AllowancesLeft} of {Game.Tribes.DailyAllowance} allowances left, "
                   + $"day {Game.Tribes.DayNumber}, resets {Game.Tribes.NextReset:yyyy-MM-dd HH:mm}");
            var t = core.Config.Tribes;
            r.Line($"Settings: goal {t.Goal?.ToString() ?? "automatic"}, left out [{string.Join(",", t.LeftOut)}], pause for cutscenes {t.PauseForCutscenes}, leave out /say {t.LeaveOutSay}, hand in losing tomestones {t.HandInLosingTomestones}, allow losing seals at full reputation {t.HandInLosingSeals}, log unrecognised questions {t.LogUnrecognisedQuestions}");
            if (ready)
            {
                var accepted = Game.Tribes.Accepted(tribes);
                var slots = Game.Tribes.DailySlots();
                r.Line($"Today's slots: [{string.Join(", ", slots.Select(x => $"{x.Row - 0x10000}{(x.Done ? " done" : "")}"))}]");
                foreach (var a in accepted)
                    r.Line($"In the journal: {a.Quest.Number} \"{a.Quest.Name}\" ({a.Quest.Kind}), step {a.Sequence}, taken as {ClassJobs.Abbreviation(a.AcceptClassJob)}{(a.Leftover ? ", LEFT OVER from before the reset" : "")}");
                foreach (var society in tribes.Tribes)
                {
                    var day = Game.Tribes.Today(tribes, society, accepted, slots);
                    if (!day.Unlocked)
                    {
                        r.Line($"{society.Id} {society.Name}: locked");
                        continue;
                    }
                    r.Line($"{society.Id} {society.Name}: rank {day.Rank}{(day.RankedUpToday ? " (ranked up today)" : "")}, reputation {day.Value}/{day.Needed}{(day.BarFull ? ", bar full" : "")}{(day.Allied ? ", allied" : "")}, taken today {day.Taken}");
                    foreach (var g in day.Givers.Where(g => g.Offers.Count > 0))
                    {
                        var check = Game.Tribes.Matches(g.Giver.NpcId) switch { true => "matches the game", false => "DIFFERS from the game", _ => "not checked" };
                        r.Line($"  giver {g.Giver.NpcId}: offers [{string.Join(", ", g.Offers.Select(o => $"{o.Quest.Number} {o.State}{(o.AcceptedAs != 0 ? " " + ClassJobs.Abbreviation(o.AcceptedAs) : "")}"))}], taken {g.Taken}, {check}");
                    }
                }
            }
        });

        r.Part("The Tribes run", () =>
        {
            // The run: its state, the plan it goes by (or would), the stepper, and its log.
            r.Section("Tribes run");
            var ready = Game.Tribes.Ready;
            var loop = module.Loop;
            foreach (var l in loop.Describe()) r.Line(l);
            var tribePlan = loop.Active ? loop.Plan : ready ? module.Planning.Build() : Logic.TribePlan.Empty;
            r.Line($"Plan{(loop.Active ? "" : " (if started now)")}: goal {tribePlan.Goal}, {tribePlan.Allowances} allowances, {tribePlan.ToAccept} to accept, {tribePlan.Count} in all"
                   + (tribePlan.Blocked != null ? $"; no new dailies: {tribePlan.Blocked}" : ""));
            foreach (var v in tribePlan.Visits)
                r.Line($"- {v.Tribe.Name}, giver {v.Giver.NpcId}, as {ClassJobs.Abbreviation(v.ClassJob)}: "
                       + string.Join("; ", v.Quests.Select(q => $"{q.Quest.Number}{(q.Accepted ? $" in the journal as {ClassJobs.Abbreviation(q.ClassJob)}" : "")}{(q.Leftover ? " (left over)" : "")}"
                                                                + (q.Crystals.Count > 0 ? $", crystals {string.Join("+", q.Crystals.Select(c => $"{c.Amount}x{c.ItemId}"))}" : ""))));
            foreach (var l in tribePlan.LeftOut) r.Line($"  left out {l.Quest.Number} ({l.Tribe.Name}): {l.Reason}");
            foreach (var n in tribePlan.Notices) r.Line($"  notice {n.Tribe.Name}: {n.Text}");
            foreach (var e in loop.Lines.Reverse().Take(25)) r.Line($"{e.At:HH:mm:ss} {(e.Problem ? "[!] " : "")}{e.Text}");
        });

        r.Part("The society quests' enemies", () =>
        {
            // The society quests in the journal that fight: their enemy data, and the mobs around with what the
            // run's enemy filter makes of each, as the hand watch saw them at its last look (half a second old at
            // most while it's on; "nothing seen yet" otherwise). Nothing is asked of a quest's script from here:
            // the report is written from the window's draw. A report made next to them shows whether the filter holds.
            var lines = QuestWatch.DescribeEnemies();
            if (lines.Count == 0) return;
            r.Section("Quest enemies (allied society quests in the journal)");
            foreach (var l in lines) r.Line(l);
        });
    }
}
