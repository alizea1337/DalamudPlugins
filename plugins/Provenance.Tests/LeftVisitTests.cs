using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The windows of a vendor a run was stopped at: closed after the run has ended, and never one of a later visit, of another
/// activity or one the player opened.
/// </summary>
public sealed class LeftVisitTests
{
    private const ulong Vendor = 0x1000, OtherNpc = 0x2000, Nobody = 0;
    private static readonly DateTime Stop = DateTime.UnixEpoch;
    private readonly LeftVisit visit = new();

    private static DateTime After(double seconds) => Stop.AddSeconds(seconds);

    private bool CloseNow(double seconds, ulong with = Vendor, bool open = false, bool occupied = false, bool hold = false)
        => visit.CloseNow(After(seconds), with, open, occupied, hold);

    [Fact]
    public void The_menu_that_comes_back_after_the_shop_is_closed_too()
    {
        visit.Begin(Vendor, Stop, answerBy: Stop);

        // The stop's own close, and each one after it, gets a moment to land.
        Assert.False(CloseNow(0, open: true, occupied: true));
        Assert.True(CloseNow(0.3, open: true, occupied: true));
        Assert.False(CloseNow(0.5, open: true, occupied: true));
        Assert.True(CloseNow(0.6, open: true, occupied: true));
        // The shop is gone, its menu not back yet.
        Assert.False(CloseNow(1, occupied: true));
        Assert.True(CloseNow(1.1, open: true, occupied: true));
        Assert.True(visit.Active);
    }

    [Fact]
    public void Once_the_character_is_free_a_window_of_the_same_vendor_is_the_players()
    {
        visit.Begin(Vendor, Stop, answerBy: Stop);
        Assert.True(CloseNow(0.3, open: true, occupied: true));

        // Asked every frame: free between two closes is free.
        Assert.False(CloseNow(0.4));

        Assert.False(visit.Active);
        Assert.False(CloseNow(1, open: true, occupied: true));
    }

    [Fact]
    public void Nothing_is_closed_while_the_game_or_another_activity_or_a_question_holds_it_back()
    {
        visit.Begin(Vendor, Stop, answerBy: Stop);

        Assert.False(CloseNow(0.5, open: true, occupied: true, hold: true));
        Assert.True(CloseNow(0.6, open: true, occupied: true));

        // Held back while the visit ends by itself: what opens afterwards belongs to whoever opened it.
        Assert.False(CloseNow(0.7, hold: true));
        Assert.False(CloseNow(1, open: true, occupied: true));
    }

    [Fact]
    public void With_somebody_else_it_is_over_at_once()
    {
        visit.Begin(Vendor, Stop, answerBy: Stop);

        Assert.False(CloseNow(1, with: OtherNpc, open: true, occupied: true));

        Assert.False(visit.Active);
        Assert.False(CloseNow(1.1, open: true, occupied: true));
    }

    [Fact]
    public void A_window_nobody_is_known_to_have_opened_is_left_alone()
    {
        visit.Begin(Vendor, Stop, answerBy: Stop);

        Assert.False(CloseNow(1, with: Nobody, open: true, occupied: true));
        Assert.True(CloseNow(1.1, open: true, occupied: true));
    }

    [Fact]
    public void A_talk_the_game_has_not_answered_yet_is_waited_for()
    {
        visit.Begin(Vendor, Stop, answerBy: After(1));

        Assert.False(CloseNow(0.1));
        Assert.True(CloseNow(0.3, open: true, occupied: true));
        // The answer came and is closed: from here on a free character means it is over.
        Assert.False(CloseNow(0.6));
        Assert.False(visit.Active);
    }

    [Fact]
    public void An_answer_that_never_comes_is_not_waited_for_longer()
    {
        visit.Begin(Vendor, Stop, answerBy: After(1));

        Assert.False(CloseNow(0.9));
        Assert.True(visit.Active);
        Assert.False(CloseNow(1));
        Assert.False(visit.Active);
    }

    [Fact]
    public void The_menu_that_comes_back_a_moment_after_the_windows_were_gone_is_closed()
    {
        visit.Begin(Vendor, Stop);

        // Nothing is open and the character is free, but the shop closed only just now.
        Assert.False(CloseNow(0.02));
        Assert.False(CloseNow(0.3));
        Assert.True(CloseNow(0.4, open: true, occupied: true));
        // It came back and is closed: from here on a free character means it is over.
        Assert.False(CloseNow(0.7));
        Assert.False(visit.Active);
    }

    [Fact]
    public void A_window_opened_a_second_after_the_visit_is_the_players()
    {
        visit.Begin(Vendor, Stop);

        Assert.False(CloseNow(0.5));
        Assert.False(CloseNow(1));
        Assert.False(visit.Active);
        Assert.False(CloseNow(1.1, open: true, occupied: true));
    }

    [Fact]
    public void After_five_seconds_a_window_that_will_not_close_stays()
    {
        visit.Begin(Vendor, Stop, answerBy: Stop);

        Assert.True(CloseNow(5, open: true, occupied: true));
        Assert.False(CloseNow(5.5, open: true, occupied: true));
        Assert.False(visit.Active);
    }

    [Fact]
    public void A_new_visit_ends_the_leaving_of_the_last_one()
    {
        visit.Begin(Vendor, Stop, answerBy: Stop);
        visit.End();

        Assert.False(visit.Active);
        Assert.False(CloseNow(1, open: true, occupied: true));
    }

    [Fact]
    public void Without_a_vendor_there_is_nothing_to_leave()
    {
        visit.Begin(Nobody, Stop, answerBy: Stop);

        Assert.False(visit.Active);
        Assert.False(CloseNow(1, with: Nobody, open: true, occupied: true));
    }
}
