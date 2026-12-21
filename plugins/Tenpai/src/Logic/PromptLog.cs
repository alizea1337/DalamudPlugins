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
