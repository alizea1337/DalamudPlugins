using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Relics.Logic;

internal enum AchievementLine { Luminary, BlessedKeep, BlessedKing, Resplendent }
internal sealed record AchievementCounter(uint Id, uint Current, uint Max);
internal sealed record ToolProgress(bool Complete, uint? Current, uint? Required, bool? Unclaimed);
// The client has a single progress slot. Time in another activity or the game's window
// does not use up the page's read budget. A timed-out request is not repeated on this visit.
internal sealed class AchievementRequests
{
    private readonly HashSet<uint> asked = [];
    private readonly HashSet<uint> interrupted = [];
    private ulong owner;
    private long until, deadline;
    internal uint Pending { get; private set; }

    internal bool ResetFor(ulong character, bool tracking)
    {
        var next = tracking ? character : 0;
        if (owner == next) return false;
        owner = next;
        asked.Clear();
        interrupted.Clear();
        Pending = 0;
        until = 0;
        return true;
    }

    internal void Pause(long now)
    {
        if (Pending != 0 && interrupted.Add(Pending)) asked.Remove(Pending);
        Pending = 0;
        until = now + 45000;
    }

    internal bool CanRequest(uint id, long now)
    {
        if (until == 0) until = now + 45000;
        return owner != 0 && Pending == 0 && now < until && !asked.Contains(id);
    }

    internal void Sent(uint id, long now)
    {
        Pending = id;
        asked.Add(id);
        deadline = now + 3000;
    }

    internal bool Waiting(long now)
    {
        if (now >= deadline) Received();
        return Pending != 0;
    }

    internal void Received() => Pending = 0;
}

internal sealed record ToolAchievement(uint Job, AchievementLine Line, uint Id, IReadOnlyList<uint> Milestones)
{
    internal static IReadOnlyList<ToolAchievement> All { get; } = Catalogue().ToArray();

    private static IEnumerable<ToolAchievement> Catalogue()
    {
        for (uint job = 8; job <= 18; ++job)
        {
            var id = job < 16 ? 142 + 6 * (job - 8) : 203 + 37 * (job - 16);
            // Five crafting bands or the five gathering bands in each of three regions.
            var bands = job < 16 ? Enumerable.Range((int)id - 5, 5)
                : Enumerable.Range(0, 3).SelectMany(region => Enumerable.Range((int)id - 18 + 6 * region, 5));
            yield return new(job, AchievementLine.Luminary, id, bands.Select(i => (uint)i).ToArray());
            yield return new(job, AchievementLine.BlessedKeep, 1721 + job - 8, []);
            yield return new(job, AchievementLine.BlessedKing, 2166 + job - 8, []);
            if (job >= 16) yield return new(job, AchievementLine.Resplendent, 2830 + job - 16, []);
        }
    }

    internal ToolProgress Read(Func<uint, bool> done, AchievementCounter? counter, bool? claimed)
    {
        if (done(Id)) return new(true, null, null, !claimed);
        if (Milestones.Count > 0) return new(false, (uint)Milestones.Count(done), (uint)Milestones.Count, null);
        return counter is { Max: > 0 } && counter.Id == Id && counter.Current <= counter.Max
            ? new(false, counter.Current, counter.Max, null) : new(false, null, null, null);
    }
}
