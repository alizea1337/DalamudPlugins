namespace Provenance.Core.Logic.Character;

/// <summary>Between a progress request and its reader's next poll, even a loaded reply still belongs to that reader.</summary>
internal sealed class AchievementProgressSlot
{
    private object? reader;
    private long until;

    public bool Available(object caller, long now) => reader == null || reader == caller || now >= until;
    public void Sent(object caller, long now) { reader = caller; until = now + 5000; }
    public void Release(object caller) { if (reader == caller) reader = null; }
}
