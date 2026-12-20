using System.Linq;
using Provenance.Core;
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
    private readonly CoreContext core;
    private readonly CosmicModule module;

    public CosmicReport(CoreContext core, CosmicModule module)
    {
        this.core = core;
        this.module = module;
    }

    public int Order => 40;
    public string What => "Cosmic Exploration's part";

    public void Write(ReportWriter r)
    {
        r.Part("Cosmic Exploration", () =>
        {
            var cosmic = core.Config.Cosmic;
            if (cosmic.Classes.Count > 0 || module.Loop.Lines.Count > 0)
            {
                r.Section("Cosmic Exploration");
                r.Line($"Planet {(cosmic.Planet < 0 ? "where you are" : ((Planet)cosmic.Planet).ToString())} (on {Game.Cosmic.CurrentPlanet?.ToString() ?? "none"}), "
                       + $"classes {string.Join("/", cosmic.Classes.Select(ClassJobs.Abbreviation))}, goal {cosmic.Goal} {(cosmic.Goal == CosmicGoal.Cosmocredits ? cosmic.CreditsTarget.ToString() : "")}, "
                       + $"time limit {cosmic.TimeLimitMinutes} min, extras {cosmic.Extras}, shopping {cosmic.Shopping.Count}, consumables {cosmic.UseConsumables}, missions learned {cosmic.Records.Count}");
                r.Line($"Loop: {(module.Loop.Active ? "running" : "idle")}, {module.Loop.Status}; mission under way {Game.Cosmic.ActiveMission}, score {Game.Cosmic.Score}, rank {Game.Cosmic.Rank}");
                if (Game.Cosmic.ActiveMission is var under and not 0 && core.Plans.Catalog?.Cosmic().Mission(under) is { IsOwnMission: true } gm)
                    r.Line($"{(gm.IsFisherMission ? "Fisher" : "Gatherer")} mission {gm.Id}: {gm.Goal}, gold {gm.Gold}, time left {Game.Cosmic.GameSecondsLeft(gm.TimeLimitSeconds)?.ToString("0") ?? "?"} s by the game's timer, "
                           + $"collected {Game.Cosmic.Collected.Total}/{Game.Cosmic.Collected.Individual}");
                foreach (var l in module.Loop.DescribeGathering()) r.Line(l);
                // Each class's cosmic tool and class score, for the tool and score goals.
                if (CosmicResearch.Loaded)
                    for (uint job = 8; job <= 18; job++)
                        if (CosmicResearch.Tool(job) is { } t)
                            r.Line($"Class {job}: tool stage {t.Held} (open up to {t.Unlocked}), research [{string.Join(",", t.Current)}], score {CosmicResearch.Score(job)}, weight {cosmic.Weight(job)}");
                // The stats missions are judged with (the last character check), so a mission short of gold can be solved again offline.
                foreach (var job in cosmic.Classes.Where(ClassJobs.IsCrafter))
                    if (core.Plans.Profile?.Job(job) is { Stats.Length: >= 3 } p)
                        r.Line($"{ClassJobs.Abbreviation(job)} judged with level {p.Level}, Craftsmanship {p.Stats[0]}, Control {p.Stats[1]}, CP {p.Stats[2]}, Manipulation {p.Manipulation}, source {p.Source}");
                foreach (var e in module.Loop.Lines.Reverse().Take(25)) r.Line($"{e.At.ToLocalTime():HH:mm:ss} {(e.Problem ? "[!] " : "")}{e.Text}");
            }
        });
    }
}
