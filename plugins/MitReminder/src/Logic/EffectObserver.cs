namespace MitReminder.Logic;

// Match a fresh status application on the intended entity. A foreign application,
// a cooldown or a status already present on first observation is not a confirmation.
internal sealed class EffectObserver
{
    private (uint Player, uint Action, uint Status, uint Holder) previous;
    private float remaining;

    public void Reset() => previous = default;

    public bool Applied(uint player, uint action, uint status, uint holder, uint source, float seconds)
    {
        var current = (player, action, status, holder);
        float own = source == player && float.IsFinite(seconds) ? Math.Max(0, seconds) : 0;
        bool applied = player != 0 && status != 0 && holder != 0 && previous == current && own > remaining + 0.25f;
        previous = current;
        remaining = own;
        return applied;
    }
}
