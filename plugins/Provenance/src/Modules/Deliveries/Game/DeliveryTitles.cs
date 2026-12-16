using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Provenance.Core.Game;
using Provenance.Modules.Deliveries.Data;
using Provenance.Modules.Deliveries.Logic;

namespace Provenance.Modules.Deliveries.Game;

/// <summary>Reads title progress for the achievement goal. The game has one shared progress slot for every achievement.</summary>
internal sealed unsafe class DeliveryTitles(Configuration config)
{
    private readonly DeliveryTitleProgress progress = new();
    private readonly List<(uint ClientId, DeliveryTitleSample Sample)> readable = new();
    private readonly List<DeliveryTitleSample> selected = new();
    private readonly Dictionary<uint, DeliveryTitleRecord> live = new();
    private readonly DeliveryTitleObservations observations = new();
    private ulong character;
    private bool tracking;
    private long nextPoll;

    public bool Reading { get { lock (progress) return progress.Reading; } }

    /// <summary>A snapshot, safe to read while drawing. Game pointers are only used by the framework observer and run.</summary>
    public int? Count(DeliveryClient client)
    {
        lock (progress)
        {
            if (!tracking || client.TitleGoal is not { } title || progress.Count(title.Id) is not { } count) return null;
            return count >= (config.Deliveries.TitleHistory.For(character, client.Id)?.Count ?? 0) ? count : null;
        }
    }

    public (DeliveryTitleRecord? Live, DeliveryTitleRecord? Saved) ReadingFor(DeliveryClient client)
    {
        lock (progress) return (live.GetValueOrDefault(client.Id), config.Deliveries.TitleHistory.For(character, client.Id));
    }

    /// <summary>Rearm unknown clients for a new run or round. The framework observer sends any requests.</summary>
    public void RetryUnavailable()
    {
        lock (progress)
        {
            progress.RetryUnavailable();
            AchievementWatch.Retry();
            nextPoll = 0;
        }
    }

    public void Observe(DeliveryData? data, bool runActive)
    {
        var settings = config.Deliveries;
        var current = CurrentCharacter();
        var owner = current.GetValueOrDefault();
        var track = settings.Goal == DeliveryGoal.Achievements;
        var activity = new DeliveryTitleActivity(track, runActive);
        var now = Environment.TickCount64;
        var unavailable = owner == 0 || data == null || BetweenAreas() || Services.Objects.LocalPlayer == null;
        lock (progress)
        {
            if (observations.ObserveAvailability(current, !unavailable))
            {
                AchievementWatch.ReleaseProgress(this);
                character = owner;
                nextPoll = 0;
                live.Clear();
                progress.Poll(0, 0, now, Array.Empty<DeliveryTitleSample>());
            }
            if (track && !tracking) RetryUnavailable();
            tracking = track;
        }
        if (unavailable || data == null || now < nextPoll) return;
        nextPoll = now + (Reading ? 100 : 500);
        var achievement = Achievement.StaticAddressPointers.pInstance;
        var completedLoaded = achievement != null && achievement->IsLoaded() && Achievement.MemberFunctionPointers.IsComplete != null;
        var manager = SatisfactionSupplyManager.StaticAddressPointers.pInstance;
        var week = Deliveries.WeekNumber;
        observations.Bind(owner, week);
        readable.Clear();
        selected.Clear();
        foreach (var client in data.Clients)
        {
            if (!TrySample(client, achievement, manager, out var sample) || !Deliveries.QuestDone(client.UnlockQuest)) continue;
            readable.Add((client.Id, sample));
            var known = settings.TitleHistory.For(owner, client.Id)?.Count;
            observations.ObserveUse(client.Id, sample.Used, known, sample.Required, now, activity.MayRequest);
            if (activity.Select(sample, settings.LeftOut.Contains(client.Id), observations.RefreshDue(client.Id, now), progress.PendingId) is { } next)
                selected.Add(next with { Minimum = Math.Max(known ?? 0, observations.Minimum(client.Id)) });
        }

        var viewing = Interact.IsOpen("Achievement");
        var busy = selected.Count != 0 && Scene.Busy;
        // The completed achievements come through the core's one request (it checks the scene, the window and the state).
        if (activity.MayRequest && selected.Count != 0) AchievementWatch.Need();

        DeliveryTitleResult? result = achievement != null && achievement->ProgressRequestState == Achievement.AchievementState.Loaded
            ? new(achievement->ProgressAchievementId, achievement->ProgressCurrent, achievement->ProgressMax) : null;
        var occupied = achievement != null && achievement->ProgressRequestState == Achievement.AchievementState.Requested;
        var blocked = !activity.MayRequest || busy || achievement == null || !achievement->IsLoaded() || Achievement.MemberFunctionPointers.IsComplete == null ||
                      Achievement.MemberFunctionPointers.RequestAchievementProgress == null;
        bool changed = false;
        lock (progress)
        {
            var viewed = observations.Viewed(result, viewing);
            var hadPending = progress.PendingId != null;
            var waiting = false;
            bool TryRequest(uint id)
            {
                // Poll can consume one reply and ask for the next title in the same frame.
                if (hadPending) AchievementWatch.ReleaseProgress(this);
                waiting = !AchievementWatch.RequestProgress(this, id, now);
                return !waiting;
            }
            var request = progress.Poll(owner, week, now, selected, result, occupied, viewing, blocked, TryRequest);
            if (!waiting && progress.PendingId == null) AchievementWatch.ReleaseProgress(this);
            if (request != null && achievement != null && achievement->ProgressRequestState != Achievement.AchievementState.Loaded)
                progress.SawRequestStart();
            live.Clear();
            foreach (var (clientId, sample) in readable)
            {
                bool? complete = completedLoaded ? sample.Complete : null;
                int? count = complete == true ? sample.Required : completedLoaded ? progress.Count(sample.Id) : null;
                var previous = settings.TitleHistory.For(owner, clientId);
                var minimum = Math.Max(previous?.Count ?? 0, observations.Minimum(clientId));
                if (complete != true && DeliveryTitleObservations.ViewedCount(viewed, sample.Id, sample.Required, minimum) is { } viewedCount)
                    count = viewedCount;
                if (count < minimum) count = null;
                if (count.HasValue || complete.HasValue)
                {
                    live[clientId] = new(count, complete);
                    changed |= settings.TitleHistory.Remember(owner, clientId, count, complete);
                    if (count is { } confirmed) observations.Accept(clientId, confirmed);
                }
            }
        }
        if (changed) config.Save();
    }

    /// <summary>Verify the same character and week's usage immediately before spending an allowance.</summary>
    public int? CountBeforeHandIn(DeliveryClient client)
    {
        if (!Services.Framework.IsInFrameworkUpdateThread) return null;
        var owner = CurrentCharacter().GetValueOrDefault();
        if (owner == 0 || BetweenAreas() || Services.Objects.LocalPlayer == null) return null;
        var achievement = Achievement.StaticAddressPointers.pInstance;
        if (achievement == null || !achievement->IsLoaded() || Achievement.MemberFunctionPointers.IsComplete == null ||
            !TrySample(client, achievement, SatisfactionSupplyManager.StaticAddressPointers.pInstance, out var sample)) return null;
        lock (progress)
        {
            var known = config.Deliveries.TitleHistory.For(owner, client.Id)?.Count ?? 0;
            return progress.ForHandIn(owner, Deliveries.WeekNumber,
                sample with { Minimum = Math.Max(known, observations.Minimum(client.Id)) });
        }
    }

    public void ConfirmedHandIn(DeliveryClient client, int usedBefore, int usedNow)
    {
        if (!Services.Framework.IsInFrameworkUpdateThread || client.TitleGoal is not { } title) return;
        var owner = CurrentCharacter().GetValueOrDefault();
        if (owner == 0) return;
        if (usedNow <= usedBefore) return;
        lock (progress)
        {
            if (character != owner) return;
            var week = Deliveries.WeekNumber;
            var now = Environment.TickCount64;
            var known = config.Deliveries.TitleHistory.For(owner, client.Id)?.Count;
            observations.Bind(owner, week);
            observations.ObserveUse(client.Id, usedBefore, known, title.Required, now, mayRequest: true);
            observations.ObserveUse(client.Id, usedNow, known, title.Required, now, mayRequest: true);
            progress.Confirm(owner, week, title.Id, usedBefore, usedNow);
            live.Remove(client.Id);
            AchievementWatch.Retry();
            nextPoll = 0;
        }
    }

    private static bool TrySample(DeliveryClient client, Achievement* achievement, SatisfactionSupplyManager* manager, out DeliveryTitleSample sample)
    {
        sample = default;
        if (client.TitleGoal is not { } title || manager == null || client.Id == 0 ||
            client.Id > manager->SatisfactionRanks.Length || client.Id > manager->UsedAllowances.Length) return false;
        var index = (int)client.Id - 1;
        if (manager->SatisfactionRanks[index] == 0 || manager->UsedAllowances[index] > client.PerWeek) return false;
        var done = achievement != null && achievement->IsLoaded() && Achievement.MemberFunctionPointers.IsComplete != null && achievement->IsComplete((int)title.Id);
        sample = new DeliveryTitleSample(title.Id, title.Required, manager->UsedAllowances[index], done);
        return true;
    }

    // Zero confirms logout. A missing player state during zone travel cannot identify a change of owner.
    private static ulong? CurrentCharacter()
    {
        if (!Services.ClientState.IsLoggedIn || Services.Condition[ConditionFlag.LoggingOut]) return 0;
        return Services.PlayerState.IsLoaded && Services.PlayerState.ContentId is > 0 and var id ? id : null;
    }

    private static bool BetweenAreas() => Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.BetweenAreas51];
}
