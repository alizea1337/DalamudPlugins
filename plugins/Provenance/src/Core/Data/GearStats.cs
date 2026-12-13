// Stat maths adapted from GatherBuddy Reborn's Vulcan (GatherBuddy/Crafting/GearsetStatsReader.cs),
// Copyright the GatherBuddy Reborn contributors, Apache License 2.0. See NOTICE.md.
using System;
using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Character;

namespace Provenance.Core.Data;

/// <summary>Sums crafting or gathering stats over a set of gear pieces, materia included, capped like the game does.</summary>
internal static class GearStats
{

    /// <summary>BaseParam ids for [primary, secondary, points].</summary>
    public static uint[] Params(Discipline d) => d == Discipline.Hand ? new uint[] { 70, 71, 11 } : new uint[] { 72, 73, 10 };

    public static int[] Sum(Discipline discipline, ReadOnlySpan<GearCopy> pieces)
    {
        var ids = Params(discipline);
        var total = new int[3];
        var items = Services.Data.GetExcelSheet<Item>();
        var materiaSheet = Services.Data.GetExcelSheet<Materia>();
        foreach (var piece in pieces)
        {
            if (piece.ItemId == 0 || items.GetRowOrDefault(piece.ItemId) is not { } item) continue;
            var baseStats = BaseStats(item, ids, piece.Hq);
            var meld = new int[3];

            for (var m = 0; m < piece.Materia.Length && m < piece.Grades.Length; m++)
            {
                if (piece.Materia[m] == 0 || materiaSheet.GetRowOrDefault(piece.Materia[m]) is not { } materia) continue;
                var grade = piece.Grades[m];
                if (grade < materia.Value.Count) Add(meld, ids, materia.BaseParam.RowId, materia.Value[grade]);
            }

            for (var s = 0; s < 3; s++)
            {
                var room = MeldRoom(item, ids[s], s, baseStats[s], discipline);
                total[s] += baseStats[s] + Math.Min(meld[s], room ?? meld[s]);
            }
        }
        return total;
    }

    private static void Add(int[] stats, uint[] ids, uint param, int value)
    {
        if (value == 0) return;
        var i = Array.IndexOf(ids, param);
        if (i >= 0) stats[i] += value;
    }

    private static int[] BaseStats(Item item, uint[] ids, bool hq)
    {
        var stats = new int[3];
        for (var i = 0; i < item.BaseParam.Count; i++)
            Add(stats, ids, item.BaseParam[i].RowId, item.BaseParamValue[i]);
        if (hq)
            for (var i = 0; i < item.BaseParamSpecial.Count; i++)
                Add(stats, ids, item.BaseParamSpecial[i].RowId, item.BaseParamValueSpecial[i]);
        return stats;
    }

    /// <summary>All six crafting and gathering stats use a 100% role modifier. The slot modifier is in thousandths.</summary>
    private static int? MeldRoom(Item item, uint param, int stat, int baseValue, Discipline discipline)
    {
        if (item.LevelItem.ValueNullable is not { } level || Services.Data.GetExcelSheet<BaseParam>().GetRowOrDefault(param) is not { } row)
            return null;
        int levelStat = (discipline, stat) switch
        {
            (Discipline.Hand, 0) => level.Craftsmanship, (Discipline.Hand, 1) => level.Control, (Discipline.Hand, 2) => level.CP,
            (Discipline.Land, 0) => level.Gathering, (Discipline.Land, 1) => level.Perception, _ => level.GP,
        };
        int? modifier = item.EquipSlotCategory.RowId switch
        {
            1 => row.OneHandWeaponPercent, 2 => row.OffHandPercent, 3 => row.HeadPercent, 4 => row.ChestPercent,
            5 => row.HandsPercent, 6 => row.WaistPercent, 7 => row.LegsPercent, 8 => row.FeetPercent,
            9 => row.EarringPercent, 10 => row.NecklacePercent, 11 => row.BraceletPercent, 12 => row.RingPercent,
            13 => row.TwoHandWeaponPercent, 14 => row.UnderArmorPercent, 15 => row.ChestHeadPercent,
            16 => row.ChestHeadLegsFeetPercent, 18 => row.LegsFeetPercent, 19 => row.HeadChestHandsLegsFeetPercent,
            20 => row.ChestLegsGlovesPercent, 21 => row.ChestLegsFeetPercent, _ => null,
        };
        if (modifier == null) return null;
        return Math.Max(0, (levelStat * modifier.Value + 500) / 1000 - baseValue);
    }

    /// <summary>Copies a checked piece for the advisor. A missing or ambiguous meldable item needs another character check.</summary>
    public static (List<MeldPiece> Pieces, bool Complete) ReadMelds(Discipline discipline, GearCopy[] gear)
    {
        var ids = Params(discipline);
        var pieces = new List<MeldPiece>();
        var complete = true;
        var items = Services.Data.GetExcelSheet<Item>();
        var materia = Services.Data.GetExcelSheet<Materia>();
        foreach (var piece in gear)
        {
            // Even a tool with no slots supplies stats to the totals that the player would rely on.
            if (piece.Location < 0 || items.GetRowOrDefault(piece.ItemId) is not { } item) { complete = false; continue; }
            if (item.MateriaSlotCount == 0) continue;
            var baseStats = BaseStats(item, ids, piece.Hq);
            var room = default(MeldStats);
            var current = new List<uint>();
            var valid = true;
            for (var stat = 0; stat < 3; stat++)
            {
                var value = MeldRoom(item, ids[stat], stat, baseStats[stat], discipline);
                if (value == null) valid = false;
                room = room.With(stat, value ?? 0);
            }
            for (var slot = 0; slot < piece.Materia.Length; slot++)
            {
                if (piece.Materia[slot] == 0) continue;
                if (current.Count != slot || materia.GetRowOrDefault(piece.Materia[slot]) is not { } row ||
                    slot >= piece.Grades.Length || piece.Grades[slot] >= row.Item.Count || row.Item[piece.Grades[slot]].RowId == 0)
                { valid = false; break; }
                current.Add(row.Item[piece.Grades[slot]].RowId);
            }
            var meldPiece = new MeldPiece(piece.Slot, piece.ItemId, piece.Location, piece.Hq, (int)item.LevelItem.RowId,
                item.MateriaSlotCount, item.IsAdvancedMeldingPermitted, room, current.ToArray(), piece.Copies);
            if (valid && current.Count <= meldPiece.Slots) pieces.Add(meldPiece);
            else complete = false;
        }
        return (pieces, complete);
    }

    public static List<MeldMateria> MateriaFor(Discipline discipline)
    {
        var ids = Params(discipline);
        var grades = Services.Data.GetExcelSheet<MateriaGrade>();
        var list = new List<MeldMateria>();
        foreach (var row in Services.Data.GetExcelSheet<Materia>())
        {
            var stat = Array.IndexOf(ids, row.BaseParam.RowId);
            if (stat < 0) continue;
            for (var grade = 0; grade < row.Item.Count && grade < row.Value.Count; grade++)
                if (row.Value[grade] > 0 && row.Item[grade].RowId != 0 && row.Item[grade].ValueNullable is { } item &&
                    grades.GetRowOrDefault((uint)grade) is { } rules)
                    list.Add(new(item.RowId, stat, row.Value[grade], (int)item.LevelItem.RowId,
                        rules.OvermeldHQPercent.ToArray(), rules.OvermeldNQPercent.ToArray(), rules.ReturnRate));
        }
        return list;
    }
}
