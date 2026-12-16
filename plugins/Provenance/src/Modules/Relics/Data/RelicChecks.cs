using System.Collections.Generic;
using ECommons;
using Lumina.Excel.Sheets;
using Provenance.Core;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Text;
using Provenance.Modules.Relics.Logic;

namespace Provenance.Modules.Relics.Data;

internal sealed class RelicChecks : ISelfCheckPart
{
    public string Feature => "Relics";

    private static QuestionShape? DeliveryQuestion()
    {
        var sheet = Services.Data.GetExcelSheet<Addon>();
        return RelicExchange.DeliveryQuestion(sheet.GetRowOrDefault(11194)?.Text.ToMacroString(),
            sheet.GetRowOrDefault(11195)?.Text.ToMacroString());
    }

    /// <summary>The prompt fits the exchange question with its gaps unbound (gaps are item names and counts).</summary>
    public static bool LooksLikeExchange(string? prompt) => prompt != null && DeliveryQuestion()?.Fits(prompt) == true;

    public static QuestionShape? Match(RelicStage stage, string? prompt)
    {
        if (prompt == null || DeliveryQuestion() is not { } shape) return null;
        // API 15 delegates noun macros to its internal NounProcessor. Render like SelectYesno.Text.
        // https://dalamud.dev/api/Dalamud.Plugin.Services/Interfaces/ISeStringEvaluator/
        var bound = RelicExchange.BindDelivery(shape, stage, (reward, amount, cost, count) =>
            GenericHelpers.GetText(Services.SeStrings.EvaluateFromAddon(11195, [reward, amount, cost, count],
                Services.Data.Language)));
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
