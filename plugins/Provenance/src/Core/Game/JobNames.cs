using Provenance.Core.Logic.Character;

namespace Provenance.Core.Game;

/// <summary>Job names as the game has them in its language, capitalised for display ("Carpenter", "Gladiator").</summary>
internal static class JobNames
{
    public static string Of(uint classJob) => ClassJobs.DisplayName(
        Services.Data.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>().GetRowOrDefault(classJob)?.Name.ExtractText(), classJob);
}
