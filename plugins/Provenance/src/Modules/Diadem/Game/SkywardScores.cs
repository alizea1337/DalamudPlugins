using System;
using System.Collections.Generic;
using Provenance.Core.Game;
using Provenance.Modules.Diadem.Logic;
using static Provenance.Core.Logic.Text.Loc;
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
    private long shownUntil, nextRequest, levelsAt, previewBy;
    private enum Block { Waiting, Scene, Window, Achievements, Data }
    private Block block;

    public string Problem => block switch
    {
        Block.Achievements => L("The Achievements window blocked the score check. Close it and try again."),
        Block.Scene => L("The game was busy with a scene and couldn't check the skyward score."),
        Block.Window => L("The game window wasn't ready for the skyward score check."),
        Block.Data => SkywardTiers.Unreadable,
        _ => L("The game didn't return a skyward score in time."),
    };

    public Reading? For(uint job) => rows[job];
    public void Show() => shownUntil = Environment.TickCount64 + 1000;

    // A run always takes its own fresh sample. A preview already in flight cannot satisfy it.
    public void Request(uint job, bool retry = false)
    {
        wanted = job;
        Release();
        block = Block.Waiting;
        if (retry) nextRequest = Environment.TickCount64 + 2000;
        rows[job] = new(GameState.JobLevel(job), null);
        if (!retry) AchievementWatch.Retry();
    }

    private void Release() { pending = null; previewBy = 0; AchievementWatch.ReleaseProgress(this); }

    public void Cancel() { wanted = 0; Release(); }

    public void Observe(ulong owner, IReadOnlyDictionary<uint, SkywardTiers>? tiers, bool preview,
        IReadOnlyCollection<uint> ticked)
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
        if (owner == 0 || !DiademWindows.Ready) { block = Block.Window; Release(); return; }
        if (tiers == null) { block = Block.Data; Release(); return; }
        var visible = now < shownUntil;
        if (visible && now >= levelsAt)
        {
            for (uint job = 8; job <= 18; job++) rows[job] = new(GameState.JobLevel(job), rows[job]?.Score);
            levelsAt = now + 2000;
        }
        if (wanted == 0 && (!visible || !preview || ticked.Count == 0)) { Release(); return; }
        if (pending != null && now >= pending.Until) { Release(); return; }
        if (Interact.IsOpen("Achievement")) { block = Block.Achievements; Release(); return; }
        if (Scene.Busy) { block = Block.Scene; return; }
        if (pending == null && now < nextRequest) return;
        var next = pending?.Job ?? wanted;
        if (next == 0)
        {
            nextRequest = now + 2500;
            next = SkywardPlan.Preview(ticked, job => tiers.ContainsKey(job) ? rows[job]?.Level ?? 0 : 0, refresh, now);
            if (next == 0) { Release(); return; }
            if (previewBy == 0) previewBy = now + 5000;
            if (now >= previewBy) { refresh[next] = now + 60000; Release(); return; }
        }
        if (!tiers.TryGetValue(next, out var tier)) { block = Block.Data; Release(); return; }
        var game = Achievement.StaticAddressPointers.pInstance;
        if (game == null || !game->IsLoaded()) { block = Block.Window; AchievementWatch.Need(); return; }
        block = Block.Waiting;
        var state = game->ProgressRequestState;
        SkywardReply? reply = state == Achievement.AchievementState.Loaded
            ? new(game->ProgressAchievementId, game->ProgressCurrent, game->ProgressMax) : null;
        if (pending is { } sent)
        {
            if (state == Achievement.AchievementState.Requested) sent.Read.RequestStarted();
            else if (reply is { } result && sent.Read.Accept(owner, result, now) is { } score) Record(sent.Job, score, now);
            return;
        }
        if (Achievement.MemberFunctionPointers.IsComplete != null && game->IsComplete((int)tier.AchievementId))
        {
            Record(next, tier.Third, now);
            return;
        }
        if (Achievement.MemberFunctionPointers.RequestAchievementProgress == null) { block = Block.Data; return; }
        if (!AchievementWatch.RequestProgress(this, tier.AchievementId, now)) { nextRequest = now + 100; return; }
        var check = new SkywardRead(owner, tier, reply);
        pending = new(next, check, now + (wanted == 0 ? 1500 : 4000));
        refresh[next] = now + 60000;
        if (wanted != 0) nextRequest = now + 500;
        check.RequestStarted(game->ProgressRequestState == Achievement.AchievementState.Loaded ? now : null);
    }

    private void Record(uint job, int score, long now)
    {
        rows[job] = new(GameState.JobLevel(job), score);
        DebugLog.Write("skyward", $"{job} {score}");
        refresh[job] = now + 60000;
        Release();
        if (job == wanted) wanted = 0;
    }
}
