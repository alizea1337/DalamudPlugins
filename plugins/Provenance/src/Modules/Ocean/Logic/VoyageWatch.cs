using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Ocean.Logic;

/// <summary>A finished voyage's result as read on one frame, with the values only some sources give (null there).</summary>
/// <param name="Caught">Fish caught, unchecked.</param>
/// <param name="FishPoints">The fish's own points before bonuses, unchecked (the result window only).</param>
public sealed record VoyageOutcome(VoyageResultSource Source, VoyageResultRead Read, IReadOnlyList<uint> Bonuses, int? Caught = null, uint? FishPoints = null);

/// <summary>One frame's look at the ship (no game pointer): the voyage's stop, whether it is fished or finished, the current and missions.</summary>
/// <param name="StopIndex">0 to 2 at a stop, -1 otherwise.</param>
/// <param name="StopSeconds">The length of a stop (the director's Duration).</param>
/// <param name="Outcome">Once finished: a result that passed <see cref="VoyageResultCheck"/> on this frame, else null.</param>
public sealed record VoyageSighting(uint RouteId, int StopIndex, bool Fishing, bool Finished, bool Spectral, int SecondsLeft, uint StopSeconds,
    IReadOnlyList<VoyageMission> Missions, VoyageOutcome? Outcome = null);

/// <summary>
/// Follows one voyage frame by frame, whoever fishes it, and gives its <see cref="VoyageRecord"/> once: when a trusted
/// result has held still (the result window's at once, the director's after waiting up to <see cref="WindowWait"/> for the
/// window, which also shows the fish points), or when the player leaves a finished voyage first (with what was read, the
/// points null if nothing was). A voyage left before it finished is not recorded. Currents and who fished are only known
/// for a voyage watched from its first stop. Pure; the caller passes the clock.
/// </summary>
public sealed class VoyageWatch(Func<uint, OceanRoute?> routes)
{
    /// <summary>Seconds a settled director's result waits for the result window.</summary>
    public const double WindowWait = 10;
    /// <summary>Far above what one voyage can land.</summary>
    public const int MaxCaught = 999;
    /// <summary>A stop joined this many seconds after it opened counts as joined part-way.</summary>
    private const int JoinedLate = 60;

    private sealed class Draft
    {
        public uint Route;
        /// <summary>Watched from the first stop: decided at the first fishing frame (null until then).</summary>
        public bool? FromStart;
        public bool Finished, Recorded, ByProvenance, ByPlayer;
        public readonly int[] Currents = new int[3];
        public bool LastSpectral;
        public IReadOnlyList<VoyageMission> Missions = [];
        public VoyageOutcome? Settled;
        public double SettledAt;
    }

    private readonly VoyageResultSettle settle = new();
    private Draft? draft;

    /// <summary>Drops the voyage being watched (another character logged in).</summary>
    public void Forget()
    {
        draft = null;
        settle.Reset();
    }

    /// <param name="ship">This frame's look at the ship; null when there is none (between areas, or off the ship).</param>
    /// <param name="loading">The character is between areas.</param>
    /// <param name="inDuty">The character is still in a duty.</param>
    /// <param name="provenance">Provenance's voyage run is under way.</param>
    /// <param name="now">Unix seconds, for the record.</param>
    /// <param name="seconds">A steady clock in seconds, for the holds.</param>
    /// <returns>The voyage to keep, once; null on every other frame.</returns>
    public VoyageRecord? Observe(VoyageSighting? ship, bool loading, bool inDuty, bool provenance, long now, double seconds)
    {
        if (ship == null)
        {
            if (loading || inDuty || draft == null) return null;
            var left = draft;
            draft = null;
            settle.Reset();
            return left is { Finished: true, Recorded: false } ? Record(left, left.Settled, now) : null;
        }

        if (draft == null || ship.RouteId != 0 && draft.Route != 0 && ship.RouteId != draft.Route)
        {
            settle.Reset();
            draft = new Draft { FromStart = ship.Finished ? false : null };
        }
        var d = draft;
        if (d.Recorded) return null;
        if (ship.RouteId != 0) d.Route = ship.RouteId;
        if (ship.Missions.Count > 0) d.Missions = ship.Missions;

        if (!ship.Finished)
        {
            // A current counts where it starts while the ship fishes: a flag still up as the stop changes (or on the next
            // stop's first frames) is the old current, not a new one.
            if (ship.Fishing && ship.StopIndex is >= 0 and <= 2 && ship.Spectral && !d.LastSpectral) d.Currents[ship.StopIndex]++;
            d.LastSpectral = ship.Spectral;
            if (ship.Fishing)
            {
                // Only the first stop seen with nearly its whole length ahead: a frame while sailing can't tell which leg it is.
                d.FromStart ??= ship.StopIndex == 0 && ship.SecondsLeft >= ship.StopSeconds - JoinedLate;
                if (provenance) d.ByProvenance = true;
                else d.ByPlayer = true;
            }
            return null;
        }

        d.Finished = true;
        var outcome = ship.Outcome;
        if (!settle.Observe(outcome?.Source ?? VoyageResultSource.None, outcome?.Read ?? default, seconds)) return null;
        if (outcome!.Source == VoyageResultSource.Window) return Record(d, outcome, now);
        if (d.Settled?.Source != VoyageResultSource.Director) { d.Settled = outcome; d.SettledAt = seconds; }
        else d.Settled = outcome;
        return seconds - d.SettledAt >= WindowWait ? Record(d, outcome, now) : null;
    }

    private VoyageRecord Record(Draft d, VoyageOutcome? outcome, long now)
    {
        d.Recorded = true;
        var route = routes(d.Route);
        var read = outcome?.Read;
        var points = read?.Points;
        var fromStart = d.FromStart == true;
        VoyagePlayer? played = !fromStart ? null
            : d.ByProvenance && d.ByPlayer ? VoyagePlayer.Both
            : d.ByProvenance ? VoyagePlayer.Provenance
            : d.ByPlayer ? VoyagePlayer.Player : null;
        return new VoyageRecord(now, d.Route,
            route?.Stops.Select(s => s.ZoneId).ToArray() ?? [], route?.Stops.Select(s => s.TimeOfDay).ToArray() ?? [],
            points, outcome?.FishPoints is { } fish && fish <= points ? fish : null, outcome?.Bonuses.ToArray() ?? [],
            outcome?.Caught is { } caught and >= 0 and <= MaxCaught ? caught : null,
            fromStart ? d.Currents.ToArray() : null, d.Missions.ToArray(), played,
            read?.Experience, read?.PurpleScrips, read?.OrangeScrips);
    }
}
