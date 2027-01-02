using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Character;

namespace Provenance.Modules.GrandCompany.Logic;

public sealed record CompanyRequest(uint JobId, uint ItemId, int Quantity, bool Bonus, int Seals, int Experience);

/// <summary>The personnel officer's outstanding requests, valid until the next company allowance.</summary>
/// <param name="HeldSeals">The company seals held when the list was saved (null: not known).</param>
public sealed record CompanyDay(byte Company, DateTimeOffset Reset, IReadOnlyList<CompanyRequest> Requests, uint? HeldSeals = null)
{
    /// <summary>
    /// Whether the seals are still what they were when the list was saved. A hand-in made by hand changes them (and so does
    /// earning or spending seals elsewhere): then the saved list may hold a request already done, and the run reads the officer's first.
    /// </summary>
    internal bool SealsUnchanged(uint? held) => HeldSeals is { } saved && held == saved;

    internal bool Current(byte company, long serverTime)
        => company is >= 1 and <= 3 && company == Company && serverTime > 0
            && serverTime >= Reset.ToUnixTimeSeconds() - 86400 && serverTime < Reset.ToUnixTimeSeconds();

    /// <summary>A saved list: the preview, and what a run prepares before its first visit. Hand-ins always check the live officer list.</summary>
    internal static CompanyDay? Recall(IReadOnlyDictionary<ulong, CompanyDay>? visits, ulong character,
        byte company, long serverTime)
    {
        if (character == 0 || visits?.GetValueOrDefault(character) is not { } day
            || !day.Current(company, serverTime) || day.Reset.UtcDateTime.TimeOfDay != TimeSpan.FromHours(20)
            || day.Requests is not { Count: <= CompanyMissionBoard.Slots }) return null;
        var seen = 0;
        foreach (var request in day.Requests)
        {
            if (request is not { JobId: >= 8 and <= 18, ItemId: > 0, Quantity: > 0 and <= byte.MaxValue,
                    Seals: > 0, Experience: >= 0 }) return null;
            var bit = CompanySelection.JobBit(request.JobId);
            if ((seen & bit) != 0) return null;
            seen |= bit;
        }
        return day;
    }

    internal CompanyRequest? ExperienceRequest(uint job, byte company, long serverTime)
        => Current(company, serverTime) ? Requests.FirstOrDefault(r => r.JobId == job && r.Experience > 0) : null;
}

internal readonly record struct CompanyLevel(int Level, int Cap, long FullLevel)
{
    public bool Capped => Cap > 0 && Level >= Cap;
}

internal readonly record struct CompanySelection(bool Supply, bool Provisioning, int ExcludedJobs = 0,
    bool BonusOnly = false, bool Levelling = false, bool PreferNormal = false, bool FitsFirst = false)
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

public sealed record CompanyDecision(CompanyStep Step, IReadOnlyList<CompanyRequest> Requests, bool HighQuality = false);

/// <summary>One visit's selection. Check it against the live officer list before deciding what to hand over.</summary>
public sealed class CompanyPlan
{
    private readonly CompanyDay original;
    public DateTimeOffset Reset => original.Reset;
    public IReadOnlyList<CompanyRequest> Requests { get; }

    internal IReadOnlyList<CompanyRequest> Pending { get; private set; } = [];
    private readonly HashSet<uint> confirmed = new();
    private readonly List<uint> cappedJobs = [];
    internal IReadOnlyList<uint> CappedJobs => cappedJobs;
    internal int Total => Requests.Count - cappedJobs.Count;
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

    internal void Confirm(uint job)
    {
        confirmed.Add(job);
        Pending = Pending.Where(r => r.JobId != job).ToArray();
    }

    /// <summary>A visit can still help if any other request remains or the player has moved a piece into a bag.</summary>
    internal static bool OnlyArmouryLeft(IReadOnlyCollection<CompanyRequest> remaining, IReadOnlySet<uint> inArmoury, Func<uint, int> inBags)
        => remaining.Count != 0 && remaining.All(r => inArmoury.Contains(r.ItemId) && inBags(r.ItemId) < r.Quantity);

    public CompanyDecision Next(CompanyDay live, Func<uint, int> inBags, bool prepared)
        => Next(live, id => new CompanyStock().Add(inBags(id), false), prepared, 0, null);

    internal CompanyDecision Next(CompanyDay live, Func<uint, CompanyStock> stock, bool prepared, int bonus, uint? room)
    {
        if (live.Company != original.Company || live.Reset != original.Reset)
            return new(CompanyStep.Changed, []);

        var pending = new List<CompanyRequest>();
        foreach (var expected in Requests)
        {
            if (confirmed.Contains(expected.JobId) || cappedJobs.Contains(expected.JobId)) continue;
            var request = live.Requests.FirstOrDefault(r => r.JobId == expected.JobId);
            if (request == null) continue; // Already handed in, including by the player.
            if (request.ItemId != expected.ItemId || request.Quantity != expected.Quantity || request.Bonus != expected.Bonus)
                return new(CompanyStep.Changed, []);
            if (levels != null)
            {
                var job = levels(request.JobId);
                if (selection.Levelling && job.Capped) cappedJobs.Add(request.JobId);
                if (!selection.Includes(request, job)) continue;
            }
            pending.Add(request);
        }

        var forecast = CompanyForecast.Build(pending, levels ?? (_ => default), stock, selection, bonus, room);
        Pending = forecast.Select(row => row.Estimate.Request).ToArray();
        if (forecast.Count == 0) return new(CompanyStep.Done, []);
        var next = forecast[0].Estimate;
        if (next.Ready) return new(CompanyStep.HandIn, [next.Request], next.HighQuality);
        return new(prepared ? CompanyStep.Short : CompanyStep.Prepare, pending);
    }
}
