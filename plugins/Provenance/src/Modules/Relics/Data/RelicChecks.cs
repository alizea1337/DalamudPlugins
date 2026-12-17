using System.Collections.Generic;
using System.Linq;
using ECommons;
using Lumina.Excel.Sheets;
using Provenance.Core;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Text;
using Provenance.Modules.Relics.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Data;

internal sealed class RelicChecks(CoreContext core) : ISelfCheckPart
{
    public string Feature => "Relics";

    private static QuestionShape? SealQuestion() => LegacyCounter.SealQuestion(
        Services.Data.GetExcelSheet<Addon>().GetRowOrDefault(3290)?.Text.ToMacroString());

    public static QuestionShape? SealConfirmation(RelicPurchase sale) => SealQuestion() is { } shape
        ? new RelicOrder(sale.Item, 1, (uint)sale.Cost).Confirmation([shape],
            (item, count, cost) => GenericHelpers.GetText(Services.SeStrings.EvaluateFromAddon(3290,
                [item, count, cost], Services.Data.Language)))
        : null;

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
        var catalogues = core.Plans.Catalog?.FindPart<RelicCatalogues>() ?? RelicCatalogues.Read();
        foreach (var track in RelicTrack.All)
        {
            var what = $"{track.Series} tool catalogue";
            if (catalogues.For(track.Series) is not { } catalogue)
            {
                yield return CheckItem.Broken(Feature, CheckKind.Data, what,
                    catalogues.Failure(track.Series) ?? L("The tool data couldn’t be read."),
                    L("these tool upgrades are unavailable"));
                continue;
            }
            var stages = catalogue.Lines.Values.SelectMany(line => line.Stages).ToArray();
            var exchanges = stages.Select(s => s.ExchangeProblem).OfType<string>().Distinct().ToArray();
            var prices = stages.Select(s => s.MaterialProblem).OfType<string>().Distinct().ToArray();
            if (exchanges.Length == 0 && prices.Length == 0) yield return CheckItem.Ok(Feature, CheckKind.Data, what);
            foreach (var problem in exchanges)
                yield return CheckItem.Broken(Feature, CheckKind.Data, what, problem, L("this exchange is unavailable"));
            foreach (var problem in prices)
                yield return CheckItem.Broken(Feature, CheckKind.Data, what, problem, L("the material price is unavailable"));
        }

        const string label = "Addon 11194 and 11195 (tool exchange)";
        yield return DeliveryQuestion() != null ? CheckItem.Ok(Feature, CheckKind.Data, label)
            : CheckItem.Broken(Feature, CheckKind.Data, label, "the tool exchange question changed or is missing",
                "Provenance leaves the question open and stops the exchange");

        const string seals = "Addon 3290 (company seal exchange)";
        yield return SealQuestion() != null ? CheckItem.Ok(Feature, CheckKind.Data, seals)
            : CheckItem.Broken(Feature, CheckKind.Data, seals, "the company seal exchange question changed or is missing",
                "Provenance leaves the question open and stops the purchase");
    }
}
