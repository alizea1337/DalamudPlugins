namespace Provenance.Core.Logic.Updates;

/// <summary>What to do at load: announce the update or not, and which version to keep as the last one seen.</summary>
public readonly record struct LoadNotice(bool Announce, string? Remember);

/// <summary>When Provenance tells the player about a version: once per version, never on a first install or a dev build.</summary>
public static class UpdateRules
{
    /// <summary>
    /// At load. A first install only remembers the version (the player has just picked it, there is nothing new to tell);
    /// settings from before versions were remembered count as an update. A dev build leaves the remembered version alone,
    /// so the next release still gets its notice. Going back to an older version is remembered but not announced.
    /// </summary>
    public static LoadNotice AfterLoad(string current, string? lastSeen, bool firstInstall, bool devBuild)
    {
        if (devBuild) return new LoadNotice(false, lastSeen);
        if (firstInstall) return new LoadNotice(false, current);
        if (!Releases.TryParse(lastSeen, out _)) return new LoadNotice(true, current);
        return new LoadNotice(Releases.IsNewer(current, lastSeen), current);
    }

    /// <summary>The feed holds a later version than the installed one that hasn't been announced yet.</summary>
    public static bool AnnounceAvailable(string current, string feedVersion, string? lastAnnounced)
        => Releases.IsNewer(feedVersion, current)
           && (!Releases.TryParse(lastAnnounced, out _) || Releases.IsNewer(feedVersion, lastAnnounced));
}
