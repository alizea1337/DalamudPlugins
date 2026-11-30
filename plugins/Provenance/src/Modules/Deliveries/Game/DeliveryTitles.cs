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
internal sealed unsafe class DeliveryTitles
{
    private readonly DeliveryTitleProgress progress = new();
    private readonly List<DeliveryTitleSample> selected = new();
    private ulong character;
    private bool askedCompletions;
    private long nextPoll;

    public bool Reading { get { lock (progress) return progress.Reading; } }

    /// <summary>A snapshot, safe to read while drawing. Game pointers are only used by the framework observer and run.</summary>
    public int? Count(DeliveryClient client)
    {
        lock (progress) return client.TitleGoal is { } title ? progress.Count(title.Id) : null;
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

    public void Observe(DeliveryData? data, DeliverySettings settings)
    {
        var owner = settings.Goal == DeliveryGoal.Achievements ? CurrentCharacter() : 0;
        var now = Environment.TickCount64;
        if (character != owner)
        {
            character = owner;
            askedCompletions = false;
            nextPoll = 0;
            lock (progress) progress.Poll(0, 0, now, Array.Empty<DeliveryTitleSample>());
        }
        if (owner == 0 || data == null || now < nextPoll || BetweenAreas() || Services.Objects.LocalPlayer == null) return;
        nextPoll = now + (Reading ? 100 : 500);
        var achievement = Achievement.StaticAddressPointers.pInstance;
        var manager = SatisfactionSupplyManager.StaticAddressPointers.pInstance;
        selected.Clear();
        foreach (var client in data.Clients)
        {
            if (settings.LeftOut.Contains(client.Id) || !TrySample(client, achievement, manager, out var sample) ||
                !Deliveries.QuestDone(client.UnlockQuest)) continue;
            selected.Add(sample);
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
        lock (progress) request = progress.Poll(owner, Deliveries.WeekNumber, now, selected, result, occupied, viewing, blocked);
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
        lock (progress) return progress.ForHandIn(owner, Deliveries.WeekNumber, sample);
    }

    public void ConfirmedHandIn(DeliveryClient client, int usedBefore, int usedNow)
    {
        if (!Services.Framework.IsInFrameworkUpdateThread || client.TitleGoal is not { } title) return;
        var owner = CurrentCharacter();
        if (owner == 0) return;
        lock (progress) progress.Confirm(owner, Deliveries.WeekNumber, title.Id, usedBefore, usedNow);
    }

    private static bool TrySample(DeliveryClient client, Achievement* achievement, SatisfactionSupplyManager* manager, out DeliveryTitleSample sample)
    {
        sample = default;
        if (client.TitleGoal is not { } title || manager == null || client.Id == 0 ||
            client.Id > manager->SatisfactionRanks.Length || client.Id > manager->UsedAllowances.Length) return false;
        var index = (int)client.Id - 1;
        if (manager->SatisfactionRanks[index] == 0) return false;
        var done = achievement != null && achievement->IsLoaded() && Achievement.MemberFunctionPointers.IsComplete != null && achievement->IsComplete((int)title.Id);
        sample = new DeliveryTitleSample(title.Id, title.Required, manager->UsedAllowances[index], done);
        return true;
    }

    private static ulong CurrentCharacter() => Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;

    private static bool BetweenAreas() => Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.BetweenAreas51];
}
