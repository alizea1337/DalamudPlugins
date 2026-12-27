namespace MitReminder.Logic;

// Owned by one background worker. Open at EOF on every new file, error or pull.
internal sealed class ActTail(string folder, EncounterData data, Action<ActEntry> publish) : IDisposable
{
    private const int MaxLine = 8192;
    private readonly byte[] buffer = new byte[65536];
    private readonly HashSet<uint> starts = data.Phases.SelectMany(p => p.Anchors).Select(a => a.ActionId).ToHashSet();
    private readonly HashSet<uint> effects = data.Hits
        .Where(h => h.DataId != 0 && h.Branch == null && (!h.Uncertain || h.SyncEffect))
        .SelectMany(h => (h.Variants ?? []).Append(h.ActionId)).ToHashSet();
    private FileStream? stream;
    private long nextCheck;
    private int partial;
    private bool skipping;
    private ActEntry? previous;

    public bool Poll(long now)
    {
        if (now >= nextCheck)
        {
            nextCheck = now + 2000;
            var file = Latest();
            if (stream?.Name != file)
            {
                Close();
                if (file != null)
                {
                    stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                        1, FileOptions.SequentialScan);
                    stream.Seek(0, SeekOrigin.End);
                }
            }
        }
        if (stream == null)
            return false;
        long pending = stream.Length - stream.Position;
        if (pending is < 0 or > 524288)
        {
            Reset();
            stream.Seek(0, SeekOrigin.End);
        }
        else if (pending > 0)
        {
            int read = stream.Read(buffer, partial, (int)Math.Min(buffer.Length - partial, pending));
            Consume(partial + read);
        }
        return true;
    }

    private string? Latest()
    {
        FileInfo? latest = null;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("Network_*.log"))
        {
            // FFXIV_ACT_Plugin uses Network_<date> or Network_<number>_<date>.
            var key = file.Name.AsSpan(8, file.Name.Length - 12);
            int separator = key.IndexOf('_');
            if (separator == 0 || key.Length - separator - 1 != 8 ||
                key[(separator + 1)..].ContainsAnyExceptInRange('0', '9') ||
                separator > 0 && key[..separator].ContainsAnyExceptInRange('0', '9') ||
                file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                continue;
            if (latest == null || file.LastWriteTimeUtc > latest.LastWriteTimeUtc)
                latest = file;
        }
        return latest?.FullName;
    }

    private void Consume(int length)
    {
        var rest = buffer.AsSpan(0, length);
        int newline;
        while ((newline = rest.IndexOf((byte)'\n')) >= 0)
        {
            if (!skipping && newline <= MaxLine && ActEntry.Parse(rest[..newline]) is { } entry &&
                entry != previous && (entry.DurationMs > 0 ? starts : effects).Contains(entry.ActionId))
            {
                publish(entry);
                previous = entry;
            }
            skipping = false;
            rest = rest[(newline + 1)..];
        }
        skipping |= rest.Length > MaxLine;
        partial = skipping ? 0 : rest.Length;
        if (partial > 0)
            rest.CopyTo(buffer);
        buffer.AsSpan(partial, length - partial).Clear();
    }

    private void Reset()
    {
        Array.Clear(buffer);
        partial = 0;
        skipping = false;
        previous = null;
    }

    public void Close()
    {
        stream?.Dispose();
        stream = null;
        Reset();
    }

    public void Dispose() => Close();
}
