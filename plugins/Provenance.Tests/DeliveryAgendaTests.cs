using System.Linq;
using Provenance.Modules.Deliveries.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>What the Run page lists of a delivery round: everything still to do, in the order the run does it.</summary>
public class DeliveryAgendaTests
{
    private const uint Bandage = 1, Lens = 2, Supplies = 11, Focus = 12, Ore = 13;

    private static readonly DeliveryTask[] Round =
    [
        new(DeliveryWork.HandIn, Supplies, 6, "Charlemend"),
        new(DeliveryWork.HandIn, Focus, 6, "Ameliance"),
        new(DeliveryWork.Craft, Supplies, 6),
        new(DeliveryWork.Craft, Focus, 6),
        new(DeliveryWork.Buy, Bandage, 6, "Diana"),
        new(DeliveryWork.Buy, Lens, 12, "Sajareen"),
    ];

    [Fact]
    public void From_the_first_purchase_it_lists_the_whole_round_up_to_the_hand_ins()
        => Assert.Equal(
            ["Buy 1", "Buy 2", "Craft 11", "Craft 12", "HandIn 11", "HandIn 12"],
            DeliveryAgenda.Ahead(DeliveryWork.Buy, Round).Select(t => $"{t.Work} {t.ItemId}"));

    [Fact]
    public void Work_the_round_is_past_is_left_out()
        => Assert.Equal(
            ["HandIn Charlemend", "HandIn Ameliance"],
            DeliveryAgenda.Ahead(DeliveryWork.Gather, Round).Select(t => $"{t.Work} {t.Who}"));

    [Fact]
    public void An_item_with_nothing_left_to_make_is_left_out()
        => Assert.Equal(
            [Focus],
            DeliveryAgenda.Ahead(DeliveryWork.Gather, [new(DeliveryWork.Gather, Ore, 0), new(DeliveryWork.HandIn, Focus, 3, "Ameliance")]).Select(t => t.ItemId));

    [Fact]
    public void The_same_component_for_two_clients_is_one_purchase()
    {
        var one = Assert.Single(DeliveryAgenda.Ahead(DeliveryWork.Buy, [new(DeliveryWork.Buy, Lens, 6, "Diana"), new(DeliveryWork.Buy, Lens, 3, "Diana")]));
        Assert.Equal(new DeliveryTask(DeliveryWork.Buy, Lens, 9, "Diana"), one);
    }
}
