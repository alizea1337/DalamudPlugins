using System.Linq;
using Provenance.Core;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Modules.Deliveries.Data;
using Provenance.Modules.Deliveries.Run;

namespace Provenance.Modules.Deliveries;

/// <summary>
/// The custom deliveries' part of the bug report: the week as the game has it, every client with this week's
/// requests, the settings, and the run with its log.
/// </summary>
internal sealed class DeliveriesReport : IReportSection
{
    private readonly CoreContext core;
    private readonly DeliveriesModule module;

    public DeliveriesReport(CoreContext core, DeliveriesModule module)
    {
        this.core = core;
        this.module = module;
    }

    public int Order => 20;
    public string What => "The custom deliveries' part";

    public void Write(ReportWriter r)
    {
        var catalog = core.Plans.Catalog;
        r.Part("Custom deliveries", () =>
        {
            if (catalog?.Deliveries() is { Clients.Count: > 0 } deliveries)
            {
                r.Section("Custom deliveries");
                r.Line($"Data from the game: {(Game.Deliveries.Loaded ? "yes" : "no")}, seed {Game.Deliveries.Seed}, bonus row {Game.Deliveries.GuaranteeRow(deliveries.GuaranteeRows)} of {deliveries.GuaranteeRows}, "
                       + $"week {Game.Deliveries.WeekNumber}, {Game.Deliveries.Remaining} of {Game.Deliveries.WeeklyAllowance} left, resets {Game.Deliveries.NextReset:yyyy-MM-dd HH:mm}");
                foreach (var client in deliveries.Clients)
                {
                    var w = Game.Deliveries.Week(deliveries, client);
                    var checkedText = Game.Deliveries.Matches(client.Id) switch { true => "matches the game", false => "DIFFERS from the game", _ => "not checked" };
                    var title = core.Config.Deliveries.Goal == Logic.DeliveryGoal.Achievements && client.TitleGoal is { } target
                        ? $", achievement {target.Id} {module.Titles.Count(client)?.ToString() ?? "unread"}/{target.Required}" : "";
                    r.Line($"{client.Id} {client.Name}: unlocked {Game.Deliveries.QuestDone(client.UnlockQuest)}, level {w.Rank}, satisfaction {w.Satisfaction}/{w.Required}, used {w.Used}/{client.PerWeek}, "
                           + $"requests [{string.Join(", ", w.Requests.Select(q => q == null ? "-" : $"{q.Item.ItemId}{(q.Bonus ? " bonus" : "")}"))}], {checkedText}{title}");
                }
            }

            if (catalog?.Deliveries() is { Clients.Count: > 0 })
            {
                var d = core.Config.Deliveries;
                r.Line($"Settings: goal {DeliveryRun.GoalName(d.Goal)}, left out [{string.Join(",", d.LeftOut)}], prefer craft/gather {d.PreferCraftGather}, "
                       + $"allow scrip loss {d.HandInLosingScrips}, while ranking {d.DeliverAnywayWhileRanking}, pause for cutscenes {d.PauseForCutscenes}, consumables {d.UseConsumables}");
                r.Line($"Run: {(module.Loop.Active ? "running" : "idle")}, {module.Loop.Status}; delivered {module.Loop.Delivered}, planned {module.Loop.Planned}");
                foreach (var e in module.Loop.Lines.Reverse().Take(25)) r.Line($"{e.At.ToLocalTime():HH:mm:ss} {(e.Problem ? "[!] " : "")}{e.Text}");
            }
        });
    }
}
