using System.Numerics;
using Provenance.Modules.Deliveries.Logic;
using Xunit;

namespace Provenance.Tests;

public class DeliveryTitleVisitTests
{
    private static PlannedDelivery Visit(int lifetime, int used, int count)
    {
        var client = new DeliveryClient(1, "Zhloe", 1, 1, "", Vector3.Zero, 1, "", 60, 6, false, [], [], (0, 0))
        {
            TitleGoal = new(1784, "The Customer Is Always Right: Zhloe Aliapoh VI", "Zhloe's Best Friend", 150),
        };
        var request = new DeliveryRequest(new(0, 20, DeliveryKind.Craft, 1, false, 50, 60, 70, 1), null, false);
        var week = new ClientWeek(client, 4, 0, used, [request, null, null]) { TitleDeliveries = lifetime };
        return new(week, request, count, 0, 8, 0, 2, 0);
    }

    [Fact]
    public void TheLastDeliveryCanBeHandedOverOnceEvenIfTheAchievementReplyLags()
    {
        var planned = Visit(lifetime: 149, used: 2, count: 1);
        Assert.Null(DeliveryTitleVisit.Blocker(planned, true, 149, rank: 4, used: 2, remaining: 8));
        Assert.NotNull(DeliveryTitleVisit.Blocker(planned, true, 149, rank: 4, used: 3, remaining: 7));
    }

    [Theory]
    [InlineData(true, 150, 4, 2, 8)]
    [InlineData(true, null, 4, 2, 8)]
    [InlineData(false, 148, 4, 2, 8)]
    [InlineData(true, 148, 5, 2, 8)]
    [InlineData(true, 148, 4, 2, 0)]
    [InlineData(true, 148, 4, 6, 2)]
    [InlineData(true, 148, 4, 1, 8)]
    public void AStalePlanCannotSpendAnotherAllowance(bool selected, int? lifetime, int rank, int used, int remaining)
    {
        Assert.NotNull(DeliveryTitleVisit.Blocker(Visit(148, 2, 2), selected, lifetime, rank, used, remaining));
    }

    [Fact]
    public void AManualDeliveryUsesOneOfTheHandInsPlannedBeforeARankChange()
    {
        var planned = Visit(lifetime: 90, used: 2, count: 2);
        Assert.Null(DeliveryTitleVisit.Blocker(planned, true, 91, rank: 4, used: 3, remaining: 5));
        Assert.NotNull(DeliveryTitleVisit.Blocker(planned, true, 92, rank: 4, used: 4, remaining: 4));
    }
}
