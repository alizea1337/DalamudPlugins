using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Provenance.Modules.Sightseeing.Logic;

// Id is the Adventure row, Number starts at one again in each expansion, as it does in the game.
internal sealed record Vista(uint Id, int Number, string Expansion, string Name, string Zone, uint Territory, uint Map,
    Vector3 Position, uint QuestId, string QuestName, bool NeedsFirst, string Emote,
    int MinTime, int MaxTime, VistaWindow Window, string Weather);

public enum VistaState { Recorded, NeedsQuest, NeedsFirst, NoRoute, NoForecast, Later, Ready }
internal enum VistaFilter { Missing, Ready, Recorded }

internal sealed record VistaEntry(Vista Spot, VistaState State, DateTimeOffset? Next)
{
    public bool CanGo => State == VistaState.Ready;

    public static VistaEntry Check(Vista spot, bool recorded, bool quest, bool first, bool route,
        IReadOnlyList<(uint Weather, int Rate)> table, DateTimeOffset now)
    {
        if (recorded) return new(spot, VistaState.Recorded, null);
        var next = spot.Window.Next(table, now);
        var state = !quest ? VistaState.NeedsQuest
            : spot.NeedsFirst && !first ? VistaState.NeedsFirst
            : !route ? VistaState.NoRoute
            : next == null ? VistaState.NoForecast
            : next > now ? VistaState.Later
            : VistaState.Ready;
        return new(spot, state, next);
    }

    public static VistaEntry[] Find(IReadOnlyList<VistaEntry> all, VistaFilter filter, string query)
    {
        var term = query.Trim();
        var numeric = int.TryParse(term, out var number);
        bool Matches(string text) => text.Contains(term, StringComparison.OrdinalIgnoreCase);
        return all.Where(e => filter switch
        {
            VistaFilter.Ready => e.CanGo,
            VistaFilter.Recorded => e.State == VistaState.Recorded,
            _ => e.State != VistaState.Recorded,
        }).Where(e => numeric ? e.Spot.Number == number
            : term.Length == 0 || Matches(e.Spot.Name) || Matches(e.Spot.Zone) || Matches(e.Spot.Expansion)).ToArray();
    }
}
