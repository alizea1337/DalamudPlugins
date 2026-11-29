using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Provenance.Core.Logic.SavedPlaces;

/// <summary>An innkeeper's own texts (the game's <c>warp/WarpInn…</c> sheet of key and text rows), read for the menu entry that leads to the room.</summary>
public static class InnTexts
{
    private static readonly Regex Answer = new(@"_A(\d+)_", RegexOptions.CultureInvariant);

    /// <summary>
    /// "Retire to an inn room.": the first answer of the longest answer list (the menu offered once the room is open;
    /// strangers get a short one without it). Null when the texts have no answers.
    /// </summary>
    public static string? RoomEntry(IEnumerable<(string Key, string Text)> rows)
    {
        var lists = rows.Select(r => (Match: Answer.Match(r.Key), r.Text))
            .Where(r => r.Match.Success && r.Text.Trim().Length > 0)
            .GroupBy(r => r.Match.Groups[1].Value)
            .ToList();
        return lists.Count == 0 ? null : lists.OrderByDescending(g => g.Count()).First().First().Text.Trim();
    }
}
