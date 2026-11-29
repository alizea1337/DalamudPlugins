using Provenance.Core.Logic.Crafting;
using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>Material Miracle's conditions in the simulator, the step watch while it's on, and learning gold with it.</summary>
public class MaterialMiracleTests
{
    private static readonly SimSettings S = new(741, 70, 10040, 21200, 303, 280, 100, true, false, false);

    private static SimState Use(SimState st, SimAction a, CraftCondition c)
    {
        Assert.True(RaphaelSim.TryUse(st, a, c, S, out var next), $"{a} on {c}");
        return next;
    }

    [Fact]
    public void SturdyHalvesDurabilityAndWithWasteNotQuartersIt()
    {
        var start = SimState.Start(S);
        Assert.Equal(70 - 10, Use(start, SimAction.BasicSynthesis, CraftCondition.Normal).Durability);
        Assert.Equal(70 - 5, Use(start, SimAction.BasicSynthesis, CraftCondition.Sturdy).Durability);
        var wasteNot = Use(start, SimAction.WasteNot, CraftCondition.Normal);
        // 10 with Waste Not and Sturdy: a quarter, rounded up.
        Assert.Equal(wasteNot.Durability - 3, Use(wasteNot, SimAction.BasicSynthesis, CraftCondition.Sturdy).Durability);
    }

    [Fact]
    public void PliantHalvesCpRoundedUp()
    {
        var start = SimState.Start(S);
        Assert.Equal(741 - 18, Use(start, SimAction.BasicTouch, CraftCondition.Normal).Cp);
        Assert.Equal(741 - 9, Use(start, SimAction.BasicTouch, CraftCondition.Pliant).Cp);
        // Observe's 7 CP: 4.
        Assert.Equal(741 - 4, Use(start, SimAction.Observe, CraftCondition.Pliant).Cp);
    }

    [Fact]
    public void MalleableAddsHalfAgainToProgressAndNormalIsUnchanged()
    {
        var start = SimState.Start(S);
        var normal = Use(start, SimAction.BasicSynthesis, CraftCondition.Normal).Progress;
        Assert.Equal(303 * 120 / 100, normal);
        Assert.Equal(303 * 120 * 3 / 200, Use(start, SimAction.BasicSynthesis, CraftCondition.Malleable).Progress);
        // Quality isn't touched by the conditions besides Good, Excellent and Poor.
        Assert.Equal(Use(start, SimAction.BasicTouch, CraftCondition.Normal).Quality, Use(start, SimAction.BasicTouch, CraftCondition.Sturdy).Quality);
    }

    [Fact]
    public void PrimedMakesTheAppliedStatusLastTwoStepsLonger()
    {
        var start = SimState.Start(S);
        Assert.Equal(4, Use(start, SimAction.Innovation, CraftCondition.Normal).Innovation);
        Assert.Equal(6, Use(start, SimAction.Innovation, CraftCondition.Primed).Innovation);
        Assert.Equal(10, Use(start, SimAction.Manipulation, CraftCondition.Primed).Manipulation);
        // Statuses already running tick down as usual.
        var innovation = Use(start, SimAction.Innovation, CraftCondition.Normal);
        Assert.Equal(3, Use(innovation, SimAction.Veneration, CraftCondition.Primed).Innovation);
    }

    [Fact]
    public void OnlyGoodAndExcellentOpenPreciseTouch()
    {
        var start = Use(SimState.Start(S), SimAction.BasicTouch, CraftCondition.Normal);
        Assert.True(RaphaelSim.TryUse(start, SimAction.PreciseTouch, CraftCondition.Good, S, out _));
        Assert.False(RaphaelSim.TryUse(start, SimAction.PreciseTouch, CraftCondition.Sturdy, S, out _));
    }

    private static CraftReading Reading(SimState st, int code)
        => new(st.Progress, st.Quality, st.Durability, st.Cp, code, st.InnerQuiet, st.Innovation, st.Veneration, st.GreatStrides, st.WasteNot,
            st.Manipulation, st.MuscleMemory, st.HeartAndSoulActive, st.TrainedPerfectionActive);

    [Fact]
    public void TheWatchTakesMaterialMiraclesConditionsOnlyOnceItIsOn()
    {
        var watch = new CraftWatch(S, 0, 21200);
        var start = SimState.Start(S);
        // Without Material Miracle, a Sturdy code is one the watch doesn't know.
        Assert.NotNull(watch.Compare(Reading(start, (int)CraftCondition.Sturdy), out _));
        watch.Miracle = true;
        Assert.Null(watch.Compare(Reading(start, (int)CraftCondition.Sturdy), out var c));
        Assert.Equal(CraftCondition.Sturdy, c);
        Assert.True(watch.Special(CraftCondition.Malleable));
        watch.Used(RaphaelSim.Id(SimAction.BasicSynthesis), CraftCondition.Sturdy);
        var after = Use(start, SimAction.BasicSynthesis, CraftCondition.Sturdy);
        // Any of its conditions may follow any other.
        Assert.Null(watch.Compare(Reading(after, (int)CraftCondition.Pliant), out _));
        Assert.NotNull(watch.Compare(Reading(after, 9), out _));
    }

    [Fact]
    public void GoldWithMaterialMiracleIsLearnedByTheRotationsQuality()
    {
        var record = new MissionRecord();
        // Without a run with it: the estimate (silver at 12,852 of 15,000).
        Assert.Equal(Tier.Silver, CosmicPicker.PredictCraft(12852, 15000, record, miracle: true).Tier);
        record.AddMiracle(Tier.Gold, 12852);
        Assert.Equal((Tier.Gold, Basis.Learned), CosmicPicker.PredictCraft(12852, 15000, record, miracle: true));
        // Not for a mission without it, and not below what golded.
        Assert.Equal(Tier.Silver, CosmicPicker.PredictCraft(12852, 15000, record).Tier);
        Assert.Equal(Tier.Silver, CosmicPicker.PredictCraft(12000, 15000, record, miracle: true).Tier);
    }
}
