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
    private readonly List<DeliveryTitleSample> selected = new();
    private readonly Dictionary<uint, DeliveryTitleRecord> live = new();
    private readonly DeliveryTitleObservations observations = new();
    private bool wasAvailable;
    private ulong character;
    private bool tracking;
    private bool askedCompletions;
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
            askedCompletions = false;
            nextPoll = 0;
        }
    }

    public void Observe(DeliveryData? data)
    {
        var settings = config.Deliveries;
        var owner = CurrentCharacter();
        var track = settings.Goal == DeliveryGoal.Achievements;
        var now = Environment.TickCount64;
        var unavailable = owner == 0 || data == null || BetweenAreas() || Services.Objects.LocalPlayer == null;
        lock (progress)
        {
            if (character != owner || tracking != track || unavailable && wasAvailable)
            {
                if (character != owner) observations.Bind(owner, 0);
                if (unavailable) observations.ForgetSlot();
                character = owner;
                tracking = track;
                askedCompletions = false;
                nextPoll = 0;
                live.Clear();
                progress.Poll(0, 0, now, Array.Empty<DeliveryTitleSample>());
            }
            wasAvailable = !unavailable;
        }
        if (unavailable || data == null || now < nextPoll) return;
        nextPoll = now + (Reading ? 100 : 500);
        var achievement = Achievement.StaticAddressPointers.pInstance;
        var manager = SatisfactionSupplyManager.StaticAddressPointers.pInstance;
        var week = Deliveries.WeekNumber;
        observations.Bind(owner, week);
        selected.Clear();
        foreach (var client in data.Clients)
        {
            if (!TrySample(client, achievement, manager, out var sample)) continue;
            var known = settings.TitleHistory.For(owner, client.Id)?.Count;
            observations.ObserveUse(client.Id, sample.Used, known, sample.Required, now);
            var refresh = observations.RefreshDue(client.Id, now);
            if ((refresh || track && !settings.LeftOut.Contains(client.Id)) && Deliveries.QuestDone(client.UnlockQuest))
                selected.Add(sample with { Minimum = Math.Max(known ?? 0, observations.Minimum(client.Id)), AwaitingCredit = refresh });
        }

        var viewing = Interact.IsOpen("Achievement");
        var busy = selected.Count != 0 && Scene.Busy;
        if (!askedCompletions && selected.Count != 0 && !viewing && !busy && achievement != null &&
            achievement->State == Achievement.AchievementState.Invalid && Achievement.MemberFunctionPointers.RequestCompletedAchievements != null)
        {
            askedCompletions = true;
            achievement->RequestCompletedAchievements();
        }

        DeliveryTitleResult? result = achievement != null && achievement->ProgressRequestState == Achievement.AchievementState.Loaded
            ? new(achievement->ProgressAchievementId, achievement->ProgressCurrent, achievement->ProgressMax) : null;
        var occupied = achievement != null && achievement->ProgressRequestState == Achievement.AchievementState.Requested;
        var blocked = busy || achievement == null || !achievement->IsLoaded() || Achievement.MemberFunctionPointers.IsComplete == null ||
                      Achievement.MemberFunctionPointers.RequestAchievementProgress == null;
        uint? request;
        var completedLoaded = achievement != null && achievement->IsLoaded() && Achievement.MemberFunctionPointers.IsComplete != null;
        bool changed = false;
        lock (progress)
        {
            var viewed = observations.Viewed(result, viewing);
            request = progress.Poll(owner, week, now, selected, result, occupied, viewing, blocked);
            live.Clear();
            foreach (var client in data.Clients)
            {
                if (client.TitleGoal is not { } title) continue;
                bool? complete = completedLoaded ? achievement->IsComplete((int)title.Id) : null;
                int? count = complete == true ? title.Required : completedLoaded ? progress.Count(title.Id) : null;
                var previous = settings.TitleHistory.For(owner, client.Id);
                var minimum = Math.Max(previous?.Count ?? 0, observations.Minimum(client.Id));
                if (complete != true && viewed is { } reply && reply.Id == title.Id && reply.Max == title.Required &&
                    reply.Current >= minimum && reply.Current <= reply.Max) count = (int)reply.Current;
                if (count < minimum) count = null;
                if (count.HasValue || complete.HasValue)
                {
                    live[client.Id] = new(count, complete);
                    changed |= settings.TitleHistory.Remember(owner, client.Id, count, complete);
                    if (count is { } confirmed) observations.Accept(client.Id, confirmed);
                }
            }
        }
        if (changed) config.Save();
        if (request is not { } id || achievement == null) return;
        achievement->RequestAchievementProgress(id);
        if (achievement->ProgressRequestState != Achievement.AchievementState.Loaded)
            lock (progress) progress.SawRequestStart();
    }

    /// <summary>Verify the same character and week's usage immediately before spending an allowance.</summary>
    public int? CountBeforeHandIn(DeliveryClient client)
    {
        if (!Services.Framework.IsInFrameworkUpdateThread) return null;
        var owner = CurrentCharacter();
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
        var owner = CurrentCharacter();
        if (owner == 0) return;
        if (usedNow <= usedBefore) return;
        lock (progress)
        {
            if (character != owner) return;
            var week = Deliveries.WeekNumber;
            var now = Environment.TickCount64;
            var known = config.Deliveries.TitleHistory.For(owner, client.Id)?.Count;
            observations.Bind(owner, week);
            observations.ObserveUse(client.Id, usedBefore, known, title.Required, now);
            observations.ObserveUse(client.Id, usedNow, known, title.Required, now);
            progress.Confirm(owner, week, title.Id, usedBefore, usedNow);
            live.Remove(client.Id);
            askedCompletions = false;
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

    private static ulong CurrentCharacter() => Services.ClientState.IsLoggedIn && !Services.Condition[ConditionFlag.LoggingOut] && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;

    private static bool BetweenAreas() => Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.BetweenAreas51];
}
