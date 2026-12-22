namespace Tenpai.Logic;

/// <summary>Lets things into the log per prompt, and no more than <paramref name="most"/> of them.</summary>
internal sealed class PromptLog<T>(int most)
{
    private readonly List<T> told = [];
    private long prompt = long.MinValue;

    /// <summary>Each different thing once.</summary>
    public bool First(long prompt, T what) => Add(prompt, what, told.Contains);

    /// <summary>Each time it is another than the last one told, an earlier one again included.</summary>
    public bool Changed(long prompt, T what) => Add(prompt, what, same => told.Count > 0 && EqualityComparer<T>.Default.Equals(told[^1], same));

    public bool Told(long prompt) => prompt == this.prompt && told.Count > 0;

    private bool Add(long prompt, T what, Predicate<T> known)
    {
        if (prompt != this.prompt) { this.prompt = prompt; told.Clear(); }
        if (told.Count >= most || known(what)) return false;
        told.Add(what);
        return true;
    }
}

/// <summary>Lets the lines of one match through, <paramref name="most"/> of them: one that keeps finding something new is cut, and says so.</summary>
internal sealed class LineCap(int most)
{
    private int taken;

    public bool Reached => taken >= most;

    public void Start() => taken = 0;

    public string[] Take(string[] lines)
    {
        var fit = lines.Take(most - taken).ToArray();
        if (fit.Length == 0) return [];
        taken += fit.Length;
        return Reached ? [.. fit, $"The game log is cut here: it has reached {most} lines for one match"] : fit;
    }
}
