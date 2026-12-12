using System;
using System.Collections.Generic;

namespace Provenance.Modules.Cosmic.Logic;

public readonly record struct MasteryProgress(int BestStage, bool Unread, bool? Ticked, bool CompletedHere)
{
    public MissionStanding Standing(CosmicMission mission, bool completed = false, bool golded = false)
        => MissionSelection.StandingOf(mission, completed, golded, BestStage, Unread);
}

/// <summary>Reported score targets and explicit Master ticks for each character and mission. Reward estimates stay shared.</summary>
public sealed class CosmicMasteryHistory
{
    private readonly object sync = new();
    public Dictionary<ulong, Dictionary<uint, MasteryProgress>> Characters { get; set; } = new();

    public MasteryProgress For(ulong owner, uint mission)
    {
        if (owner == 0 || mission == 0) return default;
        lock (sync) return Characters.GetValueOrDefault(owner)?.GetValueOrDefault(mission) ?? default;
    }

    internal void Import(ulong owner, uint mission, int stage, bool unread, bool? tick)
        => Update(owner, mission, prior => prior with
        {
            BestStage = Math.Max(prior.BestStage, stage),
            Unread = prior.Unread || (prior.BestStage == 0 && unread),
            Ticked = prior.Ticked ?? (prior.CompletedHere ? null : tick),
        });

    public void SetTick(ulong owner, uint mission, bool on) => Update(owner, mission, progress => progress with { Ticked = on });

    public MasteryProgress Report(ulong owner, CosmicMission mission, int score)
    {
        if (!mission.Mastery || !mission.MasteryStagesKnown) return default;
        var stage = mission.MasteryStage((uint)Math.Max(0, score));
        var full = MissionSelection.ReachedInFull(mission, Tier.None, score);
        return Update(owner, mission.Id, prior => new(Math.Max(stage, prior.BestStage), score <= 0, full ? null : prior.Ticked, prior.CompletedHere || full));
    }

    // The selector can change a tick while a report arrives. Replace the owner's table so a concurrent save keeps a whole reading.
    private MasteryProgress Update(ulong owner, uint mission, Func<MasteryProgress, MasteryProgress> change)
    {
        if (owner == 0 || mission == 0) return default;
        lock (sync)
        {
            var records = Characters.GetValueOrDefault(owner);
            var prior = records?.GetValueOrDefault(mission) ?? default;
            var next = change(prior);
            if (next == prior) return prior;
            var updated = records == null ? new Dictionary<uint, MasteryProgress>() : new(records);
            updated[mission] = next;
            Characters = new(Characters) { [owner] = updated };
            return next;
        }
    }
}
