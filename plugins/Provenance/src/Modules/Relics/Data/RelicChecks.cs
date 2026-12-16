using System.Collections.Generic;
using Lumina.Excel.Sheets;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Text;
using Provenance.Modules.Relics.Logic;

namespace Provenance.Modules.Relics.Data;

internal sealed class RelicChecks : ISelfCheckPart
{
    public string Feature => "Relics";

    private static RelicDeliveryPrompt? DeliveryQuestion()
    {
        var sheet = Services.Data.Excel.GetSheet<Addon>();
        return RelicExchange.DeliveryQuestion(sheet.GetRowOrDefault(11194)?.Text.ToMacroString(),
            sheet.GetRowOrDefault(11195)?.Text.ToMacroString());
    }

    public static QuestionShape? Match(GameCatalog? catalog, RelicStage stage, string? prompt)
    {
        if (catalog == null || prompt == null || DeliveryQuestion() is not { } shape) return null;
        var incoming = catalog.ItemName(stage.Tool);
        var bound = RelicExchange.BindDelivery(shape, catalog.ItemName(stage.Previous), incoming);
        if (bound?.Fits(prompt) == true) return bound;
        // The English row explicitly requests the plural form of the outgoing noun.
        if (!shape.PluralOutgoing) return null;
        bound = RelicExchange.BindDelivery(shape, catalog.ItemNamePlural(stage.Previous), incoming);
        return bound?.Fits(prompt) == true ? bound : null;
    }

    public IEnumerable<CheckItem> Check()
    {
        const string label = "Addon 11194 and 11195 (tool exchange)";
        yield return DeliveryQuestion() != null ? CheckItem.Ok(Feature, CheckKind.Data, label)
            : CheckItem.Broken(Feature, CheckKind.Data, label, "the tool exchange question changed or is missing",
                "Provenance leaves the question open and stops the exchange");
    }
}
