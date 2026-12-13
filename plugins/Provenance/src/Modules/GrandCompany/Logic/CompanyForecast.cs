using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Character;

namespace Provenance.Modules.GrandCompany.Logic;

internal readonly record struct CompanyReward(uint? Seals, long Experience, double? LevelPercent);

internal readonly record struct CompanyEstimate(CompanyRequest Request, CompanyStock Stock, CompanyLevel Job,
    int SealBonus, bool PreferNormal)
{
    public bool Ready => Stock.LargestStack >= Request.Quantity;
    public bool HighQuality => Stock.LargestHighStack >= Request.Quantity &&
        (Stock.LargestNormalStack < Request.Quantity || ClassJobs.IsCrafter(Request.JobId) && !PreferNormal);

    // Price missing items at normal quality. Preparation cannot promise HQ.
    public CompanyReward Expected => Reward(HighQuality);
    public CompanyReward Reward(bool highQuality)
    {
        var seals = CompanyHandover.Payout(Request, highQuality, SealBonus)?.Rounded;
        var exp = Job.Capped ? 0 : (long)Request.Experience * (highQuality && ClassJobs.IsCrafter(Request.JobId) ? 2 : 1);
        return new(seals, exp, !Job.Capped && Job.FullLevel > 0 ? 100d * exp / Job.FullLevel : null);
    }
}

internal readonly record struct CompanyForecast(CompanyEstimate Estimate, long? RoomAfter)
{
    /// <summary>Ready stacks go first. If none fits, the officer's reward check still settles the exact shortfall.</summary>
    public static IReadOnlyList<CompanyForecast> Build(IEnumerable<CompanyRequest> selected,
        Func<uint, CompanyLevel> levels, Func<uint, CompanyStock> stock, CompanySelection selection, int bonus, uint? room)
    {
        var rows = selected.Select(r => new CompanyEstimate(r, stock(r.ItemId), levels(r.JobId), bonus, selection.PreferNormal))
            .OrderByDescending(r => r.Ready).ToList();
        var result = new List<CompanyForecast>(rows.Count);
        long? remaining = room;
        while (rows.Count > 0)
        {
            var index = 0;
            if (selection.FitsFirst && remaining is > 0 && rows[0].Ready)
            {
                var fitting = rows.FindIndex(r => r.Ready && r.Expected.Seals <= remaining);
                if (fitting >= 0) index = fitting;
            }
            var row = rows[index];
            rows.RemoveAt(index);
            remaining -= row.Expected.Seals;
            result.Add(new(row, remaining));
        }
        return result;
    }
}

internal sealed record CompanyPreview(CompanyDay Day, CompanySelection Selection, IReadOnlyList<CompanyForecast> Rows,
    uint? Room, long? Seals, long Experience)
{
    public static CompanyPreview Build(CompanyDay day, Func<uint, CompanyLevel> levels, Func<uint, CompanyStock> stock,
        CompanySelection selection, int bonus, uint? room)
    {
        var selected = day.Requests.Where(r => selection.Includes(r, levels(r.JobId)));
        var rows = CompanyForecast.Build(selected, levels, stock, selection, bonus, room);
        long? seals = 0;
        long experience = 0;
        foreach (var row in rows)
        {
            var reward = row.Estimate.Expected;
            seals += reward.Seals;
            experience += reward.Experience;
        }
        return new(day, selection, rows, room, seals, experience);
    }
}
