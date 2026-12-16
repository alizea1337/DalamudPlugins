using System;
using System.Collections.Generic;
using Provenance.Core.Game;
using Provenance.Modules.Diadem.Logic;
using Achievement = FFXIVClientStructs.FFXIV.Client.Game.UI.Achievement;

namespace Provenance.Modules.Diadem.Game;

/// <summary>
/// ClientStructs has an HwdScore agent id, but no typed totals in HWDManager. Use the server's tier III
/// achievement progress, treating completion as a lower bound. Never infer a score from a reward.
/// </summary>
internal sealed unsafe class SkywardScores
{
    internal sealed record Reading(int Level, int? Score);
    private sealed record Pending(uint Job, SkywardRead Read, long Until);
    private readonly Reading?[] rows = new Reading?[19];
    private readonly long[] refresh = new long[19];
    private Pending? pending;
    private uint wanted;
    private ulong character;
    private long shownUntil, nextRequest, levelsAt;

    public Reading? For(uint job) => rows[job];
    public void Show() => shownUntil = Environment.TickCount64 + 1000;

    // A run always takes its own fresh sample. A preview already in flight cannot satisfy it.
    public void Request(uint job)
    {
        wanted = job;
        Release();
        rows[job] = new(GameState.JobLevel(job), null);
        AchievementWatch.Retry();
    }

    private void Release() { pending = null; AchievementWatch.Progress.Release(this); }

    public void Cancel() { wanted = 0; Release(); }

    public void Observe(ulong owner, IReadOnlyDictionary<uint, SkywardTiers>? tiers, bool preview)
    {
        if (owner != character)
        {
            character = owner;
            Array.Clear(rows);
            Array.Clear(refresh);
            levelsAt = 0;
            Release();
            if (!Services.ClientState.IsLoggedIn) wanted = 0;
        }
        var now = Environment.TickCount64;
        if (owner == 0 || !DiademWindows.Ready || tiers == null) return;
        var visible = now < shownUntil;
        if (visible && now >= levelsAt)
        {
            for (uint job = 8; job <= 18; job++) rows[job] = new(GameState.JobLevel(job), rows[job]?.Score);
            levelsAt = now + 2000;
        }
        if (wanted == 0 && (!visible || !preview)) { Release(); return; }
        if (pending != null && now >= pending.Until) Release();
        if (Interact.IsOpen("Achievement")) { Release(); return; }
        var game = Achievement.StaticAddressPointers.pInstance;
        if (game == null || !game->IsLoaded()) { AchievementWatch.Need(); return; }
        var state = game->ProgressRequestState;
        SkywardReply? reply = state == Achievement.AchievementState.Loaded
            ? new(game->ProgressAchievementId, game->ProgressCurrent, game->ProgressMax) : null;
        if (pending is { } sent)
        {
            if (reply is { } result && sent.Read.Accept(owner, result) is { } score) Record(sent.Job, score, now);
            return;
        }
        if (now < nextRequest || Scene.Busy || state == Achievement.AchievementState.Requested) return;
        var next = wanted;
        if (next == 0)
            for (uint job = 8; job <= 18; job++)
                if (now >= refresh[job] && tiers.ContainsKey(job)) { next = job; break; }
        if (next == 0 || !tiers.TryGetValue(next, out var tier)) return;
        if (Achievement.MemberFunctionPointers.IsComplete != null && game->IsComplete((int)tier.AchievementId))
        {
            Record(next, tier.Third, now);
            return;
        }
        if (Achievement.MemberFunctionPointers.RequestAchievementProgress == null || !AchievementWatch.Progress.Available(this, now)) return;
        // The game has one progress slot, also used by the Achievements window and the delivery title tracker.
        // https://github.com/aers/FFXIVClientStructs/blob/main/FFXIVClientStructs/FFXIV/Client/Game/UI/Achievement.cs
        var check = new SkywardRead(owner, tier, reply);
        pending = new(next, check, now + 4000);
        refresh[next] = now + 60000;
        nextRequest = now + 500;
        AchievementWatch.Progress.Sent(this, now);
        game->RequestAchievementProgress(tier.AchievementId);
        if (game->ProgressRequestState != Achievement.AchievementState.Loaded) check.RequestStarted();
    }

    private void Record(uint job, int score, long now)
    {
        rows[job] = new(GameState.JobLevel(job), score);
        refresh[job] = now + 60000;
        Release();
        if (job == wanted) wanted = 0;
    }
}
