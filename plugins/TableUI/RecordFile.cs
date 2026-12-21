using TableUI.Logic;

namespace TableUI;

/// <summary>
/// The statistics file in the plugin's config folder: one line per finished match, appended and never pruned. Each
/// character sees and clears only its own lines. A null path keeps the records in memory only.
/// </summary>
internal sealed class RecordFile<T> where T : class, IRecord
{
    private readonly string? path;
    private readonly Action<string> warn;
    private readonly List<T> all = [];
    private readonly object gate = new();
    private (ulong Character, int Revision) cached = (0, -1);
    private T[] mine = [];
    private int revision;

    public RecordFile(string? path, Action<string> warn)
    {
        this.path = path;
        this.warn = warn;
        if (path == null || !File.Exists(path)) return;
        try
        {
            foreach (var line in File.ReadLines(path))
                if (Records.Parse<T>(line) is { } record) all.Add(record);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { warn($"could not read the statistics ({e.GetType().Name})"); }
    }

    /// <summary>The logged-in character's content id, set on the framework thread; 0 while logged out.</summary>
    public ulong Character { get; set; }

    /// <summary>This character's matches, oldest first.</summary>
    public IReadOnlyList<T> Mine
    {
        get
        {
            lock (gate)
            {
                if (cached != (Character, revision))
                {
                    cached = (Character, revision);
                    mine = Character == 0 ? [] : all.Where(r => r.Character == Character).OrderBy(r => r.At).ToArray();
                }
                return mine;
            }
        }
    }

    /// <summary>Changes whenever a match is added or cleared, so a page can keep its sums until then.</summary>
    public int Revision { get { lock (gate) return revision; } }

    public void Add(T record)
    {
        lock (gate)
        {
            all.Add(record);
            revision++;
            if (path == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.AppendAllText(path, Records.Line(record) + "\n");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { warn($"could not save a match ({e.GetType().Name})"); }
        }
    }

    /// <summary>Deletes this character's lines from the file; every other line stays as it was.</summary>
    public void ClearMine()
    {
        lock (gate)
        {
            var character = Character;
            if (character == 0) return;
            all.RemoveAll(r => r.Character == character);
            revision++;
            if (path == null || !File.Exists(path)) return;
            try
            {
                var temp = path + ".tmp";
                File.WriteAllLines(temp, Records.Without<T>(File.ReadAllLines(path), character));
                File.Move(temp, path, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { warn($"could not clear the statistics ({e.GetType().Name})"); }
        }
    }
}
