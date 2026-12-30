using Provenance.Core.Logic.Crafting;
using Xunit;
using static Provenance.Core.Logic.Crafting.CraftCondition;
using static Provenance.Core.Logic.Crafting.SimAction;

namespace Provenance.Tests;

public class ExpertActionTests
{
    private static readonly SimSettings Settings = new(791, 60, 11250, 31500, 332, 346, 100);

    [Fact]
    public void A_missed_rapid_still_uses_durability_and_advances_effects()
    {
        var before = SimState.Start(Settings);
        before.Veneration = 4;
        before.Manipulation = 3;
        before.Durability = 25;
        Assert.False(RaphaelSim.TryUse(before, RapidSynthesis, Centered, Settings, out _));
        Assert.True(RaphaelSim.TryRisk(before, RapidSynthesis, Centered, Settings, out var hit, out var miss));
        Assert.Equal(2490, hit.Progress);
        Assert.Equal(0, miss.Progress);
        Assert.Equal(20, hit.Durability);
        Assert.Equal(20, miss.Durability);
        Assert.Equal(3, miss.Veneration);
        Assert.Equal(2, miss.Manipulation);
        Assert.Equal(791, miss.Cp);
        Assert.Equal(SimCombo.None, miss.Combo);
        Assert.Equal(75, RaphaelSim.SuccessRate(before, RapidSynthesis, Centered));
        Assert.Equal(50, RaphaelSim.SuccessRate(before, RapidSynthesis, Sturdy));
        Assert.Equal(100, RaphaelSim.SuccessRate(before, Groundwork, Normal));
    }

    [Fact]
    public void Hasty_and_daring_are_distinct_and_a_miss_grants_no_quality_or_stacks()
    {
        var before = SimState.Start(Settings);
        before.TrainedPerfectionActive = true;
        before.InnerQuiet = 2;
        Assert.False(RaphaelSim.TryRisk(before, DaringTouch, Normal, Settings, out _, out _));
        Assert.True(RaphaelSim.TryRisk(before, HastyTouch, Normal, Settings, out var hit, out var miss));
        Assert.True(hit.Expedience);
        Assert.False(miss.Expedience);
        Assert.False(miss.TrainedPerfectionActive);
        Assert.Equal(60, miss.Durability);
        Assert.Equal(2, miss.InnerQuiet);
        Assert.Equal(3, hit.InnerQuiet);
        Assert.Equal(0, miss.Quality);
        Assert.Equal(415, hit.Quality);
        Assert.False(RaphaelSim.TryRisk(hit, HastyTouch, Centered, Settings, out _, out _));
        Assert.True(RaphaelSim.TryRisk(hit, DaringTouch, Sturdy, Settings, out var daring, out miss));
        Assert.Equal(55, miss.Durability);
        Assert.Equal(hit.Quality, miss.Quality);
        Assert.False(miss.Expedience);
        Assert.False(daring.Expedience);
        Assert.Equal(85, RaphaelSim.SuccessRate(hit, DaringTouch, Centered));
        Assert.Equal(60, RaphaelSim.SuccessRate(hit, DaringTouch, Normal));
    }

    [Fact]
    public void No_random_branch_for_steady_hand_ordinary_actions_or_unknown_skills()
    {
        var before = SimState.Start(Settings);
        Assert.False(RaphaelSim.TryRisk(before, Groundwork, Centered, Settings, out _, out _));
        Assert.False(RaphaelSim.TryRisk(before, RapidSynthesis, Centered, Settings with { JobLevel = 8 }, out _, out _));
        before.SteadyHand = 1;
        Assert.False(RaphaelSim.TryRisk(before, RapidSynthesis, Normal, Settings, out _, out _));
        Assert.True(RaphaelSim.TryUse(before, RapidSynthesis, Normal, Settings, out _));
        Assert.Equal(100, RaphaelSim.SuccessRate(before, RapidSynthesis, Normal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_next_step_resolves_the_actual_outcome_without_accepting_partial_readings(bool hit)
    {
        var watch = new CraftWatch(Settings, 0, 31520, 1523, true);
        watch.Used(RaphaelSim.Id(RapidSynthesis), Normal, allowRisk: true);
        Assert.True(watch.Active);
        Assert.False(watch.Backed);
        var reading = new CraftReading(hit ? 1660 : 0, 0, 50, 791, (int)Pliant, 0, 0, 0, 0, 0, 0, 0, false, false);
        Assert.NotNull(watch.Compare(reading with { Durability = 60 }, out _));
        Assert.NotNull(watch.Compare(reading with { Progress = 500 }, out _));
        Assert.Null(watch.Compare(reading, out var condition));
        Assert.Equal(Pliant, condition);
        Assert.Equal(hit ? 1660 : 0, watch.Predicted.Progress);
        Assert.NotNull(watch.Compare(reading with { Progress = hit ? 0 : 1660 }, out _));
        Assert.Equal(hit ? 1660 : 0, watch.Predicted.Progress);
    }

    [Fact]
    public void A_hasty_hit_waits_for_expedience_and_a_miss_does_not_upgrade_the_next_touch()
    {
        var watch = new CraftWatch(Settings, 0, 31520, 1523, true);
        watch.Used(RaphaelSim.Id(HastyTouch), Normal, allowRisk: true);
        var reading = new CraftReading(0, 346, 50, 791, (int)Normal, 1, 0, 0, 0, 0, 0, 0, false, false);
        Assert.NotNull(watch.Compare(reading, out _));
        Assert.Null(watch.Compare(reading with { Expedience = true }, out _));
        Assert.True(watch.Predicted.Expedience);
        var miss = new CraftWatch(Settings, 0, 31520, 1523, true);
        miss.Used(RaphaelSim.Id(HastyTouch), Normal, allowRisk: true);
        Assert.Null(miss.Compare(reading with { Quality = 0, InnerQuiet = 0 }, out _));
        Assert.False(miss.Predicted.Expedience);
    }

    private static CraftWatch PendingRapid(out CraftReading stale)
    {
        var settings = Settings with { RequiredGain = Settings.MaxQuality };
        var watch = new CraftWatch(settings, 0, 31520, 1523, true);
        watch.Used(RaphaelSim.Id(Reflect), Normal);
        watch.Used(RaphaelSim.Id(Veneration), Normal);
        CraftReading Read(int progress, int durability, int turns, CraftCondition c)
            => new(progress, watch.Predicted.Quality, durability, watch.Predicted.Cp, (int)c,
                2, 0, turns, 0, 0, 0, 0, false, false);
        for (var i = 1; i <= 2; i++)
        {
            watch.Used(RaphaelSim.Id(RapidSynthesis), Malleable, allowRisk: true);
            Assert.Null(watch.Compare(Read(3735 * i, 50 - i * 10, 4 - i, i == 1 ? Malleable : Normal), out _));
        }
        watch.Used(RaphaelSim.Id(RapidSynthesis), Normal, allowRisk: true);
        stale = Read(7470, 20, 1, Centered);
        return watch;
    }

    [Fact]
    public void A_late_progress_update_does_not_turn_a_hit_into_another_Rapid_Synthesis()
    {
        var watch = PendingRapid(out var stale);
        var now = new System.DateTime(2026, 12, 30);
        var hit = stale with { Progress = 9960 };
        Assert.NotNull(watch.Compare(stale, out _, now));
        Assert.NotNull(watch.Compare(stale, out _, now.AddMilliseconds(80)));
        Assert.NotNull(watch.Compare(hit, out _, now.AddMilliseconds(125)));
        Assert.NotNull(watch.Compare(hit, out _, now.AddMilliseconds(185)));
        Assert.Null(watch.Compare(hit, out var c, now.AddMilliseconds(350)));
        Assert.Equal(9960, watch.Predicted.Progress);
        Assert.Equal(FinalAppraisal, new ExpertStrategy(watch.Settings, 1523).Choose(watch.Predicted, c, 5, 65));
    }

    [Fact]
    public void A_real_miss_needs_a_consistent_reading_and_does_not_delay_the_following_certain_move()
    {
        var watch = new CraftWatch(Settings, 0, 31520, 1523, true);
        var now = new System.DateTime(2026, 12, 30);
        watch.Used(RaphaelSim.Id(HastyTouch), Normal, allowRisk: true);
        var miss = new CraftReading(0, 0, 50, 791, (int)Normal, 0, 0, 0, 0, 0, 0, 0, false, false);
        Assert.NotNull(watch.Compare(miss, out _, now));
        Assert.NotNull(watch.Compare(miss, out _, now));
        Assert.Null(watch.Compare(miss, out _, now.AddMilliseconds(200)));
        Assert.False(watch.Predicted.Expedience);
        Assert.Equal(0, watch.Predicted.Quality);
        watch.Used(RaphaelSim.Id(Observe), Normal);
        Assert.Null(watch.Compare(miss with { Cp = 784 }, out _, now.AddSeconds(3)));
    }

    [Fact]
    public void A_late_Rapid_hit_cannot_make_the_next_move_finish_below_minimum_after_a_stable_miss()
    {
        var watch = PendingRapid(out var stale);
        var now = new System.DateTime(2026, 12, 30);
        var hit = watch.Predicted;
        Assert.NotNull(watch.Compare(stale, out _, now));
        Assert.NotNull(watch.Compare(stale, out _, now.AddMilliseconds(100)));
        Assert.Null(watch.Compare(stale, out var c, now.AddMilliseconds(200)));
        var strategy = new ExpertStrategy(watch.Settings, 1523);
        var assumed = watch.Predicted;
        Assert.False(strategy.CanSend(assumed, RapidSynthesis, c, true, 65));
        Assert.Equal(FinalAppraisal, strategy.Choose(assumed, c, 5, 65));
        Assert.True(strategy.CanSend(assumed, FinalAppraisal, c, true, 65));
        Assert.True(strategy.CanSend(hit, FinalAppraisal, c, true, 65));
        Assert.NotNull(watch.Compare(stale with { Progress = hit.Progress }, out _, now.AddMilliseconds(250)));
    }

    [Fact]
    public void Protection_survives_two_misses_and_an_intervening_action()
    {
        var settings = Settings with { RequiredGain = Settings.MaxQuality };
        var strategy = new ExpertStrategy(settings, 1523);
        var at = SimState.Start(settings);
        at.Combo = SimCombo.None;
        at.Progress = 7900;
        for (var i = 0; i < 2; i++)
        {
            Assert.True(strategy.CanSend(at, RapidSynthesis, Normal, true, 65));
            Assert.True(RaphaelSim.TryRisk(at, RapidSynthesis, Normal, settings, out _, out var miss));
            at = miss;
        }
        Assert.True(RaphaelSim.TryUse(at, Observe, Normal, settings, out at));
        // Two unresolved hits would put progress at 11,220. Even Basic would finish early.
        Assert.False(strategy.CanSend(at, BasicSynthesis, Normal, true, 65));
        Assert.False(strategy.CanSend(at, PrudentSynthesis, Malleable, true, 65));
        Assert.Equal(Veneration, strategy.Choose(at, Normal, 13, 66));
        Assert.True(RaphaelSim.TryUse(at, Veneration, Normal, settings, out at));
        Assert.Equal(FinalAppraisal, strategy.Choose(at, Normal, 14, 65));
        Assert.True(RaphaelSim.TryUse(at, FinalAppraisal, Normal, settings, out at));
        Assert.True(strategy.CanSend(at, BasicSynthesis, Normal, true, 65));
        at.FinalAppraisal = 0;
        at.Cp = 0;
        Assert.Null(strategy.Choose(at, Normal, 15, 65));
        Assert.False(strategy.CanSend(at, BasicSynthesis, Normal, true, 65));
    }
}
