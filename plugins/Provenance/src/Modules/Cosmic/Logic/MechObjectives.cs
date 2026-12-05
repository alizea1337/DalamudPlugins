using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Nav.Links;

namespace Provenance.Modules.Cosmic.Logic;

public enum MechStation : byte { None = 0, Scanner = 7, Tank = 10 }
public sealed record MechObject(uint Layout, uint Base, byte Kind)
{
    public MechStation Station => Kind switch { 7 => MechStation.Scanner, 10 => MechStation.Tank, _ => MechStation.None };
}

public sealed class MechObjectives
{
    public ILookup<uint, MechObject> Placed { get; }
    public ILookup<uint, MechObject> Spawned { get; }
    private readonly bool hasTank, hasScanner;
    public MechObjectives(IEnumerable<MechObject> rows)
    {
        var objects = rows.Where(r => r.Base != 0).Distinct().ToList();
        Placed = objects.Where(o => o.Layout != 0).ToLookup(o => o.Layout);
        Spawned = objects.Where(o => o.Layout == 0).ToLookup(o => o.Base);
        hasTank = objects.Any(o => o.Station == MechStation.Tank);
        hasScanner = objects.Any(o => o.Station == MechStation.Scanner);
    }

    public MechStation Station(bool pilot, bool hasFormula, int loads)
    {
        if (pilot) return MechStation.None;
        if (hasTank && !hasFormula) return MechStation.Tank;
        return hasScanner && loads >= 2 ? MechStation.Scanner : MechStation.None;
    }

    public static bool Supplied(MechStation station, bool deposited, bool hasFormula) =>
        station == MechStation.Scanner && deposited || station == MechStation.Tank && hasFormula;
    public static uint LiveKey(ushort objectIndex) => 0x80000000u | objectIndex;
    public static bool TimedOut(DateTime now, DateTime stepBy, DateTime progressBy, bool working)
        => now >= (working ? progressBy : stepBy);
    public static bool LicenceMissing(uint log, bool applied, bool received) => log == 10894 && applied && !received;

    public static MechWork PilotSelection(MechEvent op, long serverTime, bool won, bool lost)
    {
        if (op.Id == 0 || serverTime >= op.Ends) return MechWork.None;
        if (won) return MechWork.Board;
        if (lost) return MechWork.Ground;
        // The result can arrive just after the server's registration deadline. When relogging mid-event, the
        // registration timestamp may be missing; the same operation's end still bounds the outstanding application.
        const int resultGrace = 30;
        var deadline = op.AppliesUntil > 0 && op.AppliesUntil < op.Ends
            ? op.AppliesUntil + Math.Min(resultGrace, op.Ends - op.AppliesUntil) : op.Ends;
        return serverTime < deadline ? MechWork.WaitSelection : MechWork.None;
    }

    public static bool JoinButton(string instruction, string button)
    {
        // LogMessage 10844 names the actual HUD button in all four supported game languages.
        // The separate development project's Join FATE button is never a mech control.
        string text = MenuText.Plain(instruction);
        string label = MenuText.Plain(button);
        return label is "join event" or "teilnehmen" or "participer" && text.Contains(label, StringComparison.Ordinal);
    }
}

internal enum MechObservation { Current, Wait, Ended }

internal sealed class MechEventWatch
{
    private DateTime? missing;
    public void Unreadable() => missing = null;

    public MechObservation Observe(DateTime now, bool matches, bool ended)
    {
        if (ended) return MechObservation.Ended;
        if (matches) { missing = null; return MechObservation.Current; }
        missing ??= now;
        return now - missing < TimeSpan.FromSeconds(3) ? MechObservation.Wait : MechObservation.Ended;
    }
}
