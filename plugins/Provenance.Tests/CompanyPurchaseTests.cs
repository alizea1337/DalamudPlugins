using Provenance.Core.Logic.Run;
using Provenance.Modules.GrandCompany.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class CompanyPurchaseTests
{
    private static readonly VendorPurchase Order = new(2468, 1, 240, 0, 0, 0, 1000);
    private static readonly ArmourySlot Source = new(3500, 42);
    private static readonly CompanyGearOrder Expected = new(Order, Source.Page, 1UL << Source.Slot, 0);

    [Theory]
    [InlineData(true, -1, true)]
    [InlineData(false, -1, true)]
    [InlineData(true, 0, false)]
    [InlineData(false, 0, false)]
    [InlineData(true, 100, false)]
    [InlineData(false, 2000, false)]
    public void The_shopper_deadline_also_ends_the_authority_to_move_a_late_purchase(bool itemFirst, int offset, bool eligible)
    {
        const long start = 10_000;
        var deadline = start + ExchangeReceipt.TimeoutSeconds * 1000L;
        var order = new CompanyGearOrder(Order, Source.Page, 1UL << Source.Slot, start);
        Assert.True(order.Observe(deadline - 500, itemFirst ? 1 : 0, itemFirst ? 1000 : 760, itemFirst ? Source : null));
        Assert.Equal(eligible, order.Observe(deadline + offset, 1, 760, Source));
        Assert.Equal(eligible, order.Received(2468, 1, 1, 760, Source));
    }

    [Fact]
    public void A_receipt_needs_continuous_observation_of_the_same_one_new_piece()
    {
        var order = new CompanyGearOrder(Order, Source.Page, 1UL << Source.Slot, 500);
        Assert.True(order.Observe(500, 0, 1000, null));
        Assert.False(order.AwaitingDebit);
        Assert.True(order.Observe(650, 1, 1000, Source));
        Assert.True(order.AwaitingDebit);
        Assert.True(order.Observe(750, 1, 760, Source));
        Assert.False(order.AwaitingDebit);
        Assert.False(order.Observe(850, 0, 760, null));
        Assert.False(order.Observe(950, 1, 760, Source));
        var late = new CompanyGearOrder(Order, Source.Page, 1UL << Source.Slot, 500);
        Assert.True(late.Observe(550, 1, 1000, Source));
        Assert.False(late.Observe(30_500, 1, 760, Source));
        Assert.False(late.AwaitingDebit);
        var other = new CompanyGearOrder(Order, Source.Page, 1UL << Source.Slot, 500);
        Assert.False(other.Observe(800, 2, 760, Source));
        Assert.False(other.Observe(900, 1, 760, Source));
        var paidFirst = new CompanyGearOrder(Order, Source.Page, 1UL << Source.Slot, 500);
        Assert.True(paidFirst.Observe(620, 0, 760, null));
        Assert.False(paidFirst.AwaitingDebit);
        Assert.True(paidFirst.Observe(900, 1, 760, Source));
        Assert.False(paidFirst.Observe(950, 1, 1000, Source));
    }

    [Fact]
    public void Match_the_one_new_piece_and_the_exact_gil_debit_to_a_previously_empty_slot()
    {
        Assert.True(Expected.Received(2468, 1, 1, 760, Source));
        Assert.False(Expected.Received(2468, 1, 1, 761, Source));
        Assert.False(Expected.Received(2468, 1, 1, null, Source));
        Assert.False(Expected.Received(2468, 1, 2, 760, Source));
        Assert.False(Expected.Received(2468, 1, null, 760, Source));
        Assert.False(Expected.Received(2468, 2, 1, 760, Source));
        Assert.False(Expected.Received(1958, 1, 1, 760, Source));
        Assert.False(Expected.Received(2468, 1, 1, 760, null));
        Assert.False(Expected.Received(2468, 1, 1, 760, Source with { Page = 3501 }));
        foreach (var slot in new[] { -22, -1, 0, 41, 43, 64, 106 })
            Assert.False(Expected.Received(2468, 1, 1, 760, Source with { Slot = slot }));
        Assert.False((Expected with { Order = Order with { Before = 1 } }).Received(2468, 1, 2, 760, Source));
        Assert.False((Expected with { Order = Order with { Count = 2 } }).Received(2468, 2, 2, 520, Source));
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(1, 1, false)] // the player's own, with materia or in high quality in a gearset
    [InlineData(1, 0, true)] // plain: bought before a restart, or never used
    [InlineData(2, 1, true)]
    [InlineData(1, null, true)] // the gearsets can't be read
    [InlineData(0, null, false)]
    public void Only_a_piece_that_could_be_handed_in_keeps_the_run_from_buying_one(int held, int? kept, bool blocks)
        => Assert.Equal(blocks, new ArmouryCopies(held, kept).Blocks);

    [Theory]
    [InlineData(0, 0, true, false, (int)GearPurchase.Buy)]
    [InlineData(1, 1, true, false, (int)GearPurchase.Buy)]
    [InlineData(1, 0, true, false, (int)GearPurchase.InChest)]
    [InlineData(1, 0, false, false, (int)GearPurchase.InChest)]
    [InlineData(0, 0, true, true, (int)GearPurchase.InChest)] // bought on this expedition, wherever it is now
    [InlineData(0, 0, false, false, (int)GearPurchase.Unreadable)]
    [InlineData(1, 1, false, false, (int)GearPurchase.Unreadable)]
    public void A_refused_order_gives_the_reason_that_fits(int held, int kept, bool readable, bool boughtBefore, int expected)
        => Assert.Equal((GearPurchase)expected, new ArmouryCopies(held, kept).Check(readable, boughtBefore));

    /// <summary>The game can't tell a bought plain piece from the gearset's own, so it would be bought again and again and never handed in.</summary>
    [Theory]
    [InlineData(0, 0, true)] // the gearset's piece is worn, or lies in the bags
    [InlineData(1, 0, true)]
    [InlineData(2, 1, true)]
    [InlineData(0, 0, false)]
    public void A_plain_piece_of_a_gearset_is_not_bought_again_and_the_reason_says_so(int held, int kept, bool readable)
    {
        var copies = new ArmouryCopies(held, kept, InGearset: true);
        Assert.Equal(GearPurchase.InGearset, copies.Check(readable, boughtBefore: false));
        Assert.Equal(GearPurchase.InChest, copies.Check(readable, boughtBefore: true));
    }

    /// <summary>A copy that could be one the run got before keeps it from getting another; the player's own, told apart from a new one, doesn't.</summary>
    [Theory]
    [InlineData(true, true, (int)GearPurchase.InChest)] // got before a restart
    [InlineData(true, false, (int)GearPurchase.InChest)] // the other quality, free to be handed in
    [InlineData(false, true, (int)GearPurchase.InGearset)]
    [InlineData(false, false, (int)GearPurchase.Buy)] // materia, dye, glamour, or the gearset's in the other quality
    public void One_copy_in_the_chest_gives_the_answer(bool canHandIn, bool likeNew, int expected)
        => Assert.Equal((GearPurchase)expected, new ArmouryCopies(1, 0).See(canHandIn, likeNew).Check(readable: true, boughtBefore: false));

    [Theory]
    [InlineData(true, true, (int)GearPurchase.Buy)]
    [InlineData(false, true, (int)GearPurchase.InGearset)] // bought before: the game counts it as the gearset's
    [InlineData(false, false, (int)GearPurchase.Buy)]
    public void A_copy_in_the_bags_only_tells_of_a_gearset(bool canHandIn, bool likeNew, int expected)
        => Assert.Equal((GearPurchase)expected, new ArmouryCopies(0, 0).SeeInBags(canHandIn, likeNew).Check(readable: true, boughtBefore: false));

    [Fact]
    public void The_slot_proof_rejects_busy_or_rearranged_sections_and_invalid_pages()
    {
        var order = Expected with { EmptySlots = Expected.EmptySlots | 1UL };
        Assert.Equal(Source, order.NewSlot(Source.Page, 1UL));
        Assert.Null(order.NewSlot(Source.Page + 1, 1UL));
        Assert.Null(order.NewSlot(Source.Page, 0));
        Assert.Null(order.NewSlot(Source.Page, order.EmptySlots));
        Assert.Null(order.NewSlot(Source.Page, 3UL));
        Assert.Equal(new ArmourySlot(Source.Page, 63), (Expected with { EmptySlots = 1UL << 63 }).NewSlot(Source.Page, 0));
    }

    [Fact]
    public void A_pending_transfer_cannot_outlive_a_loading_screen_or_busy_scene()
    {
        var move = new CompanyGearMove(2468, Source);
        Assert.Equal(GearMoveStep.Wait, move.Next(1500, idle: false, safeSource: true, room: true));
        Assert.False(move.Expired(31499));
        Assert.True(move.Expired(31500));
        move.Sent(1800);
        Assert.False(move.Expired(11799));
        Assert.True(move.Expired(11800));
        move.Interrupt();
        Assert.True(move.Expired(2100));
        Assert.Equal(GearMoveStep.Stop, move.Check(2100, true, true, 1));
    }

    [Theory]
    [InlineData("ArmouryBoard", "Close your Armoury Chest so Bronze Alembic can be moved into your bags")]
    [InlineData("InventoryBuddy", "Close your chocobo saddlebag so Bronze Alembic can be moved into your bags")]
    [InlineData("ContextMenu", "Close the item menu so Bronze Alembic can be moved into your bags")]
    [InlineData("InventoryContext", "Close the item menu so Bronze Alembic can be moved into your bags")]
    [InlineData("InputNumeric", "Close the number window so Bronze Alembic can be moved into your bags")]
    [InlineData("Inventory", null)]
    public void The_window_that_holds_the_move_up_is_named(string open, string? status)
        => Assert.Equal(status, CompanyGearMove.HeldUpBy(window => window == open, "Bronze Alembic"));

    [Fact]
    public void Dispatch_once_then_wait_for_both_sides_of_the_move_in_either_order()
    {
        foreach (var destinationFirst in new[] { true, false })
        {
            var move = new CompanyGearMove(2468, Source);
            Assert.Equal(GearMoveStep.Wait, move.Next(1250, idle: false, safeSource: true, room: true));
            Assert.Equal(GearMoveStep.Send, move.Next(1500, idle: true, safeSource: true, room: true));
            move.Sent(1500);
            Assert.Equal(GearMoveStep.Wait, move.Next(1600, true, true, true));
            Assert.Equal(GearMoveStep.Wait, move.Check(1650, !destinationFirst, destinationFirst, destinationFirst ? 2 : 0));
            Assert.Equal(GearMoveStep.Wait, move.Check(1750, true, true, 2));
            Assert.Equal(GearMoveStep.Done, move.Check(1850, true, true, 1));
        }
    }

    [Fact]
    public void No_dispatch_with_lost_ownership_no_room_or_an_expired_receipt_and_no_retry_on_timeout()
    {
        var move = new CompanyGearMove(1958, Source);
        Assert.Equal(GearMoveStep.Leave, move.Next(1001, true, false, true));
        Assert.Equal(GearMoveStep.Leave, move.Next(1001, true, true, false));
        Assert.Equal(GearMoveStep.Leave, move.Next(31001, true, true, true));
        move.Sent(1800);
        Assert.Equal(GearMoveStep.Stop, move.Check(11800, false, true, 1));
        Assert.Equal(GearMoveStep.Stop, move.Check(11800, true, false, 1));
        Assert.Equal(GearMoveStep.Stop, move.Next(11800, true, true, true));
    }

    [Fact]
    public void The_rest_of_the_vendors_list_takes_no_time_from_the_move()
    {
        var move = new CompanyGearMove(2468, Source);
        Assert.False(move.Expired(39_999));
        // The vendor is left and the piece tried for the first time.
        Assert.Equal(GearMoveStep.Wait, move.Next(40_000, idle: false, safeSource: true, room: true));
        Assert.Equal(GearMoveStep.Send, move.Next(45_000, idle: true, safeSource: true, room: true));
        Assert.Equal(GearMoveStep.Leave, move.Next(70_000, idle: true, safeSource: true, room: true));
        move.Interrupt();
        Assert.Equal(GearMoveStep.Leave, move.Next(70_001, idle: true, safeSource: true, room: true));
    }

    [Fact]
    public void A_piece_that_was_never_moved_is_left_and_a_move_that_was_sent_needs_a_look()
    {
        var left = new CompanyGearMove(2468, Source);
        left.Interrupt();
        Assert.Equal(GearMoveStep.Leave, left.Next(1100, idle: true, safeSource: true, room: true));
        var sent = new CompanyGearMove(2468, Source);
        sent.Sent(1100);
        sent.Interrupt();
        Assert.Equal(GearMoveStep.Stop, sent.Check(1200, sourceEmpty: true, arrived: true, total: 1));
        Assert.Equal(GearMoveStep.Stop, sent.Next(1200, idle: true, safeSource: true, room: true));
    }
}
