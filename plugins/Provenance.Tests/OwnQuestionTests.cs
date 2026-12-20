using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Quests;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The quest's own Yes/No question (a Q row of its text sheet) is answered only for the target the step talks to, when the
/// quest's data names that target at the current sequence: a to-do line's spot, or (since the unlock quests' step
/// check, 2026-12-20) a talk listener. Objects count as NPCs do (the Omicrons' portal in 4601).
/// </summary>
public class OwnQuestionTests
{
    // 4601 "The Café at the End of the Universe": seq 2 "Traverse the portal to the newborn star" points at two EObjs.
    private const uint Portal = 2013034, OtherPortal = 2013076;
    // 3683 "Manic Pixie Dream Realm": seq 7's only to-do spot is an area inside Lyhe Mheg; Thon Sul is its talk listener.
    private const uint ThonSul = 1031808;

    private static ScriptSpot At(uint obj, uint territory = 960) => new(1, territory, Vector3.Zero, obj, obj == 0);

    private static readonly QuestScript Cafe = new()
    {
        Quest = 0x10000 + 4601,
        Todos = new[] { new ScriptTodo(1, 2, 1, new[] { At(Portal), At(OtherPortal) }, "Traverse the portal to the newborn star.") },
        MenuPrompts = new[] { "Proceed to A-4 Research?", "Travel to the Last Dregs?" },
    };

    private static readonly QuestScript Pixies = new()
    {
        Quest = 0x10000 + 3683,
        Todos = new[] { new ScriptTodo(6, 7, 1, new[] { At(0, 889) }, "Speak with Thon Sul in Lydha Lran.") },
        MenuPrompts = new[] { "Lend your aid to Tyr Beq?" },
        TalkObjects = EnemyRules.TalkObjects(new[] { new ListenerRow(5020000, 0, 0, 15, 7), new ListenerRow(ThonSul, 0, 0, 1, 7), new ListenerRow(1031850, 0, 0, 1, 8) }),
    };

    private static StepPlan Talking(uint baseId, StepObjectKind kind)
        => new(StepKind.Talk, "talk") { Target = new StepObject(1, baseId, kind, "someone", Vector3.Zero, 71201, true, true) };

    [Fact]
    public void APortalObjectTheLineNamesGetsYesToTheQuestsOwnQuestion()
    {
        Assert.True(StepRules.OwnQuestion(Cafe, 2, Talking(Portal, StepObjectKind.Object), "Proceed to A-4 Research?"));
    }

    [Fact]
    public void AnObjectGetsNoYesToAQuestionThatIsntTheQuests()
    {
        Assert.False(StepRules.OwnQuestion(Cafe, 2, Talking(Portal, StepObjectKind.Object), "Abandon the quest?"));
    }

    [Fact]
    public void AnObjectTheSequenceDoesntNameGetsNoYes()
    {
        Assert.False(StepRules.OwnQuestion(Cafe, 2, Talking(2013074, StepObjectKind.Object), "Proceed to A-4 Research?"));
        Assert.False(StepRules.OwnQuestion(Cafe, 3, Talking(Portal, StepObjectKind.Object), "Proceed to A-4 Research?"));
    }

    [Fact]
    public void AnNpcOnlyATalkListenerOfTheSequenceNamesGetsYes()
    {
        Assert.True(StepRules.OwnQuestion(Pixies, 7, Talking(ThonSul, StepObjectKind.Npc), "Lend your aid to Tyr Beq?"));
    }

    [Fact]
    public void ATalkListenerOfAnotherSequenceGetsNoYes()
    {
        Assert.False(StepRules.OwnQuestion(Pixies, 8, Talking(ThonSul, StepObjectKind.Npc), "Lend your aid to Tyr Beq?"));
        Assert.False(StepRules.OwnQuestion(Pixies, 7, Talking(1031850, StepObjectKind.Npc), "Lend your aid to Tyr Beq?"));
    }

    [Fact]
    public void ATalkListenerCountsOnlyWhereTheSequencesLinesNameNobody()
    {
        // The line names its NPC: that one's questions are answered, not those of another the listeners name.
        var named = new QuestScript
        {
            Quest = Pixies.Quest,
            Todos = new[] { new ScriptTodo(6, 7, 1, new[] { At(1031850, 889) }, "Speak with someone else.") },
            MenuPrompts = Pixies.MenuPrompts,
            TalkObjects = Pixies.TalkObjects,
        };
        Assert.False(StepRules.OwnQuestion(named, 7, Talking(ThonSul, StepObjectKind.Npc), "Lend your aid to Tyr Beq?"));
        Assert.True(StepRules.OwnQuestion(named, 7, Talking(1031850, StepObjectKind.Npc), "Lend your aid to Tyr Beq?"));
    }

    [Fact]
    public void ATalkListenerCountsOnlyForAnNpcAndOnlyWhereTheLineMarksAnArea()
    {
        var noSpots = new QuestScript
        {
            Quest = Pixies.Quest,
            Todos = new[] { new ScriptTodo(6, 7, 1, System.Array.Empty<ScriptSpot>(), "Speak with Thon Sul.") },
            MenuPrompts = Pixies.MenuPrompts,
            TalkObjects = Pixies.TalkObjects,
        };
        Assert.False(StepRules.OwnQuestion(noSpots, 7, Talking(ThonSul, StepObjectKind.Npc), "Lend your aid to Tyr Beq?"));
        var objectListener = new QuestScript
        {
            Quest = Pixies.Quest,
            Todos = Pixies.Todos,
            MenuPrompts = Pixies.MenuPrompts,
            TalkObjects = new (byte, uint)[] { (7, 2009000) },
        };
        Assert.False(StepRules.OwnQuestion(objectListener, 7, Talking(2009000, StepObjectKind.Object), "Lend your aid to Tyr Beq?"));
    }

    [Fact]
    public void OnlyTalkListenersCountNotAreasEnemiesOrItemTargets()
    {
        var listeners = new List<ListenerRow>
        {
            new(5000000, 3, 1, 10, 2), new(5020000, 0, 0, 15, 7), new(2458, 3, 1, 5, 1), new(1008829, 0, 0, 8, 2), new(2006876, 0, 0, 18, 8),
            new(1016836, 0, 0, 1, 2), new(2006874, 0, 0, 1, 3),
        };
        Assert.Equal(new (byte, uint)[] { (2, 1016836), (3, 2006874) }, EnemyRules.TalkObjects(listeners));
    }

    [Fact]
    public void NotTalkingNoYes()
    {
        Assert.False(StepRules.OwnQuestion(Pixies, 7, null, "Lend your aid to Tyr Beq?"));
        Assert.False(StepRules.OwnQuestion(Pixies, 7, new StepPlan(StepKind.Go, "go"), "Lend your aid to Tyr Beq?"));
    }
}
