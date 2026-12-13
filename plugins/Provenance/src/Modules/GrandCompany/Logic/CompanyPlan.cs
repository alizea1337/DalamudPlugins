using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Character;

namespace Provenance.Modules.GrandCompany.Logic;

public sealed record CompanyRequest(uint JobId, uint ItemId, int Quantity, bool Bonus, int Seals, int Experience);

/// <summary>The personnel officer's outstanding requests, valid until the next company allowance.</summary>
public sealed record CompanyDay(byte Company, DateTimeOffset Reset, IReadOnlyList<CompanyRequest> Requests)
{
    internal bool Current(byte company, long serverTime)
        => company == Company && serverTime > 0 && serverTime < Reset.ToUnixTimeSeconds();

    internal CompanyRequest? ExperienceRequest(uint job, byte company, long serverTime)
        => Current(company, serverTime) ? Requests.FirstOrDefault(r => r.JobId == job && r.Experience > 0) : null;
}

internal readonly record struct CompanyLevel(int Level, int Cap, long FullLevel)
{
    public bool Capped => Cap > 0 && Level >= Cap;
}

internal readonly record struct CompanySelection(bool Supply, bool Provisioning, int ExcludedJobs = 0,
    bool BonusOnly = false, bool Levelling = false)
{
    public static int JobBit(uint job) => job is >= 8 and <= 18 ? 1 << (int)(job - 8) : 0;
    public bool IncludesJob(uint job) => (ExcludedJobs & JobBit(job)) == 0 &&
        (Supply && ClassJobs.IsCrafter(job) || Provisioning && ClassJobs.IsGatherer(job));

    public bool AnyJob => ClassJobs.Crafters.Any(IncludesJob) || ClassJobs.Gatherers.Any(IncludesJob);

    public bool Includes(CompanyRequest request, CompanyLevel job) =>
        IncludesJob(request.JobId) && job.Level > 0 && (!BonusOnly || request.Bonus)
        && (!Levelling || !job.Capped && request.Experience > 0);
}

public enum CompanyStep { HandIn, Prepare, Done, Short, Changed }

public sealed record CompanyDecision(CompanyStep Step, IReadOnlyList<CompanyRequest> Requests);

/// <summary>One visit's selection. Check it against the live officer list before deciding what to hand over.</summary>
public sealed class CompanyPlan
{
    private readonly CompanyDay original;
    public DateTimeOffset Reset => original.Reset;
    public IReadOnlyList<CompanyRequest> Requests { get; }

    private readonly CompanySelection selection;
    private readonly Func<uint, CompanyLevel>? levels;

    public CompanyPlan(CompanyDay day, bool supply, bool provisioning)
        : this(day, new CompanySelection(supply, provisioning), null) { }

    internal CompanyPlan(CompanyDay day, CompanySelection selection, Func<uint, CompanyLevel>? levels)
    {
        original = day;
        this.selection = selection;
        this.levels = levels;
        Requests = day.Requests.Where(Selected).ToArray();
    }

    private bool Selected(CompanyRequest request) => levels == null
        ? selection.IncludesJob(request.JobId)
        : selection.Includes(request, levels(request.JobId));

    public CompanyDecision Next(CompanyDay live, Func<uint, int> inBags, bool prepared)
    {
        if (live.Company != original.Company || live.Reset != original.Reset)
            return new(CompanyStep.Changed, []);

        var pending = new List<CompanyRequest>();
        foreach (var expected in Requests)
        {
            var request = live.Requests.FirstOrDefault(r => r.JobId == expected.JobId);
            if (request == null) continue; // Already handed in, including by the player.
            if (request.ItemId != expected.ItemId || request.Quantity != expected.Quantity || request.Bonus != expected.Bonus)
                return new(CompanyStep.Changed, []);
            if (Selected(request)) pending.Add(request); // Preparation can bring a job to its level cap.
        }

        if (pending.Count == 0) return new(CompanyStep.Done, []);
        var ready = pending.FirstOrDefault(r => inBags(r.ItemId) >= r.Quantity);
        if (ready != null) return new(CompanyStep.HandIn, [ready]);
        return new(prepared ? CompanyStep.Short : CompanyStep.Prepare, pending);
    }
}
