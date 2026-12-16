using System;
using System.Collections.Generic;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>Why a journal leve is left alone.</summary>
public enum LeftReason { OtherClass, NotDelivery, Unsupported, OtherBand, LargeScaleOff, TooHigh }

internal readonly record struct LeftLeve(JournalLeve Leve, LeftReason Reason);

/// <summary>
/// Which leves already in the journal a run takes over: only those of the class the run works on (owner, 2026-12-15).
/// The rest stay as they are and are listed with the reason.
/// </summary>
internal static class LeveAdoption
{
    public static (List<JournalLeve> Adopted, List<LeftLeve> Left) Sort(IEnumerable<JournalLeve> journal, uint runJob)
        => Sort(journal, runJob, _ => true);

    /// <param name="isDelivery">Whether a leve is a delivery leve (a crafting class's or Fisher's); any other is left alone as such.</param>
    public static (List<JournalLeve> Adopted, List<LeftLeve> Left) Sort(IEnumerable<JournalLeve> journal, uint runJob, Func<uint, bool> isDelivery)
    {
        var adopted = new List<JournalLeve>();
        var left = new List<LeftLeve>();
        foreach (var leve in journal)
        {
            if (!isDelivery(leve.Id)) left.Add(new LeftLeve(leve, LeftReason.NotDelivery));
            else if (leve.Job == runJob) adopted.Add(leve);
            else left.Add(new LeftLeve(leve, LeftReason.OtherClass));
        }
        return (adopted, left);
    }
}
