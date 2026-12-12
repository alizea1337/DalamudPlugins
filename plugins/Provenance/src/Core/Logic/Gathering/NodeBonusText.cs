using System.Collections.Generic;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Gathering;

/// <summary>
/// One row of the game's GatheringPointBonus sheet: a stat (Condition 14 Gathering, 15 Perception, 19 max GP) at
/// <paramref name="From"/> (and <paramref name="To"/> for the scaled "~" types) gives <paramref name="Low"/> (up to
/// <paramref name="High"/>) of a bonus type (14, 17 yield; 18, 19 integrity; 22, 23 boon chance; 4 high-level item chance).
/// </summary>
public readonly record struct NodeBonusRow(int Condition, uint From, uint To, int Type, int Low, int High);

/// <summary>Turns a node's bonus rows into short lines the plan can show.</summary>
public static class NodeBonusText
{
    public static IReadOnlyList<string> Lines(IEnumerable<NodeBonusRow> rows)
        => rows.Select(Line).Where(l => l.Text != null).Distinct().OrderBy(l => l.Order).ThenBy(l => l.Threshold).Select(l => l.Text!).ToList();

    private static (string? Text, int Order, uint Threshold) Line(NodeBonusRow r)
    {
        var stat = r.Condition switch { 14 => L("Gathering stat"), 15 => L("Perception stat"), 19 => L("max GP"), _ => null };
        var order = r.Type switch { 14 or 17 => 0, 18 or 19 => 1, 22 or 23 => 2, 4 => 3, _ => -1 };
        if (stat == null || order < 0 || r.Low <= 0) return (null, 0, 0);
        var percent = order >= 2;
        var scaled = r.Type is 17 or 19 or 23 && r.High > r.Low && r.To > r.From;
        var unit = percent ? "%" : "";
        var v = scaled ? $"+{r.Low}{unit} to +{r.High}{unit}" : $"+{r.Low}{unit}";
        var effect = order switch
        {
            0 => L($"{v} yield"),
            1 => L($"{v} integrity"),
            2 => L($"{v} boon chance"),
            _ => L($"{v} chance of higher-level items"),
        };
        var when = scaled ? L($"as {stat} rises from {r.From:N0} to {r.To:N0}") : L($"at {stat} {r.From:N0} or more");
        return ($"{effect} {when}", order, r.From);
    }
}
