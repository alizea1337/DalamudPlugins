using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Provenance.Core.Logic.Quests;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Guilds.Logic;

/// <summary>The three city-states with the crafting and gathering guilds, in the order a trip visits them by default.</summary>
public enum GuildCity { Gridania, LimsaLominsa, Uldah }

/// <summary>
/// A class's two guild quests: the intro ("So You Want to Be a …", accepted and done at one talk) and "Way of the …", whose
/// guildmaster hands over the tool and unlocks the class (game data, `.scratch/research/class-unlock/findings.md`).
/// </summary>
public sealed record GuildQuestPair(uint Job, uint IntroQuest, uint WayQuest, GuildCity City);

/// <summary>What the plan reads from the character: class levels (0: not unlocked), the best combat level, attuned cities.</summary>
/// <param name="CityName">The city's name in the game's language (null: English).</param>
public sealed record GuildUnlockInput(Func<uint, int> Level, int CombatLevel, Func<GuildCity, bool> Attuned, Func<GuildCity, string>? CityName = null);

/// <summary>A class not yet unlocked, and why it can't be unlocked now (null: it can).</summary>
public sealed record GuildUnlockEntry(uint Job, GuildCity City, string? Why);

/// <summary>What the trip does after a class it left to the player.</summary>
public enum LeftClass { GoOn, Wait, Stop }

/// <summary>Which crafting and gathering classes a trip can unlock, and in which order it visits their guilds.</summary>
public static class GuildUnlockPlan
{
    /// <summary>The level the game asks of a combat class before it lets a guild take the character on.</summary>
    public const int CombatLevelNeeded = 10;

    public static IReadOnlyList<GuildQuestPair> Guilds { get; } =
    [
        new(8, 65720, 65674, GuildCity.Gridania),
        new(9, 65721, 65827, GuildCity.LimsaLominsa),
        new(10, 65722, 65809, GuildCity.LimsaLominsa),
        new(11, 65723, 66144, GuildCity.Uldah),
        new(12, 65724, 65641, GuildCity.Gridania),
        new(13, 65725, 66070, GuildCity.Uldah),
        new(14, 65726, 66111, GuildCity.Uldah),
        new(15, 65727, 65807, GuildCity.LimsaLominsa),
        new(16, 65728, 66133, GuildCity.Uldah),
        new(17, 65729, 65539, GuildCity.Gridania),
        new(18, 66670, 66643, GuildCity.LimsaLominsa),
    ];

    /// <summary>How long a question or window left to the player may stay open before the trip stops.</summary>
    public static readonly TimeSpan AnswerLimit = TimeSpan.FromMinutes(2);

    /// <summary>
    /// After a class left to the player: the next one sets out once nothing is <paramref name="open"/> any more (under an open question
    /// the character can neither walk nor teleport), and the trip stops when that takes longer than <see cref="AnswerLimit"/>.
    /// </summary>
    public static LeftClass AfterLeaving(bool open, TimeSpan waited)
        => !open ? LeftClass.GoOn : waited < AnswerLimit ? LeftClass.Wait : LeftClass.Stop;

    public static GuildQuestPair? For(uint job) => Guilds.FirstOrDefault(g => g.Job == job);

    /// <summary>The city a zone belongs to (the city's two zones and their aetheryte plazas), null elsewhere.</summary>
    public static GuildCity? CityOf(uint territory) => territory switch
    {
        132 or 133 => GuildCity.Gridania,
        128 or 129 => GuildCity.LimsaLominsa,
        130 or 131 => GuildCity.Uldah,
        _ => null,
    };

    /// <summary>
    /// The classes not yet unlocked, in the guilds' order, each with why it can't go now. The combat level is the game's
    /// requirement as far as it can be read (it asks for the level 10 quest of the starting class): a hint, the giver's
    /// refusal is still caught by the run.
    /// </summary>
    public static IReadOnlyList<GuildUnlockEntry> Offer(GuildUnlockInput input)
    {
        var name = input.CityName ?? EnglishName;
        return Guilds.Where(g => input.Level(g.Job) <= 0).Select(g => new GuildUnlockEntry(g.Job, g.City,
            input.CombatLevel < CombatLevelNeeded ? L("Needs a combat job at level 10 first: the guilds take you on after its level 10 class quest.")
            : !input.Attuned(g.City) ? L($"The aetheryte in {name(g.City)} isn't attuned yet.")
            : null)).ToList();
    }

    /// <summary>The trip's order: one city at a time, the one the character is in first, then the default order; by class within a city.</summary>
    public static IReadOnlyList<uint> Order(IEnumerable<uint> jobs, GuildCity? here)
        => jobs.Select(For).OfType<GuildQuestPair>()
            .OrderBy(g => g.City == here ? -1 : (int)g.City).ThenBy(g => g.Job).Select(g => g.Job).ToList();

    /// <summary>
    /// A Yes/No question that is one of the class quests' own (<see cref="Questions"/>): the guild's "join?" and the
    /// guildmaster's "are you ready?" are answered Yes, any other question is the player's.
    /// </summary>
    public static bool OwnPrompt(IEnumerable<string> prompts, string question)
    {
        var asked = StepRules.Normal(question);
        return asked.Length > 0 && prompts.Any(p => StepRules.Normal(p).Equals(asked, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>
    /// The Yes/No question lines of a guild quest's text sheet (key to text). The quests write them under several key
    /// shapes: <c>_Q1_000_1</c>, <c>_Q1_1</c>, <c>_SYSTEM_Q0</c>, and in "Way of the Goldsmith" the question sits in an
    /// <c>_A1_000_1</c> row with Yes and No in the Q rows. So every Q and A row counts (Yes and No never match a question);
    /// spoken lines and journal lines don't.
    /// </summary>
    public static IReadOnlyList<string> Questions(IReadOnlyDictionary<string, string> lines)
        => lines.Where(kv => kv.Value.Length > 0 && QuestionRow.IsMatch(kv.Key)).Select(kv => kv.Value).ToList();

    private static readonly Regex QuestionRow = new(@"_(SYSTEM_)?[QA]\d+(_\d+)*$", RegexOptions.Compiled);

    private static string EnglishName(GuildCity city) => city switch
    {
        GuildCity.Gridania => "Gridania",
        GuildCity.LimsaLominsa => "Limsa Lominsa",
        _ => "Ul'dah",
    };
}
