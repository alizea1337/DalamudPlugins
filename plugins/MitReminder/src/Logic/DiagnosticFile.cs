using System.Text;
using System.Threading.Channels;

namespace MitReminder.Logic;

// Disk access happens on a worker. Frame updates never wait for the worker or send it game objects.
internal sealed class DiagnosticFile
{
    internal const int MaxBytes = 512 * 1024;
    private readonly Channel<string> queue = Channel.CreateBounded<string>(
        new BoundedChannelOptions(128) { SingleReader = true, AllowSynchronousContinuations = false });
    private volatile bool failed;

    public bool Failed => failed;
    public int Dropped { get; private set; }
    internal Task Completion { get; }

    public DiagnosticFile(string directory) => Completion = Task.Run(() => WriteAsync(directory));

    public void Append(string line)
    {
        if (!failed && !queue.Writer.TryWrite(line))
            Dropped++;
    }

    public void Stop() => queue.Writer.TryComplete();

    private async Task WriteAsync(string directory)
    {
        try
        {
            string folder = Path.Combine(directory, "logs");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "MitReminder.log");
            string previous = Path.Combine(folder, "MitReminder.previous.log");
            await foreach (var line in queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                string entry = line + Environment.NewLine;
                var file = new FileInfo(path);
                if (file.Exists && file.Length + Encoding.UTF8.GetByteCount(entry) > MaxBytes)
                    File.Move(path, previous, overwrite: true);
                File.AppendAllText(path, entry);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Security.SecurityException)
        {
            failed = true;
            queue.Writer.TryComplete();
        }
    }
}
