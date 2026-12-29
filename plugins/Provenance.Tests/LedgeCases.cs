using System;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>One jump and one drop, and every way of getting over them wrong, for the tests of what a trip does then.</summary>
public static class LedgeCases
{
    internal const uint Zone = 340;
    internal static readonly GroundLink Jump = new(Vector3.Zero, new(0, 0, 4), LinkKind.Jump, false, 37);
    /// <summary>A drop the map lets a mount take too.</summary>
    internal static readonly GroundLink Drop = new(Vector3.Zero, new(0, -2, 2), LinkKind.Drop, false, 0x20000053u);
    internal static readonly Vector3 RunUp = new(0, 0, -1.5f), Goal = new(0, 0, 40), WrongFloor = new(1, -5, 3);

    internal static TripPlan Over(GroundLink link)
        => new([new TripLeg(LegKind.Crossing, [link.From, link.To], Crossing: link), new TripLeg(LegKind.Walk, [link.To, Goal])], false, "", null);

    internal static TripPlan Walk(Vector3 from) => new([new TripLeg(LegKind.Walk, [from, Goal])], false, "", null);

    internal static Trip Started(GroundLink link)
    {
        var trip = new Trip(new TripRequest(RunUp, Goal, 1, false, true, false, false, false), 7, null);
        trip.Planned(Over(link), 0);
        return trip;
    }

    internal static TripSense Feet(double t, Vector3 at, byte state = 0) => new(t, at, 0, false, false, false, state != 0, MoveState: state);

    /// <summary>Runs up and leaves the ledge: in the air from 0.5 s on.</summary>
    internal static void Leave(Trip trip, bool mounted = false, double from = 0)
    {
        trip.Tick(Feet(from, RunUp) with { Mounted = mounted });
        var press = trip.Tick(Feet(from + .24, mounted ? -.42f * Vector3.UnitZ : Vector3.Zero) with { Mounted = mounted });
        if (press.Press == TripPress.None && trip.NeedsFooting) trip.Tick(Feet(from + .3, Vector3.Zero) with { Mounted = mounted });
        trip.Tick(Feet(from + .5, new Vector3(0, 1, 1.5f), 4) with { Mounted = mounted });
    }

    public enum Stage { MovedAside, KeyWindowMissed, HeldUpAtLineUp, WrongLevel, WindowOpen, StuckInTheAir, NeverLeft, Refused, MountStays, OtherFloor, Water }

    /// <summary>Takes the trip to where the ledge goes wrong in this stage; the state it is left in from then on.</summary>
    internal static TripSense GoWrong(TripDriver driver, GroundLink link, Stage stage, bool mounted)
    {
        var trip = driver.Trip!;
        TripSense S(double t, Vector3 at, byte state = 0) => Feet(t, at, state) with { Mounted = mounted };
        TripSense Until(Func<double, TripSense> what, double from, double most)
        {
            for (var t = from; ; t += .05)
            {
                driver.Tick(new NavWorld(what(t), Zone));
                if (trip.Phase == TripPhase.Replanning) return what(t);
                Assert.True(t < most, $"{stage} still {trip.Phase} at {t:0.0} s");
            }
        }
        var key = mounted && link.Kind == LinkKind.Jump ? -JumpSettings.MountedKeyLead * Vector3.UnitZ : Vector3.Zero;
        var start = key + RunUp;
        driver.Tick(new NavWorld(S(0, start), Zone));
        switch (stage)
        {
            case Stage.MovedAside:
                driver.Tick(new NavWorld(S(.1, start + .1f * Vector3.UnitZ), Zone));
                return Until(t => S(t, new Vector3(.8f, 0, -.5f)), .15, 1);
            case Stage.KeyWindowMissed:
                driver.Tick(new NavWorld(S(.1, key - .7f * Vector3.UnitZ), Zone));
                driver.Tick(new NavWorld(S(.3, key + .24f * Vector3.UnitZ), Zone));
                driver.Tick(new NavWorld(S(.5, start), Zone));
                driver.Tick(new NavWorld(S(.6, key - .7f * Vector3.UnitZ), Zone));
                return Until(t => S(t, key + .24f * Vector3.UnitZ), .8, 1);
            case Stage.HeldUpAtLineUp: return Until(t => S(t, start - Vector3.UnitZ), .1, 9);
            case Stage.WrongLevel: return Until(t => S(t, start + Vector3.UnitY), .1, 1);
            case Stage.WindowOpen: return Until(t => S(t, start) with { Busy = true }, .1, 9);
            case Stage.MountStays: return Until(t => S(t, start), .1, 9);
        }
        driver.Tick(new NavWorld(S(.24, key), Zone));
        if (stage == Stage.Refused)
        {
            trip.JumpRefused(.24);
            driver.Tick(new NavWorld(S(.55, key), Zone));
            trip.JumpRefused(.55);
            return S(.6, key);
        }
        if (stage == Stage.NeverLeft) return Until(t => S(t, key + .1f * Vector3.UnitZ), .3, 2);
        driver.Tick(new NavWorld(S(.5, new Vector3(0, .5f, 1.5f), 4), Zone));
        return stage switch
        {
            Stage.StuckInTheAir => Until(t => S(t, new Vector3(0, -.5f, 2), 4), .55, 9),
            Stage.Water => Until(t => S(t, WrongFloor) with { Swimming = true }, .9, 2),
            _ => Until(t => S(t, WrongFloor), .9, 2),
        };
    }

    public static TheoryData<Stage, LinkKind, bool> Stages()
    {
        var all = new TheoryData<Stage, LinkKind, bool>();
        foreach (var kind in new[] { LinkKind.Jump, LinkKind.Drop })
            foreach (var mounted in new[] { false, true })
                foreach (var stage in Enum.GetValues<Stage>())
                {
                    if (kind == LinkKind.Drop && stage is Stage.KeyWindowMissed or Stage.Refused || stage == Stage.MountStays && !mounted) continue;
                    all.Add(stage, kind, mounted);
                }
        return all;
    }

    /// <summary>A trip about to take such a ledge.</summary>
    internal static (TripDriver Driver, GroundLink Link) Under(Stage stage, LinkKind kind, bool mounted)
    {
        // A link a mount may take, but for the one stage about getting off it.
        var link = new GroundLink(Vector3.Zero, kind == LinkKind.Jump ? new(0, 0, 4) : new(0, -2, 2), kind, false, stage == Stage.MountStays ? 37u : 0x20000053u);
        var driver = new TripDriver();
        driver.Go(new TripRequest(RunUp, Goal, 1, false, true, mounted, false, false), Zone, 0);
        driver.Planned(Over(link), 0);
        return (driver, link);
    }

    /// <summary>Whether a miss was seen there: off the ledge and down elsewhere, or not across.</summary>
    internal static bool WasSeen(Stage stage, LinkKind kind) => stage switch
    {
        Stage.HeldUpAtLineUp or Stage.WrongLevel or Stage.StuckInTheAir or Stage.OtherFloor or Stage.Water => true,
        Stage.NeverLeft => kind == LinkKind.Drop,
        _ => false,
    };
}
