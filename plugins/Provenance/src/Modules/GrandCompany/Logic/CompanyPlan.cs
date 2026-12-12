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

public enum CompanyStep { HandIn, Prepare, Done, Short, Changed }

public sealed record CompanyDecision(CompanyStep Step, IReadOnlyList<CompanyRequest> Requests);

/// <summary>One visit's selection. Check it against the live officer list before deciding what to hand over.</summary>
public sealed class CompanyPlan
{
    private readonly CompanyDay original;
    public DateTimeOffset Reset => original.Reset;
    public IReadOnlyList<CompanyRequest> Requests { get; }

    public CompanyPlan(CompanyDay day, bool supply, bool provisioning)
    {
        original = day;
        Requests = day.Requests.Where(r => supply && ClassJobs.IsCrafter(r.JobId)
                                         || provisioning && ClassJobs.IsGatherer(r.JobId)).ToArray();
    }

    public CompanyDecision Next(CompanyDay live, Func<uint, int> inBags, bool prepared)
    {
        if (live.Company != original.Company || live.Reset != original.Reset)
            return new(CompanyStep.Changed, []);

        var pending = new List<CompanyRequest>();
        foreach (var expected in Requests)
        {
            var request = live.Requests.FirstOrDefault(r => r.JobId == expected.JobId);
            if (request == null) continue; // Already handed in, including by the player.
            if (request.ItemId != expected.ItemId || request.Quantity != expected.Quantity)
                return new(CompanyStep.Changed, []);
            pending.Add(request);
        }

        if (pending.Count == 0) return new(CompanyStep.Done, []);
        var ready = pending.FirstOrDefault(r => inBags(r.ItemId) >= r.Quantity);
        if (ready != null) return new(CompanyStep.HandIn, [ready]);
        return new(prepared ? CompanyStep.Short : CompanyStep.Prepare, pending);
    }
}
