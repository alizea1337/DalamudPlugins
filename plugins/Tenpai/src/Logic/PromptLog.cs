namespace Tenpai.Logic;

/// <summary>Lets each different thing into the log once per prompt, and no more than <paramref name="most"/> of them.</summary>
internal sealed class PromptLog<T>(int most)
{
    private readonly HashSet<T> told = [];
    private long prompt = long.MinValue;

    public bool First(long prompt, T what)
    {
        if (prompt != this.prompt) { this.prompt = prompt; told.Clear(); }
        return told.Count < most && told.Add(what);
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
