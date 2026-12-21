namespace Gambit.Logic;

internal static class Opponents
{
    // One deterministic set of possible hands for all candidate moves, sampled from
    // real card faces. Neither the player's collection nor concealed faces are inputs.
    public static Card[][] Sample(Card[] shown, Card[] pool)
    {
        if (shown.All(c => !c.Empty)) return [shown.ToArray()];
        var candidates = pool.Where(c => !c.Empty && !shown.Contains(c)).Distinct().ToArray();
        if (candidates.Length < shown.Count(c => c.Empty)) return [];
        var random = new Random(577);
        Card[][] result = new Card[12][];
        for (int i = 0; i < result.Length; i++)
        {
            random.Shuffle(candidates);
            var hand = shown.ToArray();
            int next = 0;
            for (int slot = 0; slot < hand.Length; slot++)
                if (hand[slot].Empty) hand[slot] = candidates[next++];
            result[i] = hand;
        }
        return result;
    }
}
