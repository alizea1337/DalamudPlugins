using System.Linq;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Modules.Cosmic.Data;
using Provenance.Modules.Cosmic.Game;
using Provenance.Modules.Cosmic.Logic;

namespace Provenance.Modules.Cosmic;

/// <summary>
/// Cosmic Exploration's part of the bug report: the settings, the loop and the mission under way, each class's tool
/// and score, and the loop's log.
/// </summary>
internal sealed class CosmicReport : IReportSection
{
    private readonly Plugin plugin;

    public CosmicReport(Plugin plugin) => this.plugin = plugin;

    public int Order => 40;

    public void Write(ReportWriter r)
    {
        r.Part("Cosmic Exploration", () =>
        {
            var cosmic = plugin.Config.Cosmic;
            if (cosmic.Classes.Count > 0 || plugin.CosmicLoop.Lines.Count > 0)
            {
                r.Section("Cosmic Exploration");
                r.Line($"Planet {(cosmic.Planet < 0 ? "where you are" : ((Planet)cosmic.Planet).ToString())} (on {Game.Cosmic.CurrentPlanet?.ToString() ?? "none"}), "
                       + $"classes {string.Join("/", cosmic.Classes.Select(ClassJobs.Abbreviation))}, goal {cosmic.Goal} {(cosmic.Goal == CosmicGoal.Cosmocredits ? cosmic.CreditsTarget.ToString() : "")}, "
                       + $"time limit {cosmic.TimeLimitMinutes} min, extras {cosmic.Extras}, shopping {cosmic.Shopping.Count}, consumables {cosmic.UseConsumables}, missions learned {cosmic.Records.Count}");
                r.Line($"Loop: {(plugin.CosmicLoop.Active ? "running" : "idle")}, {plugin.CosmicLoop.Status}; mission under way {Game.Cosmic.ActiveMission}, score {Game.Cosmic.Score}, rank {Game.Cosmic.Rank}");
                if (Game.Cosmic.ActiveMission is var under and not 0 && plugin.Plans.Catalog?.Cosmic().Mission(under) is { IsGatherMission: true } gm)
                    r.Line($"Gatherer mission {gm.Id}: {gm.Goal}, gold {gm.Gold}, time left {Game.Cosmic.GameSecondsLeft(gm.TimeLimitSeconds)?.ToString("0") ?? "?"} s by the game's timer, "
                           + $"collected {Game.Cosmic.Collected.Total}/{Game.Cosmic.Collected.Individual}");
                foreach (var l in plugin.CosmicLoop.DescribeGathering()) r.Line(l);
                // Each class's cosmic tool and class score, for the tool and score goals.
                if (CosmicResearch.Loaded)
                    for (uint job = 8; job <= 18; job++)
                        if (CosmicResearch.Tool(job) is { } t)
                            r.Line($"Class {job}: tool stage {t.Held} (open up to {t.Unlocked}), research [{string.Join(",", t.Current)}], score {CosmicResearch.Score(job)}, weight {cosmic.Weight(job)}");
                foreach (var e in plugin.CosmicLoop.Lines.Reverse().Take(25)) r.Line($"{e.At:HH:mm:ss} {(e.Problem ? "[!] " : "")}{e.Text}");
            }
        });
    }
}
