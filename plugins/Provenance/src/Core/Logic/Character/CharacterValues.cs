using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Character;

/// <summary>
/// The table of values kept per character: each row ties a live setting (the one the plugin reads) to the property it is
/// kept under per character. Reading, writing, filling and comparing an entry all go through the rows, so a new value is
/// one stored property and one row. In an entry, null means "not kept yet" (an entry saved before that value was kept per
/// character); <see cref="Fill"/> takes the live value for it then. Sets are copied both ways, so no two entries share one.
/// </summary>
public sealed class CharacterValues<TLive, TKept> where TKept : new()
{
    private sealed record Row(Action<TLive, TKept> Keep, Action<TKept, TLive> Restore, Func<TKept, bool> Missing, Func<TKept, TKept, bool> Same);

    private readonly List<Row> rows = new();

    /// <summary>A plain value (a number, a choice); null in an entry: not kept yet.</summary>
    public CharacterValues<TLive, TKept> Value<V>(Func<TLive, V> live, Action<TLive, V> toLive, Func<TKept, V?> kept, Action<TKept, V?> toKept)
        where V : struct
    {
        rows.Add(new Row(
            (l, k) => toKept(k, live(l)),
            (k, l) => { if (kept(k) is { } v) toLive(l, v); },
            k => kept(k) == null,
            (a, b) => Nullable.Equals(kept(a), kept(b))));
        return this;
    }

    /// <summary>A choice where none (null) is a choice too, so it is always kept and never filled.</summary>
    public CharacterValues<TLive, TKept> Optional<V>(Func<TLive, V?> live, Action<TLive, V?> toLive, Func<TKept, V?> kept, Action<TKept, V?> toKept)
        where V : struct
    {
        rows.Add(new Row(
            (l, k) => toKept(k, live(l)),
            (k, l) => toLive(l, kept(k)),
            _ => false,
            (a, b) => Nullable.Equals(kept(a), kept(b))));
        return this;
    }

    /// <summary>A set, copied both ways; null in an entry: not kept yet.</summary>
    public CharacterValues<TLive, TKept> Set<E>(Func<TLive, HashSet<E>> live, Action<TLive, HashSet<E>> toLive, Func<TKept, HashSet<E>?> kept, Action<TKept, HashSet<E>?> toKept)
    {
        rows.Add(new Row(
            (l, k) => toKept(k, new HashSet<E>(live(l))),
            (k, l) => { if (kept(k) is { } v) toLive(l, new HashSet<E>(v)); },
            k => kept(k) == null,
            (a, b) => kept(a) is { } x && kept(b) is { } y ? x.SetEquals(y) : kept(a) == null && kept(b) == null));
        return this;
    }

    /// <summary>A fresh entry with every live value.</summary>
    public TKept Read(TLive live)
    {
        var kept = new TKept();
        foreach (var row in rows) row.Keep(live, kept);
        return kept;
    }

    /// <summary>An entry's values into the live settings; values it doesn't keep yet leave the live ones as they are.</summary>
    public void Write(TKept kept, TLive live)
    {
        foreach (var row in rows) row.Restore(kept, live);
    }

    /// <summary>Values an entry doesn't keep yet are filled with the live ones (on load, before any login switches them).</summary>
    public void Fill(TKept kept, TLive live)
    {
        foreach (var row in rows.Where(r => r.Missing(kept))) row.Keep(live, kept);
    }

    /// <summary>Every value of the two entries is the same (sets in any order).</summary>
    public bool Same(TKept a, TKept b) => rows.All(r => r.Same(a, b));
}
