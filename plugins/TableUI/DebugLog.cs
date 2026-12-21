using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using TableUI.Logic;

namespace TableUI;

/// <summary>
/// The debug log for bug reports: one file per session under the config folder's logs/ ("session-…"), lines
/// "21:05:09.120 [area] text" with "[!]" before a problem. Writers only queue a line; a timer writes the queue out,
/// so the framework thread never waits on the disk. A session file that grows past <see cref="MaxFileBytes"/> goes on
/// in a new one; files older than a week and all but the last <see cref="KeptFiles"/> sessions are cleared out.
/// Like the report, it carries no character, world, retainer or opponent names: ids, numbers and states only.
/// </summary>
internal sealed class DebugLog : IDisposable
{
    private const long MaxFileBytes = 2 * 1024 * 1024;
    private const int KeptFiles = 20;
    private readonly ConcurrentQueue<string> pending = new();
    private readonly object gate = new();
    private readonly Timer timer;
    private readonly IPluginLog log;
    private string? current;
    private long written;

    public string Folder { get; }
    /// <summary>The newest session file from before this one (a restart, a crash, a full file): the report carries its end too.</summary>
    public string? Previous { get; private set; }

    public DebugLog(IDalamudPluginInterface plugin, IPluginLog log)
    {
        this.log = log;
        Folder = Path.Combine(plugin.ConfigDirectory.FullName, "logs");
        try
        {
            Directory.CreateDirectory(Folder);
            foreach (var f in Directory.GetFiles(Folder, "*.log"))
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-7)) TryDelete(f);
            var sessions = Directory.GetFiles(Folder, "session-*.log").Order(StringComparer.Ordinal).ToList();
            foreach (var f in sessions.Take(Math.Max(0, sessions.Count - (KeptFiles - 1)))) TryDelete(f);
            Previous = sessions.LastOrDefault(File.Exists);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A log that can't be prepared mustn't stop anything; writing tries again.
        }
        timer = new Timer(_ => FlushQuietly(), null, 500, 500);
    }

    /// <summary>A log for one area ("table", "saucer"): Dalamud's log and this file both get each line.</summary>
    public Journal For(string area) => new(log, this, area);

    public void Write(string area, bool problem, string text) => pending.Enqueue(LogText.Line(DateTime.Now, area, problem, text));

    /// <summary>Writes out what is queued (the timer does it twice a second; the report first, so it has the newest lines).</summary>
    public void Flush()
    {
        lock (gate)
        {
            if (pending.IsEmpty) return;
            var text = new StringBuilder();
            while (pending.TryDequeue(out var line)) text.Append(line).Append('\n');
            try
            {
                if (current == null || written >= MaxFileBytes)
                {
                    if (current != null) Previous = current;
                    current = Path.Combine(Folder, $"session-{DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff", CultureInfo.InvariantCulture)}.log");
                    written = 0;
                    Directory.CreateDirectory(Folder);
                }
                var bytes = Encoding.UTF8.GetBytes(text.ToString());
                using (var file = new FileStream(current, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                    file.Write(bytes);
                written += bytes.Length;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A log that can't be written mustn't stop anything.
            }
        }
    }

    /// <summary>The end of the log, oldest first: up to <paramref name="budget"/> bytes of this session, the rest from the one before.</summary>
    public List<(string Name, string Text)> Tails(int budget)
    {
        Flush();
        var result = new List<(string, string)>();
        lock (gate)
        {
            foreach (var file in new[] { current, Previous })
            {
                if (file == null || budget <= 0 || !File.Exists(file)) continue;
                try
                {
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    long start = Math.Max(0, stream.Length - budget);
                    stream.Position = start;
                    var bytes = new byte[stream.Length - start];
                    stream.ReadExactly(bytes);
                    budget -= bytes.Length;
                    var name = Path.GetFileNameWithoutExtension(file) + (start > 0 ? " (its end)" : "");
                    result.Insert(0, (name, LogText.Tail(bytes, wholeFile: start == 0)));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    result.Insert(0, (Path.GetFileNameWithoutExtension(file), $"(couldn't be read: {e.GetType().Name})"));
                }
            }
        }
        return result;
    }

    /// <summary>The timer's flush: nothing may escape a thread-pool thread (it would end the game).</summary>
    private void FlushQuietly()
    {
        try { Flush(); }
        catch
        {
            // A log that can't be written mustn't stop anything.
        }
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        timer.Dispose();
        Flush();
    }
}

/// <summary>
/// One area's log: the same calls as Dalamud's log, each line also into the debug log (warnings and errors marked
/// "[!]"). Only for texts that name no one: templates with ids, numbers, states and the game's fixed labels.
/// </summary>
internal sealed class Journal(IPluginLog log, DebugLog file, string area)
{
    public void Debug(string template, params object[] values)
    {
        log.Debug(template, values);
        file.Write(area, false, LogText.Render(template, values));
    }

    public void Information(string template, params object[] values)
    {
        log.Information(template, values);
        file.Write(area, false, LogText.Render(template, values));
    }

    public void Warning(string template, params object[] values)
    {
        log.Warning(template, values);
        file.Write(area, true, LogText.Render(template, values));
    }

    public void Error(string template, params object[] values)
    {
        log.Error(template, values);
        file.Write(area, true, LogText.Render(template, values));
    }
}
