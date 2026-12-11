using Provenance.Core.Logic.Scrips;
using Xunit;

namespace Provenance.Tests;

public class AppraisalBudgetTests
{
    [Fact]
    public void Wallet_goals_are_independent_and_surplus_is_left_in_the_bags()
    {
        var budget = AppraisalBudget.For(
            [new(1, 200, []), new(2, 400, [])],
            currency => currency == 1 ? 3900 : 25, _ => 4000);

        Assert.True(budget.Covered(1, 4000, needsSlots: false));
        Assert.False(budget.Covered(2, 424, needsSlots: false));
        Assert.True(budget.Covered(2, 425, needsSlots: false));
        Assert.False(budget.Covered(2, 425, needsSlots: true));
        Assert.False(budget.Covered(3, 4000, needsSlots: false));
    }
}
