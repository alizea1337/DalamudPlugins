using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Quests;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The Sahagin dailies on Moonshade Isle and on the four ships only the elbst tamer at Novv's Nursery takes the character to. The rows are the game's
/// (Quest, Level), the places on the ships those of the report of 24 Dec 2026.
/// </summary>
public class SahaginFerryTests
{
    private const uint Zone = 138, Fyuu = 1005938, Tamer = 1005946, Crate = 2004003;
    private static readonly ScriptSpot Pahh = new(4618960, Zone, new(-239.267f, -42.107f, 15.242f), Tamer, false);
    private static readonly Vector3 Nursery = new(-223.1f, -40.8f, 38.8f);

    private static readonly ScriptSpot[] Landings =
    [
        new(4629125, Zone, new(-815.7f, -42.1f, 690.6f), 0, false),
        new(4629127, Zone, new(-925.2f, -33.8f, 843.9f), 0, false),
        new(4629129, Zone, new(-851.4f, -28.5f, 886.5f), 0, false),
        new(4629130, Zone, new(-886.3f, -29.1f, 929.5f), 0, false),
        new(4629133, Zone, new(-830.5f, -28.6f, 970.7f), 0, false),
    ];

    private static ScriptSpot? Level(uint id) => Landings.FirstOrDefault(l => l.Level == id);

    /// <summary>1387 "A Crate-ful Response": five crates on the merchantman; its Surftooth Sentries (2839) come out when one is taken.</summary>
    private static QuestScript Crates(bool field = false)
    {
        var deck = new ScriptSpot(4664424, Zone, new(-850.4f, -31.5f, 886.2f), 0, true);
        return new QuestScript
        {
            Quest = 65536 + 1387, Name = "A Crate-ful Response", Repeatable = true, Giver = Fyuu, TargetEnd = Fyuu,
            Todos =
            [
                new(0, 1, 3, [deck, deck, deck, deck, deck, Pahh], "Reclaim cargo crates from the deck of the merchantman."),
                new(1, 255, 1, [new(4618738, Zone, new(-220.7f, -40.7f, 37.3f), Fyuu, false)], "Report to Fyuu."),
            ],
            Enemies = [new(2839, 0, 1, field, EnemyTask.Defeat)],
            Ferry = SahaginFerry.Read(name => name == "POPRANGE0" ? 4629129u : null, Level),
        };
    }

    private static StepSnapshot At(QuestScript q, Vector3 player, params StepObject[] objects) => new()
    {
        Quest = q.Quest, Accepted = true, Sequence = 1, AcceptJob = 31, Job = 31, Fighter = true, ScriptRead = true, Hp = 100,
        Territory = Zone, Player = player, Objects = objects,
        Markers = q.TodosAt(1).SelectMany(t => t.Spots).Select(p => new StepMarker(Zone, p.Position, p.Area ? 50 : 1, p.Area ? 60491u : 71026u, p.Level, 0)).ToArray(),
    };

    private static StepObject CrateAt(Vector3 at) => new(7, Crate, StepObjectKind.Object, "Cargo Crate", at, 71026, true, true);

    [Fact]
    public void From_another_ship_the_quest_starts_at_the_tamer_though_one_of_its_crates_is_in_view()
    {
        // 1408 "Plunder Fire" was just done on its own ship; the crate stands 64 yalms off on the next one, with no way across.
        var q = Crates();
        var plan = StepRules.Decide(q, At(q, new(-918.7f, -31.8f, 822.3f), CrateAt(new(-882.8f, -20.7f, 874.7f))), new StepMemory(), DateTime.UnixEpoch);
        Assert.Equal((StepKind.Go, Pahh.Level), (plan.Kind, plan.Level));
        Assert.Equal(Pahh.Position, plan.Spot);
    }

    [Fact]
    public void The_quests_enemies_across_the_water_wait_until_the_character_is_there_but_an_attacker_does_not()
    {
        var q = Crates();
        var ship = new Vector3(-918.7f, -31.8f, 822.3f);
        StepEnemy Sentry(EnemyTarget target) => new(9, 2839, 2725, "Surftooth Sentry", new(-882.8f, -20.6f, 877.6f))
            { Hostile = true, Icon = 71026, InCombat = target != EnemyTarget.None, Target = target };
        StepSnapshot With(Vector3 player, StepEnemy enemy)
        {
            var s = At(q, player);
            return new StepSnapshot
            {
                Quest = s.Quest, Accepted = true, Sequence = 1, AcceptJob = 31, Job = 31, Fighter = true, ScriptRead = true, Hp = 100,
                Territory = Zone, Player = player, Markers = s.Markers, Hostiles = [enemy], InCombat = enemy.InCombat,
            };
        }
        Assert.Equal((StepKind.Go, Pahh.Level), Plan(With(ship, Sentry(EnemyTarget.None))));
        Assert.Equal(StepKind.Fight, Plan(With(ship, Sentry(EnemyTarget.You))).Kind);
        Assert.Equal(StepKind.Fight, Plan(With(Landings[2].Position, Sentry(EnemyTarget.None))).Kind);

        (StepKind Kind, uint Level) Plan(StepSnapshot s)
        {
            var p = StepRules.Decide(q, s, new StepMemory(), DateTime.UnixEpoch);
            return (p.Kind, p.Level);
        }
    }

    [Fact]
    public void He_is_talked_to_at_the_nursery_and_the_crates_come_first_once_across()
    {
        var q = Crates();
        var tamer = new StepObject(1, Tamer, StepObjectKind.Npc, "elbst tamer", Pahh.Position, 71026, true, true);
        var plan = StepRules.Decide(q, At(q, Nursery, tamer), new StepMemory(), DateTime.UnixEpoch);
        Assert.Equal((StepKind.Talk, Tamer), (plan.Kind, plan.Target!.BaseId));

        plan = StepRules.Decide(q, At(q, Landings[2].Position, CrateAt(new(-882.8f, -20.7f, 874.7f))), new StepMemory(), DateTime.UnixEpoch);
        Assert.Equal((StepKind.Talk, Crate), (plan.Kind, plan.Target!.BaseId));
    }

    [Fact]
    public void Left_standing_at_the_nursery_the_player_is_asked_instead_of_trying_the_crates_from_there()
    {
        var q = Crates();
        var m = new StepMemory();
        m.Tried.Add(1);
        m.Looked.Add(Pahh.Level);
        var tamer = new StepObject(1, Tamer, StepObjectKind.Npc, "elbst tamer", Pahh.Position, 71026, true, true);
        Assert.Equal(StepKind.AskUser, StepRules.Decide(q, At(q, Nursery, tamer), m, DateTime.UnixEpoch).Kind);

        // Looked at on the way out, and left again since by the player's own teleport: he is gone back to.
        var plan = StepRules.Decide(q, At(q, new(260.5f, -22.8f, 223.3f)), m, DateTime.UnixEpoch);
        Assert.Equal((StepKind.Go, Pahh.Level), (plan.Kind, plan.Level));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // mobs of the open world: no looking round the circle either, which reaches past the deck
    public void With_nothing_left_in_view_the_run_waits_on_the_ship_instead_of_riding_back(bool field)
    {
        var q = Crates(field);
        var m = new StepMemory();
        var s = At(q, Landings[2].Position);
        m.Observe(s.Signature(), DateTime.UnixEpoch);
        m.Looked.Add(4664424);
        Assert.Equal(StepKind.Wait, StepRules.Decide(q, s, m, DateTime.UnixEpoch).Kind);
        // A fight with something passing by keeps the quest's clock going, not this wait's.
        var late = DateTime.UnixEpoch + StepRules.NoProgressLimit + TimeSpan.FromSeconds(1);
        m.Touch(late);
        var over = StepRules.Decide(q, s, m, late);
        Assert.Equal(StepKind.AskUser, over.Kind);
        Assert.StartsWith("Nothing has changed for 5 minutes", over.What); // the wait's own reason, not "couldn't find the enemies"
    }

    [Fact]
    public void A_crate_that_was_gone_on_arrival_is_taken_once_it_is_back()
    {
        var q = Crates();
        var (m, crate) = (new StepMemory(), CrateAt(new(-882.8f, -20.7f, 874.7f)));
        var gone = At(q, Landings[2].Position);
        m.Observe(gone.Signature(), DateTime.UnixEpoch);
        m.Looked.Add(4664424);
        m.WasGone(crate.Key);
        Assert.Equal(StepKind.Wait, Plan(gone).Kind);
        var back = At(q, Landings[2].Position, crate);
        Plan(back);
        Assert.Equal((StepKind.Talk, Crate), (Plan(back).Kind, Plan(back).Target!.BaseId));

        StepPlan Plan(StepSnapshot s) => StepRules.Decide(q, s, m, DateTime.UnixEpoch.AddSeconds(5));
    }

    [Fact]
    public void A_crate_that_is_back_is_taken_though_another_one_did_nothing()
    {
        var q = Crates();
        var (m, crate) = (new StepMemory(), CrateAt(new(-882.8f, -20.7f, 874.7f)));
        var dud = crate with { Id = 8, Position = new(-850.4f, -31.5f, 886.2f) };
        var s = At(q, Landings[2].Position, crate, dud);
        m.Observe(s.Signature(), DateTime.UnixEpoch);
        m.Looked.Add(4664424);
        m.Tried.Add(dud.Key);
        m.WasGone(crate.Key);
        Assert.Equal(StepKind.Wait, Plan().Kind);
        Assert.Equal((StepKind.Talk, crate.Key), (Plan().Kind, Plan().Target!.Key));

        StepPlan Plan() => StepRules.Decide(q, s, m, DateTime.UnixEpoch);
    }

    [Fact]
    public void One_out_of_reach_is_named_as_the_reason_though_the_step_has_enemies_too()
    {
        var q = Crates();
        var (m, crate) = (new StepMemory(), CrateAt(new(-882.8f, -20.7f, 874.7f)));
        var s = At(q, Landings[2].Position, crate);
        m.Observe(s.Signature(), DateTime.UnixEpoch);
        m.Looked.Add(4664424);
        m.Tried.Add(crate.Key);
        m.Unreached[crate.Key] = "No way there.";
        var plan = StepRules.Decide(q, s, m, DateTime.UnixEpoch);
        Assert.Equal(StepKind.AskUser, plan.Kind);
        Assert.StartsWith("Couldn't reach Cargo Crate: No way there.", plan.What);
    }

    [Fact]
    public void One_that_still_stands_there_but_did_nothing_is_the_players_at_once()
    {
        var q = Crates();
        var (m, crate) = (new StepMemory(), CrateAt(new(-882.8f, -20.7f, 874.7f)));
        var s = At(q, Landings[2].Position, crate);
        m.Observe(s.Signature(), DateTime.UnixEpoch);
        m.Looked.Add(4664424);
        m.Tried.Add(crate.Key);
        Assert.Equal(StepKind.AskUser, StepRules.Decide(q, s, m, DateTime.UnixEpoch).Kind);
    }

    [Fact]
    public void Off_an_isle_or_a_ship_the_way_back_beside_the_landing_is_taken()
    {
        var ship = new Vector3(-918.7f, -31.8f, 822.3f);
        Assert.True(Leaves(ship, Zone, Pahh.Position)); // to the tamer, for the next ship
        Assert.True(Leaves(Landings[2].Position, Zone, Nursery)); // to the report
        Assert.True(Leaves(Landings[2].Position, Zone, new(-86, -40, 63))); // to a daily without a ferry (1388)
        Assert.False(Leaves(Landings[2].Position, Zone, new(-882.8f, -20.7f, 874.7f))); // to a crate on the same ship
        Assert.False(Leaves(Nursery, Zone, Pahh.Position));
        Assert.False(Leaves(ship, 134, Nursery)); // another zone: a teleport anyway

        static bool Leaves(Vector3 at, uint zone, Vector3 to) => SahaginFerry.LeavesByLink(Level, Zone, at, zone, to);
    }

    [Fact]
    public void The_report_needs_no_ferry()
    {
        var q = Crates();
        StepSnapshot Off(byte sequence) => new() { Quest = q.Quest, Accepted = true, Sequence = sequence, Territory = Zone, Player = Nursery };
        Assert.True(q.Ferry!.Needed(q, Off(1)));
        Assert.False(q.Ferry!.Needed(q, Off(255)));
    }

    /// <summary>Quest, its landing (<c>POPRANGE0</c>) and the middle of its journal circles (<c>TodoParams</c>).</summary>
    [Theory]
    [InlineData(1384, 4629125, -797.9, 683.9)]
    [InlineData(1385, 4629125, -794.8, 681.3)]
    [InlineData(1386, 4629129, -847.4, 887.7)]
    [InlineData(1387, 4629129, -850.4, 886.2)]
    [InlineData(1387, 4629129, -887.8, 886.5)] // its westernmost crate, 43 yalms from the next ship's landing
    [InlineData(1398, 4629125, -804.2, 649.7)]
    [InlineData(1398, 4629125, -767.8, 703.6)]
    [InlineData(1399, 4629130, -885.8, 929.3)]
    [InlineData(1406, 4629133, -827.6, 972.8)]
    [InlineData(1407, 4629133, -821.1, 971.5)]
    [InlineData(1408, 4629127, -928.4, 835.5)]
    public void Each_quests_circles_lie_across_for_it_and_for_no_quest_of_another_landing(int quest, int landing, double x, double z)
    {
        var at = new Vector3((float)x, 0, (float)z);
        foreach (var l in Landings)
        {
            var ferry = SahaginFerry.Read(name => name == "POPRANGE0" ? l.Level : null, Level)!;
            Assert.True(ferry.Across(Zone, at) == (l.Level == landing), $"{quest} at {at}, landing {l.Level}");
            Assert.False(ferry.Across(Zone, Nursery));
            Assert.False(ferry.Across(134, at));
        }
    }

    [Fact]
    public void Every_landing_has_the_shipped_way_back_to_the_tamer()
    {
        using var stream = File.OpenRead(Resource("links.json"));
        var back = LinkTable.Read(stream).Warps.Where(w => w.Territory == Zone && Vector3.Distance(w.To, Pahh.Position) < 10).ToList();
        Assert.Equal(Landings.Length, back.Count);
        Assert.All(Landings, l => Assert.Single(back, w => Vector3.Distance(w.From, l.Position) < 10));
    }

    [Fact]
    public void Another_quest_has_no_ferry()
    {
        Assert.Null(SahaginFerry.Read(_ => null, Level));
        Assert.Null(SahaginFerry.Read(_ => 4629129u, _ => null));
        Assert.Null(SahaginFerry.Read(_ => 1234567u, id => new(id, Zone, default, 0, false)));
    }

    private static string Resource(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            foreach (var path in new[] { Path.Combine(dir.FullName, "Provenance", "Resources", name), Path.Combine(dir.FullName, "plugins", "Provenance", "Resources", name) })
                if (File.Exists(path)) return path;
        throw new FileNotFoundException($"Provenance/Resources/{name} wasn't found above {AppContext.BaseDirectory}");
    }
}
