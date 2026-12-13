using System.Collections.Generic;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Tribes.Logic;

/// <summary>Why a rank quest (or a Qitari stela quest) is the player's to play, or nothing: Provenance can play it.</summary>
public enum RankRule
{
    /// <summary>On the checked list, with nothing in its data the run can't do: "Play the rank quest" plays it.</summary>
    Play,
    /// <summary>A shooting minigame (Kojin 2974, Namazu 3100): never automated.</summary>
    Minigame,
    /// <summary>A solo duty (Kojin 2977, Ananta 3040, Pixies 3687): never entered.</summary>
    QuestBattle,
    /// <summary>Someone walks along with the player.</summary>
    Escort,
    /// <summary>Done unseen under a spell, or carrying something in both arms.</summary>
    StealthOrCarry,
    /// <summary>Goes into a copy of a zone only the quest uses.</summary>
    PrivateArea,
    /// <summary>An emote or a /say line.</summary>
    Public,
    /// <summary>A step for another class partway through (<c>ClassJobCategory1</c>), as the Ixal dailies have.</summary>
    OtherClass,
    /// <summary>Not one of the quests Provenance has been checked on.</summary>
    NotChecked,
    /// <summary>Not a rank quest or a stela quest (a daily, an unlock quest).</summary>
    NotRankQuest,
}

/// <summary>A verdict on one rank quest: Provenance plays it, or the player does, and why (plain words for the page and the prompt).</summary>
public sealed record RankVerdict(RankRule Rule, string? Reason)
{
    public bool CanPlay => Rule == RankRule.Play;
}

/// <summary>
/// Which rank quests (and Qitari stela quests) the "Play the rank quest" button plays, as one table. The run plays only
/// quests on <see cref="Checked"/>, and even those only while their data shows nothing it can't do; every other one keeps
/// a specific reason for the player.
/// </summary>
/// <remarks>
/// <para>From the rank-up research (<c>.scratch/research/vista-rankup/rankup.md</c>, game data 7.58) and the lead's scope:</para>
/// <list type="bullet">
/// <item>Checked: the talk-and-hand-in final quests, the craft or gather hand-ins, the open-world fights and quest mounts,
/// and the six stela quests (talk and a cutscene each; the player picks one of each pair).</item>
/// <item>Never played: the three solo duties (2977, 3040, 3687), the two minigames (2974, 3100), the escort quests,
/// the Sylphs' stealth and carry quest, the quests that go into a zone only the quest uses (Kobolds, Sahagin, a Pixie
/// quest, the Omicrons) and the Vanu Vanu's dance emote (2170).</item>
/// </list>
/// </remarks>
public static class RankQuestPolicy
{
    /// <summary>The rank quests with a solo duty: never played, whatever the data or the list says.</summary>
    public static readonly IReadOnlySet<ushort> QuestBattles = new HashSet<ushort> { 2977, 3040, 3687 };

    /// <summary>Rank quests where someone walks along with you (the research's list; 5259's script shows no escort, but it stays with the player until it's checked).</summary>
    public static readonly IReadOnlySet<ushort> Escorts = new HashSet<ushort> { 1256, 4546, 4547, 4683, 5258, 5259 };

    /// <summary>The Sylphs' "Pilfered Podlings": unseen under a spell, carrying podlings.</summary>
    public static readonly IReadOnlySet<ushort> StealthOrCarry = new HashSet<ushort> { 1254 };

    /// <summary>Rank quests that go into a zone only the quest uses.</summary>
    public static readonly IReadOnlySet<ushort> PrivateAreas = new HashSet<ushort> { 1322, 1324, 1376, 1377, 1378, 3684, 4602, 4603, 4604, 4605, 4606 };

    /// <summary>The Vanu Vanu's "Nest Side Story": a dance emote on cue.</summary>
    public static readonly IReadOnlySet<ushort> Emotes = new HashSet<ushort> { 2170 };

    /// <summary>The quests whose last step is talk and a cutscene (each society's final rank quest), 4606 left out for its zone.</summary>
    public static readonly IReadOnlySet<ushort> TalkOnly = new HashSet<ushort>
    {
        2225, 2260, 2327, 2978, 3102, 3688, 3799, 3901, 4550, 4686, 5198, 5260, 5335,
    };

    /// <summary>Craft or gather and hand it over: no fight, no mount, no zone of the quest's own, nobody walking along.</summary>
    public static readonly IReadOnlySet<ushort> CraftOrGather = new HashSet<ushort>
    {
        3897, 3898, 3899, 3900,             // Dwarves
        5331, 5332, 5333, 5334,             // Yok Huy
        4682, 4684, 4685,                   // Loporrits
        5256, 5257,                         // Mamool Ja
        2322, 2324, 2325, 2326,             // Moogles
        1488, 1489, 1490, 1491, 1492, 1493, // Ixal
        3098, 3101,                         // Namazu
        3795, 3796, 3797, 3798,             // Qitari
        5195, 5196, 5197,                   // Pelupelu
        3041,                               // Ananta
    };

    /// <summary>Open-world fights and quest mounts, on a combat job (or a crafter's for the Moogles' and Namazu's mounts).</summary>
    public static readonly IReadOnlySet<ushort> FightsAndMounts = new HashSet<ushort>
    {
        1219, 1220, 1221,                   // Amalj'aa
        2165, 2166, 2167, 2168, 2169,       // Vanu Vanu
        2256, 2257, 2258, 2259,             // Vath
        2975, 2976,                         // Kojin
        3037, 3038, 3039,                   // Ananta
        5194,                               // Pelupelu
        2321, 2323,                         // Moogles
        3099,                               // Namazu
        3685, 3686,                         // Pixies
    };

    /// <summary>The Qitari stela quests, a pair before each of rank quests 3796-3798 (one of each pair is played).</summary>
    public static readonly IReadOnlySet<ushort> Stelae = new HashSet<ushort> { 3800, 3801, 3802, 3803, 3804, 3805 };

    /// <summary>Every quest Provenance has been checked on.</summary>
    public static readonly IReadOnlySet<ushort> Checked = TalkOnly.Concat(CraftOrGather).Concat(FightsAndMounts).Concat(Stelae).ToHashSet();

    private const string Minigame = "A shooting minigame: Provenance doesn't fake its result";
    private const string Duty = "Plays a solo duty: Provenance doesn't enter duties, so play this one yourself";
    private const string Escort = "Someone walks along with you, and Provenance can't follow an escort: play this one yourself";
    private const string Stealth = "Has you stay unseen under a spell or carry something, which Provenance can't do: play this one yourself";
    private const string Private = "Goes into a zone only the quest uses, which Provenance hasn't been checked in: play this one yourself";
    private const string Public = "Has an emote or a /say line, which Provenance doesn't do in rank quests: play this one yourself";
    private const string NotChecked = "Provenance hasn't been checked on this quest yet";
    private const string Other = "Has a step for another class partway through, and the run doesn't change class inside a quest: play this one yourself";

    /// <summary>The verdict on a rank quest or stela quest. Order: never-automated first, then the data's flags, then the list.</summary>
    public static RankVerdict Judge(TribeQuest quest)
    {
        if (quest.Kind is not (TribeQuestKind.RankUp or TribeQuestKind.Side))
            return new RankVerdict(RankRule.NotRankQuest, L("Not a rank quest"));
        var n = quest.Number;
        if (QuestPolicy.Minigames.Contains(n) || quest.Has(StepKinds.Snipe)) return new RankVerdict(RankRule.Minigame, Text(Minigame));
        if (QuestBattles.Contains(n) || quest.Has(StepKinds.QuestBattle)) return new RankVerdict(RankRule.QuestBattle, Text(Duty));
        if (Escorts.Contains(n) || quest.Has(StepKinds.Escort)) return new RankVerdict(RankRule.Escort, Text(Escort));
        if (StealthOrCarry.Contains(n) || quest.Has(StepKinds.Stealth | StepKinds.Carry)) return new RankVerdict(RankRule.StealthOrCarry, Text(Stealth));
        if (PrivateAreas.Contains(n) || quest.Has(StepKinds.PrivateArea)) return new RankVerdict(RankRule.PrivateArea, Text(Private));
        if (Emotes.Contains(n) || quest.Has(StepKinds.Emote | StepKinds.Say)) return new RankVerdict(RankRule.Public, Text(Public));
        if (quest.Has(StepKinds.OtherClass)) return new RankVerdict(RankRule.OtherClass, Text(Other));
        if (!Checked.Contains(n)) return new RankVerdict(RankRule.NotChecked, Text(NotChecked));
        return new RankVerdict(RankRule.Play, null);
    }

    /// <summary>
    /// The verdict once the quest's script is read (the run does this before it plays): a /say or emote line the data
    /// doesn't flag for a story quest still keeps it with the player.
    /// </summary>
    public static RankVerdict Judge(TribeQuest quest, bool scriptSays, bool scriptEmotes)
    {
        var v = Judge(quest);
        return v.CanPlay && (scriptSays || scriptEmotes) ? new RankVerdict(RankRule.Public, Text(Public)) : v;
    }

    private static string Text(string reason) => reason switch
    {
        Minigame => L("A shooting minigame: Provenance doesn't fake its result"),
        Duty => L("Plays a solo duty: Provenance doesn't enter duties, so play this one yourself"),
        Escort => L("Someone walks along with you, and Provenance can't follow an escort: play this one yourself"),
        Stealth => L("Has you stay unseen under a spell or carry something, which Provenance can't do: play this one yourself"),
        Private => L("Goes into a zone only the quest uses, which Provenance hasn't been checked in: play this one yourself"),
        Public => L("Has an emote or a /say line, which Provenance doesn't do in rank quests: play this one yourself"),
        NotChecked => L("Provenance hasn't been checked on this quest yet"),
        Other => L("Has a step for another class partway through, and the run doesn't change class inside a quest: play this one yourself"),
        _ => reason,
    };
}
