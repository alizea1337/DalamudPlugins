namespace Provenance.Core.Logic.Run;

/// <summary>
/// Whether a remembered retainer's items count. One whose subscription ended stays in the game's list but can't be called, so what it
/// held must not be planned with.
/// </summary>
/// <param name="Listed">What the game's list last said about it.</param>
/// <param name="Usable">Its items count.</param>
internal readonly record struct RetainerUse(bool Listed, bool Usable)
{
    /// <summary>The state of a retainer whose inventory was just open.</summary>
    public static readonly RetainerUse Opened = new(true, true);

    /// <summary>The game's list was read. Only a change counts: a retainer that wouldn't open stays out though the list never said why.</summary>
    public RetainerUse Read(bool available) => available == Listed ? this : new(available, available);

    /// <summary>It was called at the bell and didn't come.</summary>
    public RetainerUse DidNotOpen() => this with { Usable = false };
}
