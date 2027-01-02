using System;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>A group of ten levels (1 to 10, 11 to 20 …), shared across the selected jobs.</summary>
internal static class LogSection
{
    private const int Size = 10;

    public static int Of(int level) => Math.Max(0, level - 1) / Size;
    public static (int From, int To) Levels(int section) => (section * Size + 1, (section + 1) * Size);
}
