namespace Tenpai.Logic;

/// <summary>Which hand slots the game shows raised.</summary>
internal static class Selection
{
    // A face this many pixels above the lowest one is lifted; tiles lying flat differ by less.
    private const float Lift = 3;

    /// <summary>The slots whose button is checked or whose face is lifted, in hand order.</summary>
    public static int[] Raised(ReadOnlySpan<(int Slot, bool Checked, float Y)> buttons)
    {
        float flat = Flat(buttons);
        List<int> raised = [];
        foreach (var b in buttons)
            if (b.Checked || Lifted(b.Y, flat)) raised.Add(b.Slot);
        return raised.ToArray();
    }

    /// <summary>
    /// How the game shows each raised slot, for the log: its button is checked, its face is lifted, or both. No pixels: a
    /// tile sliding up is one raise.
    /// </summary>
    public static string Describe(ReadOnlySpan<(int Slot, bool Checked, float Y)> buttons)
    {
        float flat = Flat(buttons);
        List<string> how = [];
        foreach (var b in buttons)
        {
            bool lifted = Lifted(b.Y, flat);
            if (b.Checked || lifted) how.Add($"slot {b.Slot} {(b.Checked ? lifted ? "checked and lifted" : "checked" : "lifted")}");
        }
        return how.Count == 0 ? "none" : string.Join("; ", how);
    }

    private static float Flat(ReadOnlySpan<(int Slot, bool Checked, float Y)> buttons)
    {
        float flat = float.MinValue;
        foreach (var b in buttons) flat = Math.Max(flat, b.Y);
        return flat;
    }

    private static bool Lifted(float y, float flat) => flat - y >= Lift;
}
