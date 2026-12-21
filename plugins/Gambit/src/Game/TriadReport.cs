using Gambit.Logic;
using TableUI.Logic;

namespace Gambit.Game;

// The debug log's lines and the bug report's part about the match: card numbers, cells, rule flags and states only,
// never the opponent's name or any other text read from the game.
internal sealed partial class Triad
{
    private string noted = "";

    public override string ReportTag => "GAM1:";

    /// <summary>
    /// Logs why Gambit handed the turn over or what it did, once per turn and change (Observe runs every 90 ms). The
    /// turn is part of the key, so the same text on a later turn or in the next match is logged again.
    /// </summary>
    private void Note(string text)
    {
        var key = $"{revision}:{text}";
        if (key == noted) return;
        noted = key;
        log.Information("Gambit {Text} (autoplay {Autoplay}, position {Revision})", text, Settings.Autoplay, revision);
    }

    public override void Report(ReportText report)
    {
        report.Line($"Table open: {Active}, handed to the player: {Manual}, turn handed over by the match count: {progress.Manual}");
        report.Line($"Last noted: {(noted.Length > 0 ? noted : "nothing")}; position revision {revision}");
        if (position is { } p)
        {
            report.Line($"Rules: {p.Rules}; forced slot {p.Forced}");
            report.Line("Board (cell:card, b blue r red): " + string.Join(" ", p.Board.Select((piece, cell) =>
                piece.Card == default ? $"{cell}:-" : $"{cell}:{Face(piece.Card)}{(piece.Blue ? "b" : "r")}")));
            report.Line("Hand (slot:card): " + string.Join(" ", p.Hand.Select((card, slot) => $"{slot}:{(card == default ? "-" : Face(card))}")));
            report.Line("Opponent's cards shown: " + string.Join(" ", p.Opponent.Select(card => card == default ? "?" : Face(card))));
        }
        else report.Line("No match read this turn.");
        if (move is { } m) report.Line($"Move: slot {m.Slot} to cell {m.Cell}, flips {m.Flips}, score {m.Score}");
    }

    private static string Face(Card c) => $"{c.Top}/{c.Right}/{c.Bottom}/{c.Left}t{c.Type}";
}
