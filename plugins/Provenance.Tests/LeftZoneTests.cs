using System.Numerics;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>Another zone under a trip's feet (<see cref="LeftZone"/>): only a zone line the trip ran over is put right, and paid for, with a teleport.</summary>
public class LeftZoneTests
{
    // Ul'dah's Steps of Nald into Western Thanalan, as the layout files have the line.
    private const uint Nald = 130, Western = 140, Mist = 339;
    private static readonly Vector3 Arrival = new(461.6f, 95.9f, 158.4f);
    private static readonly ZoneBorders Lines = new([new ZoneBorder(Nald, Western, new Vector3(-185.7f, 17.3f, -14.8f), Arrival)]);

    [Fact]
    public void Over_a_zone_line_the_trip_goes_back_by_teleport_and_gives_up_where_it_may_not()
    {
        var comesOut = Arrival + new Vector3(2, 1, -2);
        Assert.Equal(LeftZoneStep.TeleportBack, LeftZone.After(Lines, Nald, Western, comesOut, canTeleport: true, homeOrDuty: false));
        Assert.Equal(LeftZoneStep.GiveUp, LeftZone.After(Lines, Nald, Western, comesOut, canTeleport: false, homeOrDuty: false));
    }

    [Fact]
    public void Taken_to_another_zone_any_other_way_it_stops_and_pays_for_no_teleport_back()
    {
        // The neighbouring zone, but at its aetheryte and not where the line comes out; and a zone no line leads to.
        Assert.Equal(LeftZoneStep.Stop, LeftZone.After(Lines, Nald, Western, new Vector3(75f, 46f, -230f), canTeleport: true, homeOrDuty: false));
        Assert.Equal(LeftZoneStep.Stop, LeftZone.After(Lines, Nald, Mist, Arrival, canTeleport: true, homeOrDuty: false));
        // Without the table nothing is known to have been crossed.
        Assert.Equal(LeftZoneStep.Stop, LeftZone.After(ZoneBorders.Empty, Nald, Western, Arrival, canTeleport: true, homeOrDuty: false));
    }

    [Fact]
    public void Sent_home_by_a_knock_out_or_taken_into_a_duty_it_goes_on_as_it_always_did()
    {
        // The home point's aetheryte: no zone line comes out there, and the player stopped nothing.
        Assert.Equal(LeftZoneStep.TeleportBack, LeftZone.After(Lines, Nald, Western, new Vector3(75f, 46f, -230f), canTeleport: true, homeOrDuty: true));
        Assert.Equal(LeftZoneStep.GiveUp, LeftZone.After(Lines, Nald, Mist, Arrival, canTeleport: false, homeOrDuty: true));
    }
}
