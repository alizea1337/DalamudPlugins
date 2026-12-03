using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Text;

namespace Provenance.Modules.Deliveries.Logic;

internal static class DeliveryScripWarning
{
    internal const uint PurpleCrafters = 33913, PurpleGatherers = 33914, OrangeCrafters = 41784, OrangeGatherers = 41785;

    /// <summary>Exact versions of the game's loss warning for the scrips this request pays.
    /// A null slot is hidden. Zero renders the same slot with no item name.</summary>
    public static IReadOnlyList<QuestionShape> For(DeliveryKind kind, uint first, uint second, Func<uint?, uint?, string> format)
    {
        // The live request leaves its second item empty below the level for orange scrips.
        if ((kind, first, second) is not ((DeliveryKind.Craft, PurpleCrafters, 0 or OrangeCrafters) or
                (DeliveryKind.Gather or DeliveryKind.Fish, PurpleGatherers, 0 or OrangeGatherers))) return [];
        var known = new List<QuestionShape>(3);
        Add(first, null);
        if (second != 0)
        {
            Add(null, second);
            Add(first, second);
        }
        return known;

        void Add(uint? a, uint? b)
        {
            var text = format(a, b);
            var shape = QuestionShape.Of(text);
            // If omitting a name gives the same text, the game couldn't identify that loss.
            if (!shape.Fits(text) || a.HasValue && shape.Fits(format(0, b)) || b.HasValue && shape.Fits(format(a, 0))) return;
            known.Add(shape);
        }
    }
}
