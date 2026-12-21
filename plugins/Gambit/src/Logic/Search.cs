namespace Gambit.Logic;

internal sealed record Position(Piece[] Board, Card[] Hand, Card[] Opponent, Rules Rules, int Forced = -1)
{
    public bool SameAs(Position? other) => other != null && Rules == other.Rules && Forced == other.Forced &&
        Board.AsSpan().SequenceEqual(other.Board) && Hand.AsSpan().SequenceEqual(other.Hand) &&
        Opponent.AsSpan().SequenceEqual(other.Opponent);
}
internal sealed record Move(int Slot, int Cell, int Flips, int Score);

internal static class Search
{
    public static Move? Best(Position turn, Card[]? pool = null)
    {
        static bool Invalid(Card card) => card != default && (card.Type is < 0 or > 4 ||
            card.Top is < 1 or > 10 || card.Bottom is < 1 or > 10 || card.Right is < 1 or > 10 || card.Left is < 1 or > 10);
        if (turn.Board.Any(p => Invalid(p.Card)) || turn.Hand.Any(Invalid) || turn.Opponent.Any(Invalid)) return null;
        if (turn.Board.Length != 9 || turn.Hand.Length > 5 || turn.Opponent.Length > 5 ||
            (turn.Rules & Rules.Roulette) != 0 || turn.Forced >= turn.Hand.Length ||
            (turn.Rules & Rules.Chaos) != 0 && turn.Forced < 0) return null;
        int empty = turn.Board.Count(p => p.Card.Empty);
        int own = turn.Hand.Count(c => !c.Empty);
        if (!MatchProgress.OurTurn(9 - empty, own, turn.Opponent.Length)) return null;

        if ((turn.Rules & Rules.ThreeOpen) != 0 && turn.Opponent.Count(c => !c.Empty) > 3) return null;
        bool hidden = turn.Opponent.Any(c => c.Empty);
        if (hidden && (turn.Rules & Rules.AllOpen) != 0) return null;
        var samples = Opponents.Sample(turn.Opponent, pool ?? []);
        if (samples.Length == 0) return null;
        var blue = turn.Hand.ToArray();
        int depth = empty <= 5 ? empty : empty == 6 ? 4 : 3;
        Move? best = null;
        Span<Piece> copy = stackalloc Piece[9];
        for (int slot = 0; slot < blue.Length; slot++)
        {
            if (blue[slot].Empty || turn.Forced >= 0 && turn.Forced != slot) continue;
            var card = blue[slot];
            blue[slot] = default;
            for (int cell = 0; cell < 9; cell++)
            {
                if (!turn.Board[cell].Card.Empty) continue;
                turn.Board.CopyTo(copy);
                int flips = Board.Play(copy, cell, card, true, turn.Rules);
                int score = 0;
                foreach (var red in samples)
                    score += Evaluate(copy, blue, red, false, turn.Rules,
                        empty - 1, depth - 1, int.MinValue, int.MaxValue);
                score /= samples.Length;
                if (best == null || score > best.Score || score == best.Score && flips > best.Flips)
                    best = new(slot, cell, flips, score);
            }
            blue[slot] = card;
            if ((turn.Rules & Rules.Order) != 0) break;
        }
        return best;
    }

    private static int Evaluate(ReadOnlySpan<Piece> board, Span<Card> blue, Span<Card> red, bool ours,
        Rules rules, int empty, int depth, int alpha, int beta)
    {
        if (empty == 0 || depth == 0) return Value(board, blue, rules, empty == 0);
        int best = ours ? int.MinValue : int.MaxValue;
        var hand = ours ? blue : red;
        Span<Piece> copy = stackalloc Piece[9];
        for (int i = 0; i < hand.Length; i++)
        {
            if (hand[i].Empty) continue;
            var card = hand[i];
            hand[i] = default;
            for (int cell = 0; cell < 9; cell++)
            {
                if (!board[cell].Card.Empty) continue;
                board.CopyTo(copy);
                Board.Play(copy, cell, card, ours, rules);
                int score = Evaluate(copy, blue, red, !ours, rules, empty - 1, depth - 1, alpha, beta);
                if (ours) { best = Math.Max(score, best); alpha = Math.Max(best, alpha); }
                else { best = Math.Min(score, best); beta = Math.Min(best, beta); }
                if (beta <= alpha) break;
            }
            hand[i] = card;
            if (beta <= alpha || (rules & Rules.Order) != 0) break;
        }
        return best;
    }

    private static int Value(ReadOnlySpan<Piece> board, ReadOnlySpan<Card> hand, Rules rules, bool final)
    {
        int ours = 0, exposure = 0;
        foreach (var card in hand) if (!card.Empty) ours++;
        for (int cell = 0; cell < 9; cell++)
        {
            var tile = board[cell];
            if (tile.Card.Empty) continue;
            if (tile.Blue) ours++;
            if (final) continue;
            for (int d = 0; d < 4; d++)
            {
                int next = Board.Neighbour(cell, d);
                if (next < 0 || !board[next].Card.Empty) continue;
                int edge = tile.Card.Side(d);
                int risk = (rules & Rules.Reverse) != 0 ? edge - 1 : 10 - edge;
                exposure += tile.Blue ? -risk : risk;
            }
        }
        return (ours - 5) * (final ? 1000 : 24) + exposure;
    }
}
