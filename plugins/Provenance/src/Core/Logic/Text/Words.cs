using System;

namespace Provenance.Core.Logic.Text;

/// <summary>Small pieces of wording the pages share: counts and how long ago something was.</summary>
public static class Words
{
    /// <summary>"1 place", "3 places".</summary>
    public static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

    /// <summary>"just now", "5 min ago", "3 h ago", then the day ("29 Nov").</summary>
    public static string Ago(DateTime utc, DateTime nowUtc)
    {
        var span = nowUtc - utc;
        if (span.TotalMinutes < 1) return "just now";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} min ago";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours} h ago";
        return utc.ToLocalTime().ToString("d MMM");
    }

    /// <summary><see cref="Ago(DateTime, DateTime)"/> from now.</summary>
    public static string Ago(DateTime utc) => Ago(utc, DateTime.UtcNow);
}
