using System;
using System.Collections.Generic;

namespace Provenance.Modules.Deliveries.Logic;

/// <summary>One selected client's title, weekly use and achievement completion from the game.</summary>
internal readonly record struct DeliveryTitleSample(uint Id, int Required, int Used, bool Complete, int Minimum = 0, bool AwaitingCredit = false, bool ReplyOnly = false);
internal readonly record struct DeliveryTitleResult(uint Id, uint Current, uint Max);

/// <summary>Coordinates the game's single shared achievement progress slot. Only the server gives a lifetime count.</summary>
internal sealed class DeliveryTitleProgress
{
    private const int AttemptsPerTitle = 2;
    private const int RequestTimeoutMs = 3000;
    private const int RequestIntervalMs = 350;
    private const int PassTimeoutMs = 45000;
    private const int CreditWindowMs = 20000;
    // Let the server credit the hand-in: read immediately, then after a total of 3, 8 and 15 seconds.
    private static readonly int[] CreditRetryGapsMs = [3000, 5000, 7000];

    private sealed class Check(int used, int required)
    {
        public int Used = used;
        public readonly int Required = required;
        public int? Count;
        public int Minimum;
        public int Revision;
        public int Attempts;
        public long RetryAt;
        public long? CreditUntil;
        public long Seen;
    }

    private sealed record Request(uint Id, int Revision, long Until, DeliveryTitleResult? Previous);
    private readonly Dictionary<uint, Check> checks = new();
    private ulong character;
    private long resetWeek;
    private long frame;
    private long nextRequest;
    private long? passUntil;
    private Request? pending;

    public bool Reading { get; private set; }
    public uint? PendingId => pending?.Id;
    public int? Count(uint id) => checks.TryGetValue(id, out var check) && check.Seen == frame ? check.Count : null;

    public void RetryUnavailable()
    {
        foreach (var check in checks.Values)
        {
            if (check.Count != null) continue;
            check.Attempts = 0;
            check.CreditUntil = null;
        }
        passUntil = null;
        Reading = true;
    }

    /// <summary>A newly issued native request cleared the old result, even if its next reply has identical values.</summary>
    public void SawRequestStart()
    {
        if (pending is { Previous: not null }) pending = pending with { Previous = null };
    }

    /// <summary>Returns the next id to request, if any. Time is monotonic milliseconds.</summary>
    public uint? Poll(ulong owner, long week, long now, IReadOnlyList<DeliveryTitleSample> selected,
        DeliveryTitleResult? result = null, bool requestInFlight = false, bool playerViewing = false, bool requestsBlocked = false,
        Func<uint, bool>? tryRequest = null)
    {
        if (owner != character || week != resetWeek || owner == 0)
        {
            character = owner;
            resetWeek = week;
            checks.Clear();
            pending = null;
            nextRequest = 0;
            passUntil = null;
        }
        ++frame;
        foreach (var sample in selected)
        {
            if (!checks.TryGetValue(sample.Id, out var check) || check.Seen != frame - 1)
            {
                checks[sample.Id] = check = new Check(sample.Used, sample.Required);
                passUntil = null;
            }
            check.Seen = frame;
            Observe(check, sample);
            if (check.Revision != 0 && check.Count == null) check.CreditUntil ??= now + CreditWindowMs;
        }
        passUntil ??= now + PassTimeoutMs;
        ReadReply(now, result, requestInFlight, playerViewing);

        uint? next = null;
        Check? candidate = null;
        Reading = pending != null;
        if (owner != 0 && now < passUntil)
        {
            foreach (var sample in selected)
            {
                if (sample.ReplyOnly) continue;
                var check = checks[sample.Id];
                var limit = check.Revision == 0 ? AttemptsPerTitle : CreditRetryGapsMs.Length + 1;
                if (check.Count != null || check.Attempts >= limit || now >= check.CreditUntil) continue;
                Reading = true;
                if (now < check.RetryAt) continue;
                // Refresh a client with a newly acknowledged hand-in before scanning the other titles.
                if (candidate == null || check.Revision > candidate.Revision ||
                    (check.Revision == candidate.Revision && check.Attempts < candidate.Attempts))
                {
                    next = sample.Id;
                    candidate = check;
                }
            }
        }
        if (pending != null || next == null || candidate == null || playerViewing || requestsBlocked || now < nextRequest) return null;
        // Join the queue while another reader is in flight. Only the actual send costs an attempt.
        if (tryRequest != null ? !tryRequest(next.Value) : requestInFlight) return null;
        ++candidate.Attempts;
        if (candidate.Revision != 0 && candidate.Attempts <= CreditRetryGapsMs.Length)
            candidate.RetryAt = now + CreditRetryGapsMs[candidate.Attempts - 1];
        pending = new Request(next.Value, candidate.Revision, now + RequestTimeoutMs, result?.Id == next ? result : null);
        nextRequest = now + RequestIntervalMs;
        return next;
    }

    private void ReadReply(long now, DeliveryTitleResult? result, bool requestInFlight, bool playerViewing)
    {
        if (pending is not { } request) return;
        if (!checks.TryGetValue(request.Id, out var check) || check.Seen != frame ||
            check.Count.HasValue || playerViewing || now >= request.Until || now >= passUntil || now >= check.CreditUntil)
            pending = null;
        else if (result is { } reply && reply.Id == request.Id && reply != request.Previous)
        {
            if (request.Revision == check.Revision && reply.Max == check.Required && reply.Current >= check.Minimum)
                check.Count = (int)Math.Min(reply.Current, reply.Max);
            pending = null;
        }
        else if (requestInFlight || (result.HasValue && result.Value.Id != request.Id))
            SawRequestStart();
    }

    public int? ForHandIn(ulong owner, long week, DeliveryTitleSample sample)
    {
        if (owner == 0 || owner != character || week != resetWeek ||
            !checks.TryGetValue(sample.Id, out var check) || check.Seen != frame) return null;
        Observe(check, sample);
        return check.Count;
    }

    public void Confirm(ulong owner, long week, uint id, int usedBefore, int usedNow)
    {
        if (owner == 0 || owner != character || week != resetWeek || usedNow <= usedBefore ||
            !checks.TryGetValue(id, out var check) || check.Seen != frame || usedNow <= check.Used || check.Count == check.Required) return;
        Changed(check, usedNow);
    }

    private void Observe(Check check, DeliveryTitleSample sample)
    {
        if (sample.Used != check.Used && check.Count != sample.Required) Changed(check, sample.Used);
        check.Used = sample.Used;
        if (sample.Minimum > check.Minimum)
        {
            if (sample.AwaitingCredit && check.Count.GetValueOrDefault(-1) < sample.Minimum) Changed(check, sample.Used);
            else if (check.Count < sample.Minimum)
            {
                check.Count = null;
                check.Attempts = 0;
                check.RetryAt = 0;
                passUntil = null;
            }
            check.Minimum = sample.Minimum;
        }
        if (sample.Complete) check.Count = sample.Required;
    }

    // The weekly counter confirms a hand-in, but does not tell how many collectables the achievement credited.
    // Reject a late result showing the pre-hand-in total. The next one must come from the server.
    private void Changed(Check check, int used)
    {
        if (check.Count is { } count) check.Minimum = Math.Max(check.Minimum, Math.Min(check.Required, count + Math.Max(0, used - check.Used)));
        check.Count = null;
        check.Used = used;
        ++check.Revision;
        check.Attempts = 0;
        check.RetryAt = 0;
        check.CreditUntil = null;
        passUntil = null;
        Reading = true;
    }
}
