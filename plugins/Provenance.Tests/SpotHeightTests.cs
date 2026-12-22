using System.Collections.Generic;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>The height a trip to an NPC of the shipped table goes by, which a patch can make wrong.</summary>
public sealed class SpotHeightTests
{
    /// <summary>What a trip does from start to end when the map finds no way at all, with the height it asks with each time (null: none).</summary>
    private static List<(float? Height, NavEndStep Then)> NoWayAnywhere(SpotHeight height)
    {
        var steps = new List<(float?, NavEndStep)>();
        var teleports = 0;
        while (steps.Count < 10)
        {
            var then = NavEndRule.After(new NavFailure("no way", MapAnswer: true), giveUpOnMapAnswer: false, canTeleport: teleports == 0,
                unsticking: false, triedLaunch: false, heightInDoubt: height.InDoubt);
            steps.Add((height.Value, then));
            if (then == NavEndStep.AskWithoutHeight) height.LeaveOut();
            else if (then == NavEndStep.TeleportAndAskAgain) { teleports++; height.StartAfresh(); }
            else break;
        }
        return steps;
    }

    [Fact]
    public void A_height_from_the_table_is_left_out_for_nothing_before_the_one_paid_teleport_and_asked_with_first_after_it()
        => Assert.Equal(
            [(12.5f, NavEndStep.AskWithoutHeight), (null, NavEndStep.TeleportAndAskAgain), (12.5f, NavEndStep.AskWithoutHeight), (null, NavEndStep.GiveUp)],
            NoWayAnywhere(new SpotHeight(12.5f, fromTable: true)));

    [Fact]
    public void Without_a_height_or_with_one_the_game_gives_nothing_is_asked_twice()
    {
        Assert.Equal([(null, NavEndStep.TeleportAndAskAgain), (null, NavEndStep.GiveUp)], NoWayAnywhere(new SpotHeight(null, fromTable: true)));
        Assert.Equal([(12.5f, NavEndStep.TeleportAndAskAgain), (12.5f, NavEndStep.GiveUp)], NoWayAnywhere(new SpotHeight(12.5f)));
    }

    [Fact]
    public void Once_the_target_was_in_view_the_trip_goes_by_its_own_height()
    {
        var height = new SpotHeight(12.5f, fromTable: true);
        height.LeaveOut();
        height.Seen(-3f);
        // Out of view again at the aetheryte: nothing is left to doubt.
        Assert.Equal([(-3f, NavEndStep.TeleportAndAskAgain), (-3f, NavEndStep.GiveUp)], NoWayAnywhere(height));
    }

    [Fact]
    public void A_height_not_from_the_table_stays_whatever_is_in_view()
    {
        var given = new SpotHeight(12.5f);
        given.Seen(-3f);
        Assert.Equal(12.5f, given.Value);
        var none = new SpotHeight(null, fromTable: true);
        none.Seen(-3f);
        Assert.Null(none.Value);
    }
}
