using System;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core.Logic.Combat;
using Provenance.Modules.Logbook.Logic;

namespace Provenance.Modules.Logbook.Game;

internal static unsafe class HuntingReader
{
    public static HuntControl Control(IBattleChara player)
    {
        foreach (var status in player.StatusList)
            if (HuntHealth.IsStun(status.StatusId) || LocksActions(status.StatusId)) return HuntHealth.Check(player.CurrentHp, player.IsDead, true);
        return HuntHealth.Check(player.CurrentHp, player.IsDead, false);
    }

    // Sleep, petrification, deep freeze and the like: the Status sheet marks every effect that stops actions.
    private static bool LocksActions(uint id)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Status>().GetRowOrDefault(id) is { LockActions: true };

    public static HuntEnemy Classify(IBattleNpc enemy, HuntingArea area, int rank, uint npc, uint job)
    {
        if (enemy.Address == 0 || Services.Objects.LocalPlayer is not { } player || player.ClassJob.RowId != job)
            return HuntEnemy.Excluded;
        return area.Enemy(enemy.NameId == npc, rank, player.Level, Services.ClientState.TerritoryType,
            enemy.Level, ((Character*)enemy.Address)->FateId != 0);
    }

    /// <summary>Copy just one rank while the character is loaded. Never retain the manager or its spans.</summary>
    public static HuntingSlot? Read(HuntingBook book)
    {
        if (!LogbookCharacter.Ready || book.Slot is < 0 or >= 12) return null;
        var manager = MonsterNoteManager.Instance();
        if (manager == null || manager->RankData.Length != 12) return null;
        Span<(int, int, bool)> slots = stackalloc (int, int, bool)[12];
        Span<byte> counts = stackalloc byte[40];
        for (var i = 0; i < slots.Length; i++)
        {
            ref var data = ref manager->RankData[i];
            if (data.RankData.Length != 10) return null;
            var any = data.Flags != 0;
            for (var row = 0; row < 10; row++)
            {
                var values = data.RankData[row].Counts;
                if (values.Length != 4) return null;
                if (i == book.Slot) values.CopyTo(counts[(row * 4)..]);
                if (data.Index != i && values.ContainsAnyExcept((byte)0)) any = true;
            }
            slots[i] = (data.Index, data.Rank, any);
        }
        ref var selected = ref manager->RankData[book.Slot];
        return book.Snapshot(HuntingBook.Ready(slots), selected.Index, selected.Rank, counts);
    }
}
