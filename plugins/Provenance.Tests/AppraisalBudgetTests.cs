using Provenance.Core.Logic.Scrips;
using Xunit;

namespace Provenance.Tests;

public class AppraisalBudgetTests
{
    [Fact]
    public void The_visit_adds_its_shortfall_to_the_first_readable_balance_only_once()
    {
        var budget = AppraisalBudget.For([new(1, 100, []), new(2, 50, [])],
            currency => currency == 1 ? null : 0, _ => 4000);
        Assert.False(budget.Covered(1, null, needsSlots: false));
        Assert.False(budget.Covered(1, 300, needsSlots: true));
        Assert.False(budget.Covered(1, 399, needsSlots: false));
        Assert.False(budget.Covered(1, null, needsSlots: false));
        Assert.True(budget.Covered(1, 400, needsSlots: false));
        Assert.True(budget.Covered(2, 50, needsSlots: false));
    }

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
