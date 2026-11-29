using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Provenance.Core.Logic.Fishing;
using Xunit;
using static Provenance.Tests.FishCases;

namespace Provenance.Tests;

/// <summary>
/// Pins what the order run's and the two-class missions' fishing decides: the catch plans of a set of fish (the planner
/// tests' cases and real fish from fish.json, with buffs on and off, with and without cordials) and the decider's move
/// for each of them over a grid of rod situations (between casts, line out, bites). The text's hash was recorded before
/// the mission mode came in; any change to it is a change to how the order run fishes. After a deliberate change,
/// compare the text the failing test writes with the same test's text on an earlier commit, then record the new hash.
/// </summary>
public class CatchDecisionsPinTests
{
    /// <summary>SHA-256 of <see cref="Record"/>'s text and its line count, as recorded before the mission mode came in.</summary>
    private const string RecordedHash = "7fb26be07fa3ef83773d3fe32de9b92da3402019c017a7ee8af76cc7ce68f66c";
    private const int RecordedLines = 49640;

    [Fact]
    public void Order_run_and_two_class_fishing_decide_as_recorded()
    {
        var text = Record();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        if (hash != RecordedHash)
        {
            // The whole text, to compare with the same test run on the commit that recorded it.
            var dump = Path.Combine(Path.GetTempPath(), "provenance-catch-decisions.txt");
            File.WriteAllText(dump, text);
            Assert.Fail($"The fishing decisions changed ({text.Count(c => c == '\n')} lines, {RecordedLines} recorded; hash {hash}). Now: {dump}");
        }
    }

    /// <summary>Every case's plan and moves, one line each.</summary>
    internal static string Record()
    {
        var sb = new StringBuilder();
        foreach (var (name, plan) in Plans())
        {
            sb.Append("PLAN ").Append(name).Append(": ").Append(Describe(plan)).Append('\n');
            foreach (var (label, snapshot) in Situations(plan))
                sb.Append(name).Append(" | ").Append(label).Append(" => ").Append(Describe(CatchDecider.Next(plan, snapshot))).Append('\n');
        }
        return sb.ToString();
    }

    private static IEnumerable<(string Name, CatchPlan Plan)> Plans()
    {
        var synthetic = new[] { Straight, Goose, OneLink, Big, Top, LureFish, SnagFish, Bombard, Middle };
        foreach (var fish in synthetic)
        {
            yield return ($"{fish.ItemId} buffs", FishCases.Plan(fish, spot: All));
            yield return ($"{fish.ItemId} buffs no-cordials", FishCases.Plan(fish, spot: All, cordials: false));
            yield return ($"{fish.ItemId} plain", FishCases.Plan(fish, buffs: false, cordials: false));
            yield return ($"{fish.ItemId} low-gp", FishCases.Plan(fish, maxGp: 400, spot: All));
            yield return ($"{fish.ItemId} few-actions", FishCases.Plan(fish, learned: Without(FishingIds.PatienceII, FishingIds.IdenticalCast, FishingIds.MoochII), spot: All));
        }
        yield return ("Straight versatile", FishCases.Plan(Straight, bait: Versatile));
        // Real fish at real holes (windows from the weather table, mooch chains, Fisher's Intuition).
        foreach (var (target, spot) in new (uint, uint)[] { (4906, 63), (8772, 27), (23055, 168), (24203, 168) })
            yield return ($"shipped {target}@{spot}", ShippedFish.Plan(target, spot));
    }

    /// <summary>Between casts, the line out and bites, in many states.</summary>
    private static IEnumerable<(string Label, RodSnapshot Snapshot)> Situations(CatchPlan plan)
    {
        var bait = plan.TargetRoute.Bait;
        var fish = plan.Routes.SelectMany(r => r.Chain.Append(r.Fish)).Select(f => f.ItemId).Distinct().ToList();
        var basis = Ready(bait) with { Left = 3 };

        // Between casts.
        yield return ("ready", basis);
        yield return ("ready idle", basis with { Phase = RodPhase.Idle, RodOut = false });
        yield return ("ready left0", basis with { Left = 0 });
        yield return ("ready left1", basis with { Left = 1 });
        yield return ("ready wrong-bait", basis with { Bait = 1 });
        yield return ("ready swimbait", basis with { Swimbait = true });
        yield return ("ready no-bait", basis with { BaitCount = _ => 0 });
        yield return ("ready no-bait fallback", basis with { BaitCount = id => id == Versatile ? 5 : 0, FallbackBait = Versatile });
        yield return ("ready cast-unusable", basis with { Ready = id => id != FishingIds.Cast });
        foreach (var gp in new[] { 0, 60, 120, 260, 420, 610 })
            yield return ($"ready gp{gp}", basis with { Gp = gp });
        yield return ("ready collect-on", basis with { Statuses = Statuses((FishingIds.CollectStatus, 1)) });
        yield return ("ready snagging-on", basis with { Statuses = Statuses((FishingIds.SnaggingStatus, 1)) });
        yield return ("ready fortune", basis with { Statuses = Statuses((FishingIds.AnglersFortune, 1)) });
        yield return ("ready chum", basis with { Statuses = Statuses((FishingIds.ChumStatus, 1)) });
        yield return ("ready intuition", basis with { Statuses = Statuses((FishingIds.IntuitionStatus, 1)) });
        yield return ("ready art5", basis with { Statuses = Statuses((FishingIds.AnglersArt, 5)), Gp = 300 });
        yield return ("ready art8 gp100", basis with { Statuses = Statuses((FishingIds.AnglersArt, 8)), Gp = 100 });
        yield return ("ready mooch2-cooling", basis with { Cooldown = id => id == FishingIds.MoochII ? 30 : 0 });
        yield return ("ready window-closed-soon", basis with { Window = new CatchWindowState(false, TimeSpan.FromMinutes(5), TimeSpan.Zero) });
        yield return ("ready window-closed-late", basis with { Window = new CatchWindowState(false, TimeSpan.FromHours(3), TimeSpan.Zero) });
        yield return ("ready window-closed-never", basis with { Window = new CatchWindowState(false, null, TimeSpan.Zero) });
        yield return ("ready window-closed-seen", basis with { Window = new CatchWindowState(false, TimeSpan.FromMinutes(5), TimeSpan.Zero), WindowSeenOpen = true });
        yield return ("ready predator-closed", basis with { PredatorWindow = _ => new CatchWindowState(false, TimeSpan.FromMinutes(10), TimeSpan.Zero) });
        yield return ("ready predator-never", basis with { PredatorWindow = _ => new CatchWindowState(false, null, TimeSpan.Zero) });
        foreach (var p in plan.Predators)
        {
            yield return ($"ready progress {p.Fish.ItemId}x{p.Count - 1}", basis with { Progress = new Dictionary<uint, int> { [p.Fish.ItemId] = p.Count - 1 } });
            yield return ($"ready progress all", basis with { Progress = plan.Predators.ToDictionary(r => r.Fish.ItemId, r => r.Count) });
        }
        yield return ("ready ending stopped", basis with { Ending = CatchEnd.Stopped });
        yield return ("ready ending idle", basis with { Ending = CatchEnd.Wary, Phase = RodPhase.Idle, RodOut = true });
        yield return ("ready ending gone", basis with { Ending = CatchEnd.Wary, Phase = RodPhase.Idle, RodOut = false });
        foreach (var f in fish)
        {
            var caught = basis with { LastCatch = f, JustCaught = true };
            yield return ($"caught {f}", caught);
            yield return ($"caught {f} mooch", caught with { CanMooch = true });
            yield return ($"caught {f} mooch2", caught with { CanMoochII = true });
            yield return ($"caught {f} mooch2 gp100", caught with { CanMoochII = true, Gp = 100 });
            yield return ($"caught {f} identical", caught with { CanIdenticalCast = true });
            yield return ($"caught {f} identical left1", caught with { CanIdenticalCast = true, Left = 1 });
            yield return ($"caught {f} slap", caught with { CanSurfaceSlap = true });
            yield return ($"caught {f} mooch snag", caught with { CanMooch = true, Statuses = Statuses((FishingIds.SnaggingStatus, 1)) });
            foreach (var p in plan.Predators)
                yield return ($"caught {f} identical progress", caught with { CanIdenticalCast = true, Progress = new Dictionary<uint, int> { [p.Fish.ItemId] = Math.Max(0, p.Count - 1) } });
        }

        // The line out and bites, for every cast context the plan knows and one it doesn't.
        var contexts = plan.Rules.Keys.Append(CastContext.Tackle(false)).Append(CastContext.Tackle(true)).Append(new CastContext(999, false)).Distinct().ToList();
        foreach (var c in contexts)
        {
            var ctx = $"{c.MoochFish}/{(c.Intuition ? "i" : "-")}";
            foreach (var seconds in new[] { 1.0, 8.0, 14.0, 26.0, 45.0 })
            {
                var line = basis with { Phase = RodPhase.LineOut, SinceCast = seconds, Cast = new RodCast(c) };
                yield return ($"line {ctx} {seconds}", line);
                yield return ($"line {ctx} {seconds} left0", line with { Left = 0 });
                yield return ($"line {ctx} {seconds} ending", line with { Ending = CatchEnd.Stopped });
                yield return ($"line {ctx} {seconds} lure1", line with { Statuses = Statuses((FishingIds.AmbitiousLureStatus, 1)), SinceLure = 3 });
                yield return ($"line {ctx} {seconds} lure3", line with { Statuses = Statuses((FishingIds.AmbitiousLureStatus, 3)), SinceLure = 3 });
                yield return ($"line {ctx} {seconds} lure-hit", line with { LureSuccess = true });
                yield return ($"line {ctx} {seconds} identical", line with { Cast = new RodCast(c, IdenticalFish: plan.Target.ItemId) });
            }
            foreach (var tug in new[] { Tug.Weak, Tug.Strong, Tug.Legendary, Tug.Unknown })
                foreach (var seconds in new[] { 0.5, 3.0, 7.0, 12.0, 20.0, 35.0 })
                {
                    var bite = basis with { Phase = RodPhase.Bite, Tug = tug, SinceCast = seconds, Cast = new RodCast(c) };
                    var label = $"bite {ctx} {tug} {seconds}";
                    yield return (label, bite);
                    yield return (label + " chum", bite with { Cast = new RodCast(c, Chum: true) });
                    yield return (label + " fortune", bite with { Statuses = Statuses((FishingIds.AnglersFortune, 1)) });
                    yield return (label + " fortune gp20", bite with { Statuses = Statuses((FishingIds.AnglersFortune, 1)), Gp = 20 });
                    yield return (label + " left0", bite with { Left = 0 });
                    yield return (label + " letgo", bite with { LetGo = true, Ending = CatchEnd.Stopped });
                    yield return (label + " slap-up", bite with { Statuses = Statuses((FishingIds.SurfaceSlapStatus, 1)) });
                    foreach (var p in plan.Predators)
                        yield return (label + $" full {p.Fish.ItemId}", bite with { Progress = new Dictionary<uint, int> { [p.Fish.ItemId] = p.Count } });
                }
        }
    }

    private static string Describe(RodMove m)
        => $"{m.Kind} id={m.Id} fish={m.Fish} end={m.End} wait={m.Wait} cordial={(m.Cordial is { } c ? c.ToString() : "-")} after={m.AfterBite}";

    private static string Describe(CatchPlan p)
    {
        static string Route(CatchRoute r) => $"#{r.Index}:{r.Fish.ItemId} bait={r.Bait} chain=[{string.Join(",", r.Chain.Select(c => c.ItemId))}] n={r.Count} snag={r.Snag} lure={r.Lure}";
        var rules = string.Join("; ", p.Rules.OrderBy(kv => kv.Key.MoochFish).ThenBy(kv => kv.Key.Intuition).Select(kv =>
            $"{kv.Key.MoochFish}/{(kv.Key.Intuition ? "i" : "-")}=[{string.Join(",", kv.Value.Select(r => $"{r.FishId}:{r.Role}:{r.Route}:{r.Tug}:{r.HookSet}:{r.From}-{r.Until}:{(r.OnlyOneWithTug ? "only" : "")}:{r.Lure}"))}]"));
        var b = p.Buffs;
        var buffs = $"patience=[{string.Join(",", b.Patience)}] prize={b.PrizeCatch} makeshift={b.MakeshiftBait} chum={b.Chum} slap={b.SlapFish} icp={b.IdenticalCastPredators} ict={b.IdenticalCastTarget} thaliak={b.ThaliaksFavor} cordials={b.Cordials} gp={b.GpTarget} mooch2={b.MoochII}";
        return $"target {Route(p.TargetRoute)} predators [{string.Join(" ", p.Predators.Select(Route))}] intuition={p.IntuitionSeconds} rules {rules} buffs {buffs} "
               + $"window={p.Window.Restricted}/[{string.Join(",", p.Window.Links.Select(l => l.ItemId))}] predwin=[{string.Join(",", p.PredatorWindows.Keys)}] lead={p.PrepLead.TotalSeconds} last={p.LastCatchLead.TotalSeconds} early={p.EarlyLimit.TotalSeconds} problem={p.Problem}";
    }
}

