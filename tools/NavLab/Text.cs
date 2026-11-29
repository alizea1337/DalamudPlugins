using System.Globalization;
using System.Numerics;

namespace NavLab;

/// <summary>How the bench writes numbers: always the same way (invariant culture), whatever the PC is set to.</summary>
public static class Text
{
    /// <summary>A point to a tenth of a yalm.</summary>
    public static string Show(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"({v.X:0.0}, {v.Y:0.0}, {v.Z:0.0})");

    /// <summary>A size in megabytes to a tenth.</summary>
    public static string Mb(long bytes) => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1048576.0:0.0} MB");
}
