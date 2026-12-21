namespace Tenpai.Logic;

/// <summary>
/// The game's "Dangerous Tile Marker": a gem over a hand tile, drawn from the enemy list's enmity parts
/// (EnemyList.tex parts 1 yellow-green, 2 orange, 3 red). Tenpai shows it next to its own advice.
/// </summary>
internal static class Risk
{
    public static int Level(int part) => part is >= 1 and <= 3 ? part : 0;

    /// <summary>The risk shown over hand slot <paramref name="number"/> (0..13); 0 when unknown.</summary>
    public static int Of(int[] risks, int number) => number >= 0 && number < risks.Length ? risks[number] : 0;

    /// <summary>
    /// The first of the ranked discards the game marks as less risky than the advised one; null when there is none.
    /// <paramref name="risks"/> is indexed by hand slot number. Kept apart from <see cref="Slot"/> so a gem that comes and
    /// goes never restarts a search.
    /// </summary>
    public static Discard? Lower(Slot[] slots, Discard[] moves, int[] risks)
    {
        if (moves.Length == 0) return null;
        int advised = Of(risks, slots[moves[0].Index].Number);
        return advised == 0 ? null : moves.Skip(1).FirstOrDefault(m => Of(risks, slots[m.Index].Number) < advised);
    }
}
