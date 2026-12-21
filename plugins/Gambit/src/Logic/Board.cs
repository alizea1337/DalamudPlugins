namespace Gambit.Logic;

[Flags]
public enum Rules
{
    None = 0, Roulette = 1 << 1, AllOpen = 1 << 2, ThreeOpen = 1 << 3,
    Same = 1 << 4, SuddenDeath = 1 << 5, Plus = 1 << 6, Random = 1 << 7,
    Order = 1 << 8, Chaos = 1 << 9, Reverse = 1 << 10, FallenAce = 1 << 11,
    Ascension = 1 << 12, Descension = 1 << 13, Swap = 1 << 14, Draft = 1 << 15
}

internal readonly record struct Card(int Top, int Right, int Bottom, int Left, int Type = 0)
{
    public bool Empty => Top == 0;
    public int Side(int d) => d switch { 0 => Top, 1 => Right, 2 => Bottom, _ => Left };
}

internal readonly record struct Piece(Card Card, bool Blue);

internal static class Board
{
    internal static int Neighbour(int cell, int d) => d switch
    {
        0 when cell >= 3 => cell - 3,
        1 when cell % 3 < 2 => cell + 1,
        2 when cell < 6 => cell + 3,
        3 when cell % 3 > 0 => cell - 1,
        _ => -1
    };

    private static bool Beats(int a, int b, Rules rules)
    {
        if ((rules & Rules.Reverse) != 0) (a, b) = (b, a);
        return a > b || (rules & Rules.FallenAce) != 0 && a == 1 && b == 10;
    }

    private static int Value(Card card, int d, ReadOnlySpan<int> shift)
        => Math.Clamp(card.Side(d) + shift[card.Type], 1, 10);

    public static int Play(Span<Piece> board, int cell, Card card, bool blue, Rules rules)
    {
        Span<int> shift = stackalloc int[5];
        shift.Clear();
        int step = (rules & Rules.Ascension) != 0 ? 1 : (rules & Rules.Descension) != 0 ? -1 : 0;
        if (step != 0)
            foreach (var piece in board)
                if (piece.Card.Type != 0) shift[piece.Card.Type] += step;
        board[cell] = new(card, blue);
        Span<int> queue = stackalloc int[9];
        int flips = 0, queued = 0;
        for (int d = 0; d < 4; d++)
        {
            int other = Neighbour(cell, d);
            if (other < 0 || board[other].Card.Empty || board[other].Blue == blue) continue;
            int a = Value(card, d, shift);
            int b = Value(board[other].Card, d ^ 2, shift);
            bool combo = false;
            if ((rules & (Rules.Same | Rules.Plus)) != 0)
            {
                for (int side = 0; side < 4; side++)
                {
                    int peer = Neighbour(cell, side);
                    if (side == d || peer < 0 || board[peer].Card.Empty) continue;
                    int x = Value(card, side, shift);
                    int y = Value(board[peer].Card, side ^ 2, shift);
                    if ((rules & Rules.Same) != 0 && a == b && x == y ||
                        (rules & Rules.Plus) != 0 && a + b == x + y) combo = true;
                }
            }
            if (!combo && !Beats(a, b, rules)) continue;
            board[other] = new(board[other].Card, blue);
            flips++;
            if (combo) queue[queued++] = other;
        }

        // Only Same/Plus captures start chains. Following flips use normal comparisons.
        for (int i = 0; i < queued; i++)
        {
            int source = queue[i];
            for (int d = 0; d < 4; d++)
            {
                int other = Neighbour(source, d);
                if (other < 0 || board[other].Card.Empty || board[other].Blue == blue) continue;
                if (!Beats(Value(board[source].Card, d, shift), Value(board[other].Card, d ^ 2, shift), rules)) continue;
                board[other] = new(board[other].Card, blue);
                queue[queued++] = other;
                flips++;
            }
        }
        return flips;
    }
}
