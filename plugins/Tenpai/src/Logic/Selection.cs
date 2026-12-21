namespace Tenpai.Logic;

/// <summary>Which hand slot the game shows raised.</summary>
internal static class Selection
{
    // -1 when nothing is marked, -2 when two different slots appear selected.
    public static int Selected(ReadOnlySpan<(int Slot, bool Checked, float Y)> buttons)
    {
        float baseline = float.MinValue;
        foreach (var b in buttons) baseline = Math.Max(baseline, b.Y);
        int selected = -1;
        foreach (var b in buttons)
        {
            if (!b.Checked && baseline - b.Y < 3) continue;
            if (selected >= 0) return -2;
            selected = b.Slot;
        }
        return selected;
    }
}
