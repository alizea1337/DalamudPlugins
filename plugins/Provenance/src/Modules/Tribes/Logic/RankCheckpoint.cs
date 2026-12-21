using System;

namespace Provenance.Modules.Tribes.Logic;

internal readonly record struct RankReading(ulong Character, long Day, int Rank, int Value, int Needed, int MaxRank)
{
    public bool SameDay(ulong character, long day) => character != 0 && Character == character && Day == day;

    /// <summary>
    /// A rank quest under way may go on: on the same day, and past the daily reset while an item is being made or
    /// gathered (<paramref name="making"/>), which would be lost. Never on another character.
    /// </summary>
    public bool MayGoOn(ulong character, long day, bool making) => SameDay(character, making ? Day : day);

    public bool Watch(bool enabled, TribeGoal goal, int reward, bool anotherReport)
        => enabled && goal == TribeGoal.RankUp && anotherReport && reward > 0 && Character != 0
            && Rank > 0 && Rank < MaxRank && Needed > Value;
}

internal enum RankAction { Wait, Continue, Offer, Review, Restart }

internal sealed record RankCheckpoint(RankReading Before, DateTime Finished)
{
    public RankAction Read(RankReading live, bool inJournal, DateTime now)
    {
        if (!Before.SameDay(live.Character, live.Day)) return RankAction.Restart;
        if (!inJournal)
        {
            if (live.Rank > Before.Rank) return RankAction.Continue;
            if (live.Rank == Before.Rank && live.Value > Before.Value && live.Needed > 0)
                return TribeRanks.BarFull(live.Rank, live.Value, live.Needed, live.MaxRank)
                    ? RankAction.Offer : RankAction.Continue;
        }
        return now - Finished >= TimeSpan.FromSeconds(8) ? RankAction.Review : RankAction.Wait;
    }
}

internal enum RankTravel { Wait, Start, Tick, Expired }

/// <summary>Pausing or defending cancels the navigation leg. Resume the same trip without extending its deadline.</summary>
internal sealed record RankTrip(DateTime Started)
{
    public RankTravel Next(DateTime now, bool idle, bool ready)
    {
        if (now - Started >= TimeSpan.FromMinutes(5)) return RankTravel.Expired;
        if (!idle) return RankTravel.Tick;
        return ready ? RankTravel.Start : RankTravel.Wait;
    }
}
