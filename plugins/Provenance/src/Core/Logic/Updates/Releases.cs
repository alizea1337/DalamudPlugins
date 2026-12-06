using System;

namespace Provenance.Core.Logic.Updates;

/// <summary>
/// Release versions as Provenance writes them: "0.35.0" in the changelog and the settings, "0.35.0.0" in the feed and
/// the assembly. Only the first three numbers count; the fourth is always 0 in a release.
/// </summary>
public static class Releases
{
    /// <summary>Reads "0.35", "0.35.0", "0.35.0.0" or "v0.35.0" as major.minor.patch.</summary>
    public static bool TryParse(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        var t = text?.Trim() ?? "";
        if (t.StartsWith('v') || t.StartsWith('V')) t = t[1..];
        var parts = t.Split('.');
        if (parts.Length is < 2 or > 4) return false;
        var n = new int[3];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v)) return false;
            if (i < 3) n[i] = v;
        }
        version = new Version(n[0], n[1], n[2]);
        return true;
    }

    /// <summary>The version as players read it ("0.35.0"); text that isn't a version comes back as it was.</summary>
    public static string Display(string text) => TryParse(text, out var v) ? v.ToString(3) : text;

    /// <summary>Both are versions and <paramref name="a"/> is the later one.</summary>
    public static bool IsNewer(string? a, string? b)
        => TryParse(a, out var va) && TryParse(b, out var vb) && va > vb;
}
