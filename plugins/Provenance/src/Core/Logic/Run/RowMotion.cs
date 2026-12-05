using System;
using System.Collections.Generic;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// The rows of a short list that change while it shows (the compact card's next steps, its log lines): each row
/// eases to its slot, a row that left fades out where it was while drifting up, a new one fades in at its slot.
/// Rows are matched by key, so a step that moves up keeps its row and glides to the new slot.
/// </summary>
public sealed class RowMotion
{
    /// <summary>One row as drawn this frame: its key, its slot as a fraction (eases between slots), its opacity, and whether it left.</summary>
    public sealed class Row(string key, float slot)
    {
        public string Key { get; } = key;
        public float Slot { get; internal set; } = slot;
        public float Target { get; internal set; } = slot;
        public float Alpha { get; internal set; }
        public bool Leaving { get; internal set; }
    }

    private readonly List<Row> rows = new();
    private bool first = true;

    /// <summary>The rows to draw, in no particular order (leaving rows included until they have faded).</summary>
    public IReadOnlyList<Row> Rows => rows;

    /// <summary>Forgets every row (the list belongs to something else now): the next update shows its rows at once.</summary>
    public void Reset()
    {
        rows.Clear();
        first = true;
    }

    /// <summary>
    /// Moves the rows toward <paramref name="keys"/> (in slot order) by <paramref name="dt"/> seconds. With
    /// <paramref name="reduceMotion"/> rows jump to their slots and only fade. The first update after a reset
    /// shows the rows in place without fading in.
    /// </summary>
    /// <param name="drift">How far, in slots, a leaving row drifts up while it fades.</param>
    public void Update(IReadOnlyList<string> keys, float dt, bool reduceMotion, float speed = 14f, float drift = 0.5f)
    {
        var step = 1f - MathF.Exp(-speed * Math.Max(0f, dt));
        foreach (var row in rows) row.Leaving = true;
        for (var i = 0; i < keys.Count; i++)
        {
            // Not yet claimed this update (a key listed twice gets a row of its own).
            var row = rows.Find(r => r.Key == keys[i] && r.Leaving);
            if (row == null)
            {
                row = new Row(keys[i], i) { Alpha = first ? 1f : 0f };
                rows.Add(row);
            }
            row.Leaving = false;
            row.Target = i;
        }
        first = false;
        for (var i = rows.Count - 1; i >= 0; i--)
        {
            var row = rows[i];
            if (row.Leaving)
            {
                row.Alpha += (0f - row.Alpha) * step;
                if (!reduceMotion) row.Slot -= drift * step;
                if (row.Alpha < 0.02f) rows.RemoveAt(i);
                continue;
            }
            row.Alpha += (1f - row.Alpha) * step;
            if (row.Alpha > 0.995f) row.Alpha = 1f;
            row.Slot = reduceMotion ? row.Target : row.Slot + (row.Target - row.Slot) * step;
            if (MathF.Abs(row.Target - row.Slot) < 0.002f) row.Slot = row.Target;
        }
    }
}
