namespace Gambit.Logic;

internal static class Collection
{
    public static Entry[] Filter(Entry[] rows, string query, int filter)
    {
        query = query.Trim();
        return rows.Where(e => (filter == 0 || e.Owned == (filter == 1)) &&
            (e.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || e.German.Contains(query, StringComparison.OrdinalIgnoreCase)
                || e.Id.ToString() == query)).ToArray();
    }
}
