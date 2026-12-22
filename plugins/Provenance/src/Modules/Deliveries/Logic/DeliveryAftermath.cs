namespace Provenance.Modules.Deliveries.Logic;

/// <summary>What follows a hand-over that raised the client's level.</summary>
public static class DeliveryAftermath
{
    /// <summary>
    /// The client's conversation is back after the rank-up's cutscene and rewards. The game's cutscene flag can stay up until
    /// that conversation is left, so waiting for the flag would never end.
    /// </summary>
    public static bool BackInTalk(bool watching, bool rewardsAccepted, bool conversation)
        => rewardsAccepted && !watching && conversation;
}
