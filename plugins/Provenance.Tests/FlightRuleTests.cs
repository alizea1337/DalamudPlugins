using Provenance.Core.Logic.Nav.Maps;
using Xunit;

namespace Provenance.Tests;

public class FlightRuleTests
{
    // The Diadem has no aether currents, so on foot its trips were planned without flight whenever the mount-up before
    // planning didn't start (just after a node, for one): walked detours between the islands.
    [Theory]
    [InlineData(FlightRule.DiademUse, 0u, false, true)]
    [InlineData(1u, 0u, false, false)]  // a zone with no aether currents
    [InlineData(1u, 12u, false, false)] // currents not all attuned
    [InlineData(1u, 12u, true, true)]
    public void On_foot_flight_is_known_where_currents_are_attuned_and_in_the_Diadem(uint use, uint set, bool attuned, bool flies)
        => Assert.Equal(flies, FlightRule.FliesOnFoot(use, set, attuned));
}
