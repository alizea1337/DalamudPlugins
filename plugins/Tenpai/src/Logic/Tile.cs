namespace Tenpai.Logic;

internal readonly record struct Tile(int Kind, bool Red = false)
{
    public static Tile Decode(int icon)
    {
        if (icon is < 76001 or > 76117) return new(-1);
        int face = (icon - 76001) % 40;
        return face switch
        {
            < 34 => new(face),
            <= 36 => new(4 + 9 * (face - 34), true),
            _ => new(-1)
        };
    }

    public static int[] Bonus(int[] faces, int mode) => mode switch
    {
        1 => faces,
        2 => faces.Select(t => t switch { 8 or 17 or 26 => t - 8, 30 => 27, 33 => 31, _ => t + 1 }).ToArray(),
        _ => []
    };

    public override string ToString() => $"{(Red ? 0 : Kind % 9 + 1)}{"mpsz"[Kind / 9]}";
}
