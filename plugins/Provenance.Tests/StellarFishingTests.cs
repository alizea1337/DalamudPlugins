using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Fishing;
using Provenance.Modules.Cosmic.Logic;
using Xunit;
using static Provenance.Tests.CosmicFisherTests;

namespace Provenance.Tests;

/// <summary>A fisher's own mission under way: its stop rules, where it stands, and what follows a fishing session.</summary>
public class StellarFishingTests
{
    private static StellarState State(GatherGoal goal, Tier rank, double? left = 900, bool fishIn = false, bool baitOut = false, bool nothingLeft = false,
        bool medalWaitOver = false)
        => new() { Goal = goal, Rank = rank, SecondsLeft = left, FishIn = fishIn, BaitOut = baitOut, NothingLeft = nothingLeft, MedalWaitOver = medalWaitOver };

    private static StellarVerdict Verdict(StellarState s) => StellarGathering.Decide(s).Verdict;

    public static readonly TheoryData<GatherGoal> SupportedKinds = new()
    {
        GatherGoal.FishVariety, GatherGoal.FishSpecified, GatherGoal.FishAny, GatherGoal.FishVarietyLimitedBait, GatherGoal.FishLargestLimitedBait,
        GatherGoal.FishCollectablesLimitedBait, GatherGoal.FishSize, GatherGoal.FishLargest, GatherGoal.FishNumberAndSize, GatherGoal.FishCollectables,
    };

    // ------------------------------------------------------------------ stop rules

    [Theory]
    [MemberData(nameof(SupportedKinds))]
    public void Gold_is_reported_right_away_on_every_fisher_kind(GatherGoal goal)
        => Assert.Equal((StellarVerdict.Report, "gold reached"), StellarGathering.Decide(State(goal, Tier.Gold)));

    [Theory]
    [InlineData(GatherGoal.FishVariety)]
    [InlineData(GatherGoal.FishSpecified)]
    [InlineData(GatherGoal.FishAny)]
    public void A_fisher_time_attack_is_reported_the_moment_the_game_shows_a_medal(GatherGoal goal)
    {
        Assert.Equal((StellarVerdict.Report, "the fish are in"), StellarGathering.Decide(State(goal, Tier.Bronze, fishIn: true)));
        Assert.Equal(StellarVerdict.Report, Verdict(State(goal, Tier.Silver, fishIn: true)));
        // The medal goes, whatever the tally says (it may have missed a fish the game counted).
        Assert.Equal((StellarVerdict.Report, "the fish are in"), StellarGathering.Decide(State(goal, Tier.Bronze)));
        // The tally's fish in but no medal yet: the run waits for the game (and calls it a miscount after the wait), the rules don't abandon it.
        Assert.Equal(StellarVerdict.KeepGathering, Verdict(State(goal, Tier.None, fishIn: true)));
        Assert.Equal(StellarVerdict.KeepGathering, Verdict(State(goal, Tier.None, fishIn: true, medalWaitOver: true)));
    }

    [Theory]
    [InlineData(GatherGoal.FishVarietyLimitedBait)]
    [InlineData(GatherGoal.FishLargestLimitedBait)]
    [InlineData(GatherGoal.FishCollectablesLimitedBait)]
    public void Limited_bait_gone_reports_whatever_medal_or_abandons_below_bronze(GatherGoal goal)
    {
        Assert.Equal((StellarVerdict.Report, "the mission's bait ran out, reporting silver"), StellarGathering.Decide(State(goal, Tier.Silver, baitOut: true)));
        Assert.Equal(StellarVerdict.Report, Verdict(State(goal, Tier.Bronze, baitOut: true)));
        Assert.Equal((StellarVerdict.Abandon, "the mission's bait ran out, below bronze"), StellarGathering.Decide(State(goal, Tier.None, baitOut: true)));
        Assert.Equal(StellarVerdict.KeepGathering, Verdict(State(goal, Tier.Silver)));
    }

    [Theory]
    [InlineData(GatherGoal.FishSize)]
    [InlineData(GatherGoal.FishLargest)]
    [InlineData(GatherGoal.FishNumberAndSize)]
    [InlineData(GatherGoal.FishCollectables)]
    public void Size_and_collectable_kinds_fish_on_until_gold_or_the_time(GatherGoal goal)
    {
        Assert.Equal(StellarVerdict.KeepGathering, Verdict(State(goal, Tier.Silver, left: 600)));
        Assert.Equal(StellarVerdict.Report, Verdict(State(goal, Tier.Silver, left: 20)));
        Assert.Equal(StellarVerdict.Abandon, Verdict(State(goal, Tier.None, left: 20)));
    }

    [Fact]
    public void A_fisher_stops_with_more_time_left_than_a_gatherer()
    {
        Assert.Equal(30, StellarGathering.ReportMargin(GatherGoal.FishSize));
        Assert.Equal(StellarGathering.ReportMarginSeconds, StellarGathering.ReportMargin(GatherGoal.Chains));
        Assert.Equal((StellarVerdict.Report, "only 30 seconds left, reporting bronze"), StellarGathering.Decide(State(GatherGoal.FishSize, Tier.Bronze, left: 30)));
        Assert.Equal(StellarVerdict.KeepGathering, Verdict(State(GatherGoal.FishSize, Tier.Bronze, left: 31)));
        // The gatherers' margin stays as it was.
        Assert.Equal(StellarVerdict.KeepGathering, Verdict(State(GatherGoal.Chains, Tier.Bronze, left: 20)));
    }

    [Fact]
    public void Nothing_left_that_counts_reports_what_is_there()
    {
        Assert.Equal((StellarVerdict.Report, "no fish left at the hole counts for it, reporting bronze"),
            StellarGathering.Decide(State(GatherGoal.FishVarietyLimitedBait, Tier.Bronze, nothingLeft: true)));
        Assert.Equal(StellarVerdict.Abandon, Verdict(State(GatherGoal.FishSpecified, Tier.None, nothingLeft: true)));
    }

    [Fact]
    public void A_variety_with_limited_bait_ends_once_every_kind_is_caught_and_the_medal_had_time_to_show()
    {
        Assert.Equal((StellarVerdict.Report, "every fish it asks for is caught, reporting silver"),
            StellarGathering.Decide(State(GatherGoal.FishVarietyLimitedBait, Tier.Silver, fishIn: true)));
        // The medal comes a moment after the last catch: no medal yet is waited for, not given up on.
        Assert.Equal(StellarVerdict.KeepGathering, Verdict(State(GatherGoal.FishVarietyLimitedBait, Tier.None, fishIn: true)));
        Assert.Equal((StellarVerdict.Abandon, "every fish it asks for is caught, below bronze"),
            StellarGathering.Decide(State(GatherGoal.FishVarietyLimitedBait, Tier.None, fishIn: true, medalWaitOver: true)));
    }

    [Theory]
    [InlineData(GatherGoal.Chains)]
    [InlineData(GatherGoal.Items)]
    [InlineData(GatherGoal.TimeAttack)]
    [InlineData(GatherGoal.Collectables)]
    public void The_fishers_flags_leave_a_gatherers_mission_as_it_was(GatherGoal goal)
    {
        foreach (var rank in new[] { Tier.None, Tier.Bronze, Tier.Silver })
            Assert.Equal(StellarGathering.Decide(State(goal, rank)), StellarGathering.Decide(State(goal, rank, fishIn: true, baitOut: true, nothingLeft: true, medalWaitOver: true)));
    }

    // ------------------------------------------------------------------ places to stand

    private static FishingStand Stand(float x, float z, float faceX = 0, float faceZ = 2) => new(new Vector3(x, 10, z), new Vector3(x + faceX, 10, z + faceZ));

    [Fact]
    public void A_stand_faces_its_point()
    {
        Assert.Equal(0f, FisherStands.Facing(Stand(0, 0, 0, 2)), 4);
        Assert.Equal(MathF.PI / 2, FisherStands.Facing(Stand(0, 0, 2, 0)), 4);
        Assert.Equal(-MathF.PI / 2, FisherStands.Facing(Stand(5, 5, -3, 0)), 4);
        Assert.Equal(MathF.PI, MathF.Abs(FisherStands.Facing(Stand(0, 0, 0, -1))), 4);
    }

    [Fact]
    public void The_nearest_stand_that_has_not_failed_comes_first()
    {
        var stands = new[] { Stand(0, 0), Stand(20, 0), Stand(40, 0) };
        Assert.Equal(1, FisherStands.Choose(stands, new Vector3(22, 10, 0), new HashSet<int>()));
        Assert.Equal(2, FisherStands.Choose(stands, new Vector3(22, 10, 0), new HashSet<int> { 1 }));
        Assert.Equal(-1, FisherStands.Choose(stands, new Vector3(22, 10, 0), new HashSet<int> { 0, 1, 2 }));
        Assert.Equal(0, FisherStands.Choose(stands, null, new HashSet<int>()));
    }

    [Fact]
    public void The_stand_that_worked_last_time_comes_first_unless_it_failed()
    {
        var stands = new[] { Stand(0, 0), Stand(20, 0), Stand(40, 0) };
        var remembered = new Vector3(40.5f, 10, 0.4f);
        Assert.Equal(2, FisherStands.Matching(stands, remembered));
        Assert.Equal(-1, FisherStands.Matching(stands, new Vector3(30, 10, 0)));
        Assert.Equal(2, FisherStands.Choose(stands, new Vector3(1, 10, 0), new HashSet<int>(), remembered));
        Assert.Equal(0, FisherStands.Choose(stands, new Vector3(1, 10, 0), new HashSet<int> { 2 }, remembered));
        // A remembered place the table no longer has: the nearest.
        Assert.Equal(0, FisherStands.Choose(stands, new Vector3(1, 10, 0), new HashSet<int>(), new Vector3(300, 10, 0)));
    }

    [Fact]
    public void After_wary_fish_the_next_stand_is_far_enough_away()
    {
        var stands = new[] { Stand(0, 0), Stand(4, 0), Stand(15, 0), Stand(60, 0) };
        // From stand 0: stand 1 is too close; stand 2 is the nearest at least ten yalms away, even with stand 0 remembered.
        Assert.Equal(2, FisherStands.Choose(stands, new Vector3(0, 10, 0), new HashSet<int>(), stands[0].Position, waryFrom: stands[0].Position));
        Assert.Equal(3, FisherStands.Choose(stands, new Vector3(0, 10, 0), new HashSet<int> { 2 }, waryFrom: stands[0].Position));
    }

    // ------------------------------------------------------------------ after a session

    [Fact]
    public void A_session_that_got_every_fish_hands_over_to_the_stop_rules()
    {
        Assert.Equal(FisherNext.FishIn, FisherStands.AfterSession(CatchEnd.Done, 0, 10, false, 0, 0, null).Next);
        // Over early by the tally: fish on, a few times at most.
        Assert.Equal(FisherNext.Fish, FisherStands.AfterSession(CatchEnd.Done, 3, 10, false, 0, 0, null).Next);
        Assert.Equal(FisherNext.Fail, FisherStands.AfterSession(CatchEnd.Done, 3, 10, false, 0, FisherStands.MaxRestarts, null).Next);
    }

    [Theory]
    [InlineData(CatchEnd.Wary, "the fish became wary")]
    [InlineData(CatchEnd.Amiss, "the fish sense something amiss")]
    [InlineData(CatchEnd.CantCast, "the line can't be cast here")]
    public void Wary_amiss_and_no_cast_move_to_another_stand_a_few_times(CatchEnd end, string why)
    {
        Assert.Equal((FisherNext.NextStand, why), FisherStands.AfterSession(end, 5, 10, false, FisherStands.MaxMoves - 1, 0, null));
        Assert.Equal(FisherNext.Fail, FisherStands.AfterSession(end, 5, 10, false, FisherStands.MaxMoves, 0, null).Next);
    }

    [Fact]
    public void Out_of_bait_is_the_stop_rule_only_when_the_bait_is_limited_and_gone()
    {
        Assert.Equal(FisherNext.BaitOut, FisherStands.AfterSession(CatchEnd.NoBait, 5, 0, true, 0, 0, null).Next);
        Assert.Equal((FisherNext.Fail, "The mission's bait ran out"), FisherStands.AfterSession(CatchEnd.NoBait, 5, 0, false, 0, 0, null));
        // Some of it still in the bags (the other bait of two): fish on.
        Assert.Equal(FisherNext.Fish, FisherStands.AfterSession(CatchEnd.NoBait, 5, 3, true, 0, 0, null).Next);
    }

    [Fact]
    public void Nothing_counting_any_more_and_failures_say_so()
    {
        Assert.Equal(FisherNext.NothingLeft, FisherStands.AfterSession(CatchEnd.NoTargets, 2, 10, false, 0, 0, null).Next);
        Assert.Equal((FisherNext.Fail, "Your Fisher level is too low."), FisherStands.AfterSession(CatchEnd.Stopped, 2, 10, false, 0, 0, "Your Fisher level is too low."));
        // A failure wins over a signal that would otherwise move on.
        Assert.Equal(FisherNext.Fail, FisherStands.AfterSession(CatchEnd.Wary, 2, 10, false, 0, 0, "Rod fishing can't read the bites.").Next);
        Assert.Equal(FisherNext.Fail, FisherStands.AfterSession(CatchEnd.WindowClosed, 2, 10, false, 0, 0, null).Next);
        Assert.Equal(FisherNext.Fail, FisherStands.AfterSession(CatchEnd.Stopped, 2, 10, false, 0, 0, null).Next);
    }

    // ------------------------------------------------------------------ bait and skipping

    [Fact]
    public void Bait_left_counts_only_the_bait_the_fishing_casts()
    {
        var have = new Dictionary<uint, int> { [45947] = 3, [45948] = 40 };
        int Have(uint id) => have.GetValueOrDefault(id);
        var a = FishCases.Fish(45693, Tug.Weak, HookSet.Precise, bait: 45947);
        var b = FishCases.Fish(45694, Tug.Strong, HookSet.Powerful, bait: 45948);
        FishInfo? Data(uint id) => new[] { a, b }.FirstOrDefault(f => f.ItemId == id);
        var twoBaits = new[] { new MissionBait(45947, 5), new MissionBait(45948, 20) };
        // "So many fish" casts the first bait only: the second, never cast, isn't bait left.
        var any = FisherMissions.Plan(Fisher(1, GatherGoal.FishAny, count: 10, baits: twoBaits), Data).Catch;
        Assert.Equal(new uint[] { 45947 }, FisherMissions.CastBaits(any));
        Assert.Equal(3, FisherMissions.BaitLeft(any, Have));
        have[45947] = 0;
        Assert.Equal(0, FisherMissions.BaitLeft(any, Have));
        // Named fish on their own bait each: both count.
        have[45947] = 3;
        var named = FisherMissions.Plan(Fisher(2, GatherGoal.FishVarietyLimitedBait, variety: 2, area: new uint[] { 45693, 45694 }, baits: twoBaits), Data).Catch;
        Assert.Equal(new uint[] { 45947, 45948 }, FisherMissions.CastBaits(named).OrderBy(x => x));
        Assert.Equal(43, FisherMissions.BaitLeft(named, Have));
    }

    [Fact]
    public void Limited_bait_goes_by_the_kind_or_by_the_counts_handed_out()
    {
        Assert.True(FisherMissions.HasLimitedBait(Fisher(1, GatherGoal.FishLargestLimitedBait, area: new uint[] { 1 }, baits: new[] { new MissionBait(45947, 5) })));
        Assert.True(FisherMissions.HasLimitedBait(Fisher(2, GatherGoal.FishSize, area: new uint[] { 1 }, baits: new[] { new MissionBait(45947, 20) })));
        Assert.False(FisherMissions.HasLimitedBait(Fisher(3, GatherGoal.FishSize, area: new uint[] { 1 },
            baits: new[] { new MissionBait(45947, MissionBait.UnlimitedCount), new MissionBait(45948, MissionBait.UnlimitedCount) })));
        // A kind with limited bait counts as such even if the counts read as unlimited.
        Assert.True(FisherMissions.HasLimitedBait(Fisher(4, GatherGoal.FishCollectablesLimitedBait, area: new uint[] { 1 })));
    }

    [Fact]
    public void A_mission_counting_its_hole_can_tell_a_stray_fish()
    {
        Assert.True(FisherMissions.CountsHole(Fisher(1, GatherGoal.FishVariety, area: new uint[] { 1, 2 })));
        Assert.True(FisherMissions.CountsHole(Fisher(2, GatherGoal.FishSize, area: new uint[] { 1, 2 })));
        Assert.False(FisherMissions.CountsHole(Fisher(3, GatherGoal.FishSize, scored: new uint[] { 1 }, area: new uint[] { 1, 2 })));
        Assert.False(FisherMissions.CountsHole(Fisher(4, GatherGoal.FishSpecified, required: new[] { new MissionTarget(1, 2) }, area: new uint[] { 1, 2 })));
    }

    [Fact]
    public void A_mission_is_skipped_for_its_fish_then_its_hole_then_its_stands()
    {
        var plan = FisherMissions.Plan(Fisher(1, GatherGoal.FishAny, count: 10), _ => null);
        Assert.Null(plan.SkipReason);
        Assert.Null(FisherMissions.SkipReason(plan, true, true));
        Assert.Equal("Its fishing hole isn't in Provenance's fish data", FisherMissions.SkipReason(plan, false, true));
        Assert.Equal("No place to stand is known for its area", FisherMissions.SkipReason(plan, true, false));
        var unknown = FisherMissions.Plan(Fisher(2, GatherGoal.FishSpecified, required: new[] { new MissionTarget(77777, 3) }), _ => null);
        Assert.Equal(unknown.SkipReason, FisherMissions.SkipReason(unknown, false, false));
    }

    // ------------------------------------------------------------------ the shipped stands

    [Fact]
    public void Every_shipped_stand_faces_a_point_a_few_yalms_out()
    {
        using var stream = File.OpenRead(RoutesJson());
        var table = CosmicRouteTable.Parse(stream);
        foreach (var area in table.Fishing)
            foreach (var s in area.Stands)
            {
                var flat = Vector2.Distance(new Vector2(s.Position.X, s.Position.Z), new Vector2(s.Facing.X, s.Facing.Z));
                Assert.True(flat > 0.3f, $"area {area.Territory} ({area.X}, {area.Z}): a stand faces a point under its feet");
                var f = FisherStands.Facing(s);
                Assert.InRange(f, -MathF.PI, MathF.PI);
            }
    }

    private static string RoutesJson()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            foreach (var path in new[] { Path.Combine(dir.FullName, "Provenance", "Resources", "cosmicroutes.json"), Path.Combine(dir.FullName, "plugins", "Provenance", "Resources", "cosmicroutes.json") })
                if (File.Exists(path)) return path;
        throw new FileNotFoundException("Provenance/Resources/cosmicroutes.json wasn't found above " + AppContext.BaseDirectory);
    }
}
