using System;
using Provenance.Modules.GrandCompany.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class CompanyMissionBoardTests
{
    private static readonly DateTimeOffset BeforeReset = new(2026, 11, 30, 19, 59, 59, TimeSpan.Zero);

    [Theory]
    [InlineData(100, 4650, 3, 100, 200)]
    [InlineData(200, 4650, 3, 100, 200)]
    [InlineData(101, 4650, 3, 100, null)]
    [InlineData(100, 4651, 3, 100, null)]
    [InlineData(100, 4650, 1, 100, null)]
    public void The_starred_reward_uses_the_same_base_request_and_applies_the_star_once(
        int listed, uint detailedItem, int quantity, int baseReward, int? expected)
    {
        var row = new CompanyMissionRow(7, 4650, 3, true, true, listed, 840, true);
        Assert.Equal(expected, row.NormalQualitySeals(detailedItem, quantity, baseReward));
    }

    [Fact]
    public void A_daily_board_preserves_the_full_request_and_leaves_out_delivered_and_locked_jobs()
    {
        var slots = new CompanyMissionRow[11];
        slots[0] = new(0, 3742, 1, false, false, 8, 420, true);
        slots[7] = new(7, 4650, 3, true, true, 16, 840, true);
        slots[8] = new(8, 5106, 10, true, false, 12, 0, true);

        var day = new CompanyMissionBoard().Read(2, BeforeReset, slots);

        Assert.NotNull(day);
        Assert.Equal((byte)2, day.Company);
        Assert.Equal(BeforeReset.AddSeconds(1), day.Reset);
        Assert.Equal(new CompanyRequest[] { new(15, 4650, 3, true, 16, 840), new(16, 5106, 10, false, 12, 0) },
            day.Requests);
    }

    [Theory]
    [InlineData(11, 5106, 10)]
    [InlineData(8, 5106, 0)]
    [InlineData(8, 5106, 256)]
    public void An_unidentified_or_incomplete_unlocked_request_invalidates_the_whole_board(int position, uint item, int required)
    {
        var slots = new CompanyMissionRow[11];
        slots[7] = new(7, 4650, 3, true, false, 8, 420, true);
        slots[8] = new(position, item, required, true, false, 12, 840, true);
        Assert.Null(new CompanyMissionBoard().Read(1, BeforeReset, slots));
    }

    [Fact]
    public void A_sparse_list_uses_the_populated_rows_job_and_ignores_empty_placeholders()
    {
        var slots = new CompanyMissionRow[11];
        slots[8] = new(9, 5509, 10, true, false, 12, 840, true);
        slots[9] = new(9, 0, 0, false, false, 0, 0, true);
        slots[10] = new(10, 0, 0, true, false, 0, 0, true);
        var day = new CompanyMissionBoard().Read(1, BeforeReset, slots);
        Assert.NotNull(day);
        Assert.Equal(new CompanyRequest(17, 5509, 10, false, 12, 840), Assert.Single(day.Requests));
    }

    [Fact]
    public void A_board_left_open_across_the_company_reset_expires_until_reopened()
    {
        var board = new CompanyMissionBoard();
        var slots = new CompanyMissionRow[11];
        var atReset = new DateTimeOffset(2026, 11, 30, 21, 0, 0, TimeSpan.FromHours(1));
        Assert.NotNull(board.Read(1, BeforeReset, slots));
        Assert.Null(board.Read(1, atReset, slots));
        Assert.Null(board.Read(1, atReset.AddMinutes(2), slots));
        board.Closed();
        var fresh = board.Read(1, atReset, slots);
        Assert.NotNull(fresh);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 20, 0, 0, TimeSpan.Zero), fresh.Reset);
        Assert.Empty(fresh.Requests);
    }

    [Fact]
    public void The_officers_list_must_match_on_distinct_frames_before_selection_or_completion()
    {
        var board = new CompanyMissionBoard();
        var rows = new CompanyMissionRow[11];
        CompanyDay? Observe(ulong frame) => board.ReadStable(1, BeforeReset, rows, 72, 4, frame, (long)frame * 500);
        Assert.Null(Observe(1));
        Assert.Null(Observe(1));
        rows[0] = new(0, 100, 1, true, false, 8, 420, true);
        Assert.Null(Observe(2));
        Assert.Single(Observe(3)!.Requests);
        rows[0] = default;
        Assert.Null(Observe(4));
        Assert.Null(Observe(4));
        rows[0] = new(0, 100, 1, true, false, 8, 420, true);
        Assert.Null(Observe(5));
        Assert.Single(Observe(6)!.Requests);
        Assert.Null(board.ReadStable(1, BeforeReset, rows, 73, 4, 7, 3500));
        Assert.Null(board.ReadStable(1, BeforeReset, rows, 73, 5, 8, 4000));
    }

    [Theory]
    [InlineData(8, 8, 0, true)]
    [InlineData(8, 8, 8, true)]
    [InlineData(8, 8, 99, false)]
    [InlineData(8, 99, 0, false)]
    public void A_board_open_on_the_first_frame_must_belong_to_the_officer(ulong officer, ulong target, ulong scene, bool expected)
    {
        var board = new CompanyMissionBoard();
        var rows = new CompanyMissionRow[11];
        var ours = CompanyMissionBoard.WithOfficer(officer, target, scene);
        var first = board.ReadStable(1, BeforeReset, rows, 72, 4, 1, 500);
        Assert.Equal(expected ? OfficerBoard.Waiting : OfficerBoard.Foreign, CompanyMissionBoard.Inspect(ours, 0, 4, 1, first));
        var stable = board.ReadStable(1, BeforeReset, rows, 72, 4, 2, 1000);
        Assert.Equal(expected ? OfficerBoard.Ready : OfficerBoard.Foreign, CompanyMissionBoard.Inspect(ours, 4, 4, 1, stable));
        Assert.Equal(OfficerBoard.Foreign, CompanyMissionBoard.Inspect(ours, 4, 5, 1, stable));
    }

    [Fact]
    public void Missing_rows_must_hold_for_four_hundred_milliseconds_across_framework_frames()
    {
        var board = new CompanyMissionBoard();
        var rows = new CompanyMissionRow[11];
        CompanyDay? Sample(ulong frame, long ms) => board.ReadStable(1, BeforeReset, rows, 72, 4, frame, ms);
        rows[0] = new(0, 100, 1, true, false, 8, 420, true);
        Assert.Null(Sample(1, 0));
        Assert.Null(Sample(2, 16));
        Assert.Single(Sample(3, 400)!.Requests);
        rows[0] = default;
        Assert.Null(Sample(4, 420));
        Assert.Null(Sample(5, 436));
        Assert.Null(Sample(6, 452));
        Assert.Null(Sample(7, 819));
        Assert.Empty(Sample(8, 820)!.Requests);
    }
}
