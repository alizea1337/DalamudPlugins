namespace Tenpai.Logic;

/// <summary>The Mahjong window's state numbers (its first value), as seen in live play.</summary>
internal static class EmjState
{
    /// <summary>A new hand is being dealt.</summary>
    public const int Deal = 2;
    /// <summary>The own turn, no tile highlighted yet.</summary>
    public const int OwnTurn = 6;
    /// <summary>Another player's turn, and the question whether to call its discard.</summary>
    public const int Others = 15;
    /// <summary>The scores move from player to player.</summary>
    public const int ScoreTransfer = 27;
    /// <summary>The own turn after a call, no tile highlighted yet.</summary>
    public const int AfterCall = 28;
    /// <summary>A hand's result is shown whole.</summary>
    public const int Result = 29;
    /// <summary>The own turn with a tile highlighted for discarding.</summary>
    public const int Selecting = 30;
    /// <summary>A hand has ended; its result builds up.</summary>
    public const int HandEnd = 32;

    /// <summary>The player has to discard, declare or win.</summary>
    public static bool Own(int state) => state is OwnTurn or AfterCall or Selecting;

    /// <summary>The own hand can be read and may have a decision to make.</summary>
    public static bool Playing(int state) => Own(state) || state == Others;
}
