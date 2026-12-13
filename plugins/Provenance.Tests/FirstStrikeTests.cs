using System;
using Provenance.Core.Logic.Quests;
using Provenance.Modules.Tribes.Logic;
using Xunit;

namespace Provenance.Tests;

public class FirstStrikeTests
{
    [Fact]
    public void A_refused_action_rechecks_the_objective_only_when_another_attempt_is_due()
    {
        int reads = 0, uses = 0;
        var needed = true;
        var strike = new FirstStrike(() => { reads++; return needed; });
        var now = DateTime.UnixEpoch;
        bool Use() => ++uses > 1;
        Assert.Equal(StrikeAttempt.Refused, strike.Try(now, Use));
        needed = false;
        Assert.Equal(StrikeAttempt.Wait, strike.Try(now.AddMilliseconds(100), Use));
        Assert.Equal(1, reads);
        Assert.Equal(StrikeAttempt.Changed, strike.Try(now.AddSeconds(1), Use));
        Assert.Equal(2, reads);
        Assert.Equal(1, uses);
    }
}
