using System.Collections.Generic;

namespace Provenance.Core.Logic.Character;

/// <summary>Where the game is with the character's completed achievements (the client's own three states).</summary>
public enum AchievementDataState { Invalid, Requested, Loaded }

/// <summary>
/// When Provenance asks the game for the character's completed achievements, the request the Achievements window makes
/// when it opens: only while an achievement list is on screen and waiting for them, at a safe moment, and once per
/// character per login (a failed answer isn't asked again; the list then offers to open the window). Also when the
/// list shows its hint: a few seconds after it appeared still without the data, so a quiet load doesn't flash it.
/// Times are milliseconds on one steady clock.
/// </summary>
public sealed class AchievementLoad
{
    /// <summary>A list drawn this recently counts as on screen.</summary>
    public const long OnScreenFor = 1000;

    /// <summary>How long the list waits for a quiet load before it shows the hint.</summary>
    public const long HintAfter = 3000;

    private readonly HashSet<ulong> asked = new();
    private long lastShown = long.MinValue / 2;
    private long lastNeeded = long.MinValue / 2;
    private long shownSince;

    /// <summary>An achievement list without the data was drawn now.</summary>
    public void Shown(long now)
    {
        if (now - lastShown > OnScreenFor) shownSince = now;
        lastShown = now;
    }

    /// <summary>A feature other than a list (the delivery title count) needs the data now; no hint follows from it.</summary>
    public void Needed(long now) => lastNeeded = now;

    private bool OnScreen(long now) => now - lastShown <= OnScreenFor;

    /// <summary>
    /// Whether to send the request now, called once a frame with the game's state. True at most once per character
    /// until the game has had the data (a later loss may ask again), a <see cref="Retry"/> or a new login; so neither
    /// two callers nor a state that hasn't turned to Requested yet can send it twice.
    /// </summary>
    /// <param name="safe">Logged in, not between areas, no scene running, the Achievements window closed.</param>
    public bool ShouldRequest(ulong character, AchievementDataState state, bool safe, long now)
    {
        if (character == 0) return false;
        if (state == AchievementDataState.Loaded) { asked.Remove(character); return false; }
        return safe && state == AchievementDataState.Invalid && (OnScreen(now) || now - lastNeeded <= OnScreenFor) && asked.Add(character);
    }

    /// <summary>The request went out for this character and hasn't been re-armed since.</summary>
    public bool Asked(ulong character) => asked.Contains(character);

    /// <summary>A deliberate new attempt (a new delivery run): this character may be asked for again.</summary>
    public void Retry(ulong character) => asked.Remove(character);

    /// <summary>Logged out: the game may drop the data, so the next login may ask again.</summary>
    public void LoggedOut() => asked.Clear();

    /// <summary>The list has waited long enough for a quiet load: show the hint and the link to the window.</summary>
    public bool HintDue(long now) => OnScreen(now) && now - shownSince >= HintAfter;

    /// <summary>Done and total, or null while any state is unknown (or the list is empty).</summary>
    public static (int Done, int Total)? Tally(IReadOnlyCollection<bool?> states)
    {
        if (states.Count == 0) return null;
        var done = 0;
        foreach (var state in states)
        {
            if (state == null) return null;
            if (state == true) done++;
        }
        return (done, states.Count);
    }
}
