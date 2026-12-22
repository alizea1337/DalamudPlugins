using Provenance.Modules.Deliveries.Logic;
using Xunit;

namespace Provenance.Tests;

public class DeliveryAftermathTests
{
    [Fact]
    public void After_the_rewards_the_clients_own_conversation_ends_the_wait_for_the_scene()
        => Assert.True(DeliveryAftermath.BackInTalk(watching: false, rewardsAccepted: true, conversation: true));

    [Theory]
    [InlineData(true, true, true)] // the cutscene still plays
    [InlineData(false, false, true)] // the rewards are still to come
    [InlineData(false, true, false)] // nothing of the client's on screen
    [InlineData(false, false, false)]
    public void Anything_less_waits_on(bool watching, bool rewardsAccepted, bool conversation)
        => Assert.False(DeliveryAftermath.BackInTalk(watching, rewardsAccepted, conversation));
}
