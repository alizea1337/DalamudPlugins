using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Orders.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>The start checks of an order run that go by the order and its plan: their texts, and which speaks first.</summary>
public class StartRulesTests
{
    private const string ReadingData = "Still reading game data.";
    private const string EmptyOrder = "Add items to the order first.";
    private const string MissingItems = "Get the missing items first; they are listed at the top of the plan.";
    private const string NotReady = "Your character can't do everything in this order yet; the plan lists what's in the way.";
    private const string ScripItems = "The collectables for scrips need items you have to get yourself; they are listed in the plan.";
    private const string Nothing = "Nothing to gather, buy or craft for this order.";

    /// <summary>An order that can start, with one thing or another wrong.</summary>
    private static string? Order(bool gameDataRead = true, bool orderEmpty = false, bool planCanStart = true, bool characterReady = true,
        bool scripPlanCanStart = true, int scripTasks = 0)
        => StartRules.OrderBlocker(gameDataRead, orderEmpty, planCanStart, characterReady, scripPlanCanStart, scripTasks);

    [Fact]
    public void An_order_with_nothing_in_the_way_can_start()
    {
        Assert.Null(Order());
        Assert.Null(Order(scripTasks: 2));
    }

    [Fact]
    public void Each_check_says_its_own_text()
    {
        Assert.Equal(ReadingData, Order(gameDataRead: false));
        Assert.Equal(EmptyOrder, Order(orderEmpty: true));
        Assert.Equal(MissingItems, Order(planCanStart: false));
        Assert.Equal(NotReady, Order(characterReady: false));
        Assert.Equal(ScripItems, Order(scripPlanCanStart: false, scripTasks: 1));
    }

    [Fact]
    public void With_several_in_the_way_the_earlier_check_speaks()
    {
        // Everything wrong at once, then one thing after the other put right: the next check in line takes over.
        Assert.Equal(ReadingData, Order(gameDataRead: false, orderEmpty: true, planCanStart: false, characterReady: false, scripPlanCanStart: false, scripTasks: 1));
        Assert.Equal(EmptyOrder, Order(orderEmpty: true, planCanStart: false, characterReady: false, scripPlanCanStart: false, scripTasks: 1));
        Assert.Equal(MissingItems, Order(planCanStart: false, characterReady: false, scripPlanCanStart: false, scripTasks: 1));
        Assert.Equal(NotReady, Order(characterReady: false, scripPlanCanStart: false, scripTasks: 1));
        Assert.Equal(ScripItems, Order(scripPlanCanStart: false, scripTasks: 1));
    }

    [Fact]
    public void The_collectables_for_scrips_only_count_when_there_are_any()
    {
        // Without scrips to earn the scrip plan is empty, and an empty plan can't start: that's not in the way.
        Assert.Null(Order(scripPlanCanStart: false, scripTasks: 0));
        Assert.Equal(ScripItems, Order(scripPlanCanStart: false, scripTasks: 3));
    }

    private static PlanLine Line(uint id, Supply supply, int needed, int fromStock = 0)
        => new() { ItemId = id, Supply = supply, Needed = needed, FromStock = fromStock };

    private static Plan PlanOf(params PlanLine[] lines)
        => new(lines.ToDictionary(l => l.ItemId), new List<PlanLine>(), new List<PlanTreeNode>());

    [Fact]
    public void A_mixed_order_cannot_resume_with_an_exchange_that_no_longer_has_a_source_of_scrips()
    {
        var ore = Line(1, Supply.Gather, 3);
        var exchange = Line(2, Supply.Exchange, 1);
        exchange.Purchase = new BookPurchase(false, "More scrips needed");
        var shortPlan = PlanOf(ore, exchange);
        Assert.Null(StartRules.NothingToDo(shortPlan, gather: true, craft: false));
        Assert.Equal(MissingItems, StartRules.MissingPurchase(shortPlan));
        Assert.Equal(MissingItems, StartRules.MissingPurchase(PlanOf(ore, Line(3, Supply.Learn, 1))));

        exchange.Purchase = new BookPurchase(true, "Covered by a different gatherer");
        Assert.Null(StartRules.MissingPurchase(PlanOf(ore, exchange)));
        Assert.Null(StartRules.MissingPurchase(PlanOf(ore, Line(2, Supply.Exchange, 1, fromStock: 1))));
        Assert.Null(StartRules.MissingPurchase(PlanOf(ore)));
    }

    [Fact]
    public void A_plan_with_nothing_left_for_a_run_says_so()
    {
        Assert.Equal(Nothing, StartRules.NothingToDo(Plan.Empty, gather: false, craft: false));
        // Everything already in the bags: gathered and vendor items that need no more, a drop that's covered.
        var covered = PlanOf(Line(1, Supply.Gather, 5, fromStock: 5), Line(2, Supply.Vendor, 3, fromStock: 3), Line(3, Supply.Drop, 2, fromStock: 2));
        Assert.Equal(Nothing, StartRules.NothingToDo(covered, gather: false, craft: false));
    }

    [Fact]
    public void Anything_a_run_can_do_is_enough_to_start()
    {
        Assert.Null(StartRules.NothingToDo(Plan.Empty, gather: true, craft: false));
        Assert.Null(StartRules.NothingToDo(Plan.Empty, gather: false, craft: true));
        Assert.Null(StartRules.NothingToDo(PlanOf(Line(1, Supply.Learn, 1)), gather: false, craft: false));
        Assert.Null(StartRules.NothingToDo(PlanOf(Line(2, Supply.Vendor, 3)), gather: false, craft: false));
        Assert.Null(StartRules.NothingToDo(PlanOf(Line(3, Supply.Drop, 2)), gather: false, craft: false));
    }

    [Fact]
    public void A_book_counts_also_when_it_is_already_in_the_bags()
    {
        // Books and tomes are read at the start of a run, bought or not.
        Assert.Null(StartRules.NothingToDo(PlanOf(Line(1, Supply.Learn, 1, fromStock: 1)), gather: false, craft: false));
    }
}
