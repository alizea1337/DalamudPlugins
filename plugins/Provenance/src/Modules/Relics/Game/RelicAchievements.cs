using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Modules.Relics.Logic;
using Achievement = FFXIVClientStructs.FFXIV.Client.Game.UI.Achievement;
using Sheet = Lumina.Excel.Sheets.Achievement;

namespace Provenance.Modules.Relics.Game;

internal sealed record RewardRow(ToolAchievement Goal, string Name, uint Item, ToolProgress Progress);

/// <summary>One bounded pass while the read-only list is open. The client shares one progress slot
/// with other activities and the Achievements window. No requests while that window is open.</summary>
internal sealed unsafe class RelicAchievements
{
    internal bool Showing;
    internal volatile RewardRow[] Rows = [];
    private readonly Dictionary<uint, AchievementCounter> counters = [];
    private readonly Dictionary<uint, bool> claimed = [];
    private readonly AchievementRequests requests = new();
    private long next, loadUntil;

    internal void Observe(ulong character, bool onPage, long now)
    {
        var tracking = character != 0 && onPage && Showing;
        if (requests.ResetFor(character, tracking))
        {
            AchievementWatch.ReleaseProgress(this);
            counters.Clear();
            claimed.Clear();
            Rows = [];
            next = now;
            loadUntil = now + 45000;
        }
        if (!tracking || now < next) return;
        next = now + 250;
        var game = Achievement.StaticAddressPointers.pInstance;
        if (QuestSteps.Loading || game == null || !game->IsLoaded() || !AchievementWatch.Readable)
        {
            requests.Pause(now);
            AchievementWatch.ReleaseProgress(this);
            if (!QuestSteps.Loading && now < loadUntil) AchievementWatch.Need();
            Rows = [];
            return;
        }

        var viewing = Interact.IsOpen("Achievement");
        var paused = viewing || GameState.InDuty || GameState.Occupied || Scene.Busy;
        if (paused)
        {
            requests.Pause(now);
            AchievementWatch.ReleaseProgress(this);
        }
        else if (requests.Pending is > 0 and var pending)
        {
            if (game->ProgressRequestState == Achievement.AchievementState.Loaded && game->ProgressAchievementId == pending
                && game->ProgressMax > 0 && game->ProgressCurrent <= game->ProgressMax)
            {
                counters[pending] = new(pending, game->ProgressCurrent, game->ProgressMax);
                requests.Received();
            }
            if (!requests.Waiting(now)) AchievementWatch.ReleaseProgress(this);
        }

        var sheet = Services.Data.GetExcelSheet<Sheet>();
        var rows = new List<RewardRow>();
        var visible = viewing ? ClaimLabels() : null;
        bool Done(uint id) => game->IsComplete((int)id);
        foreach (var goal in ToolAchievement.All)
        {
            if (sheet.GetRowOrDefault(goal.Id) is not { } entry || entry.Item.ValueNullable is not { } item
                || RelicRows.Job(item.ClassJobCategory.RowId) != goal.Job) continue;
            var name = entry.Name.ExtractText();
            if (visible?.TryGetValue(name, out var state) == true && Done(goal.Id)) claimed[goal.Id] = state;
            var score = counters.GetValueOrDefault(goal.Id);
            var progress = goal.Read(Done, score, claimed.TryGetValue(goal.Id, out var claim) ? claim : null);
            rows.Add(new(goal, name, item.RowId, progress));
        }
        Rows = rows.ToArray();
        if (!paused && rows.FirstOrDefault(r => !r.Progress.Complete && r.Progress.Current == null
                && requests.CanRequest(r.Goal.Id, now)) is { } target && AchievementWatch.RequestProgress(this, target.Goal.Id, now))
        {
            requests.Sent(target.Goal.Id, now);
            next = now + 500;
        }
    }

    // Achievement.uld, detail rows in the two tree lists. A tool leaving the bags says nothing about
    // whether it was claimed. Accept only the game's explicit, localised labels on the same visible row.
    private static Dictionary<string, bool> ClaimLabels()
    {
        var labels = new Dictionary<string, bool>();
        var addon = Interact.Ready("Achievement");
        if (addon == null) return labels;
        var text = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Addon>();
        var yes = text.GetRow(13961).Text.ExtractText();
        var no = text.GetRow(13960).Text.ExtractText();
        foreach (uint nodeId in new uint[] { 14, 39 })
        {
            var node = addon->GetNodeById(nodeId);
            if (node == null || !node->IsVisible()) continue;
            var tree = node->GetAsAtkComponentTreeList();
            if (tree == null) continue;
            var list = &tree->AtkComponentList;
            if (list->VirtualTable == null || list->VirtualTable->GetItemRenderer == null
                || list->IsUpdatePending || list->ListLength is <= 0 or > 1000) continue;
            for (var i = 0; i < list->ListLength; ++i)
            {
                if (!list->IsItemVisible(i)) continue;
                var row = list->GetItemRenderer(i);
                if (row == null || row->ListItemIndex != i) continue;
                var name = row->GetTextNodeById(8);
                var value = row->GetTextNodeById(16);
                if (name == null || value == null || !name->IsVisible() || !value->IsVisible()) continue;
                var label = value->NodeText.ToString();
                if (label.Length != 0 && (label == yes || label == no))
                    labels[name->NodeText.ToString()] = label == yes;
            }
        }
        return labels;
    }
}
