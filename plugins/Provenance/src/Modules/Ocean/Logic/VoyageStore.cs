using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Ocean.Logic;

/// <summary>What the Statistics card warns about: the book couldn't be read, or a voyage couldn't be saved.</summary>
public enum VoyageTrouble { None, Unreadable, Unsaved }

/// <summary>
/// One character's voyage book in memory, between the watch and the file. Nothing is written until the file has been
/// read (a book still locked at login must not be taken for an empty one, or a voyage already in it is added again);
/// a voyage waits in <see cref="Pending"/> until it is both new and saved. Reading and saving are tried at most once per
/// <see cref="Spacing"/> seconds and <see cref="Tries"/> times; a new voyage brings a new round of tries. A voyage of a
/// sailing the player cleared isn't added again. Pure: the caller passes the file access and a steady clock.
/// </summary>
/// <param name="load">The book's voyages, or null when it can't be read now.</param>
/// <param name="append">Adds one voyage to the book; false when it can't be written now.</param>
/// <param name="delete">Deletes the book; false when it can't be.</param>
/// <param name="log">A line for the debug log.</param>
public sealed class VoyageStore(Func<IReadOnlyList<VoyageRecord>?> load, Func<VoyageRecord, bool> append, Func<bool> delete,
    Action<string>? log = null)
{
    public const int Tries = 5;
    public const double Spacing = 3;

    private readonly List<VoyageRecord> pending = [];
    private int loadTries, saveTries;
    private double nextTry = double.MinValue;
    private long? cleared;

    /// <summary>The voyages in the book, oldest first; only ever replaced, never changed.</summary>
    public IReadOnlyList<VoyageRecord> Records { get; private set; } = [];
    /// <summary>Voyages not in the book yet.</summary>
    public IReadOnlyList<VoyageRecord> Pending => pending;
    /// <summary>The book has been read (or cleared), so voyages may be written to it.</summary>
    public bool Loaded { get; private set; }

    public VoyageTrouble Trouble
        => !Loaded ? loadTries >= Tries ? VoyageTrouble.Unreadable : VoyageTrouble.None
            : pending.Count > 0 && saveTries >= Tries ? VoyageTrouble.Unsaved : VoyageTrouble.None;

    /// <summary>A finished voyage to keep, unless its sailing is already kept, waiting or cleared.</summary>
    public void Add(VoyageRecord record, double seconds)
    {
        var sailing = VoyageBook.Sailing(record.At);
        if (sailing == cleared)
        {
            log?.Invoke("voyage of a cleared sailing, not added again");
            return;
        }
        if (VoyageBook.Has(Records, record.At) || VoyageBook.Has(pending, record.At))
        {
            log?.Invoke("voyage already recorded for this sailing, not added again");
            return;
        }
        pending.Add(record);
        loadTries = Loaded ? loadTries : 0;
        saveTries = 0;
        nextTry = Math.Min(nextTry, seconds);
    }

    /// <summary>Once a frame: reads the book or saves what waits, when a try is due.</summary>
    public void Tick(double seconds)
    {
        if (seconds < nextTry) return;
        if (!Loaded)
        {
            if (loadTries >= Tries) return;
            if (load() is not { } read)
            {
                loadTries++;
                nextTry = seconds + Spacing;
                log?.Invoke(loadTries >= Tries ? $"[!] couldn't read the voyage records after {Tries} tries" : "couldn't read the voyage records yet, trying again");
                return;
            }
            Loaded = true;
            Records = read;
            var known = pending.RemoveAll(r => VoyageBook.Has(read, r.At));
            if (known > 0) log?.Invoke("voyage already recorded for this sailing, not added again");
        }
        if (pending.Count == 0 || saveTries >= Tries) return;
        while (pending.Count > 0)
        {
            var record = pending[0];
            if (!append(record))
            {
                saveTries++;
                nextTry = seconds + Spacing;
                log?.Invoke(saveTries >= Tries ? $"[!] couldn't save the voyage record after {Tries} tries" : "couldn't save the voyage record yet, trying again");
                return;
            }
            pending.RemoveAt(0);
            Records = [.. Records, record];
            saveTries = 0;
            log?.Invoke("voyage recorded");
        }
    }

    /// <summary>
    /// Deletes the book and what waits. The newest cleared voyage's sailing is remembered, so a voyage still on the
    /// results screen isn't added again. False when the book can't be deleted.
    /// </summary>
    public bool Clear()
    {
        if (!delete()) return false;
        var newest = Records.Concat(pending).Select(r => r.At).DefaultIfEmpty(long.MinValue).Max();
        if (newest != long.MinValue) cleared = VoyageBook.Sailing(newest);
        Records = [];
        pending.Clear();
        Loaded = true;
        loadTries = saveTries = 0;
        log?.Invoke("voyage records cleared");
        return true;
    }
}
