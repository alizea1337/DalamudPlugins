using System.Globalization;
using System.Text.Json;

namespace MitReminder.Logic;

internal sealed record Display(bool Frame = true, bool ButtonTime = false, bool Popup = false,
    int LeadMs = 2000, float X = 0.5f, float Y = 0.35f, bool UseAct = false);

internal sealed record Choice(Guid ProfileId, string Slot, bool FakeMelee);
internal sealed record Saved(Guid Id, Plan Plan);

internal sealed class Profiles
{
    private sealed record Archive(int Version, List<Saved> Profiles, Dictionary<string, Choice> Last, Display Display);
    private readonly string path;
    private readonly string portPath;
    private readonly Dictionary<Guid, int> numbers = [];
    private Archive state = new(1, [], [], new Display());

    public Profiles(string directory)
    {
        path = Path.Combine(directory, "plans-v1.json");
        portPath = Path.Combine(directory, "websocket-port.txt");
        ActPort = ReadActPort();
        try
        {
            if (File.Exists(path))
                Load(Read(path));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            ReadOnly = true;
        }
    }

    public bool ReadOnly { get; private set; }
    public string DisplayName(Guid? id, string name) =>
        id is { } key && numbers.TryGetValue(key, out int number) ? $"{number} · {name}" : name;
    public Display Display => state.Display;
    public int ActPort { get; private set; }
    public Choice? Last(string fight) => state.Last.GetValueOrDefault(fight);
    public IEnumerable<Saved> For(string fight) => state.Profiles.Where(p => p.Plan.Fight == fight);
    public Plan Copy(Guid id) => Clone(Get(id).Plan);

    private void Load(Archive archive)
    {
        state = archive;
        numbers.Clear();
        // Prefix the entire duty when names collide, so an imported name cannot mimic a numbered entry.
        foreach (var group in state.Profiles.GroupBy(p => p.Plan.Fight))
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (group.All(p => names.Add(p.Plan.Profile.Trim())))
                continue;
            int number = 0;
            foreach (var entry in group)
                numbers[entry.Id] = ++number;
        }
    }

    public bool NameTaken(string fight, string name) =>
        state.Profiles.Exists(p => p.Plan.Fight == fight &&
            p.Plan.Profile.Trim().Equals(name, StringComparison.OrdinalIgnoreCase));

    public Saved Create(string fight, string name)
    {
        name = name.Trim();
        if (NameTaken(fight, name))
            throw new InvalidDataException("This profile name is already in use for this fight.");
        var plan = EncounterData.For(fight).Template() with { Profile = name };
        return Get(Add(plan));
    }

    public Guid Add(Plan plan)
    {
        var entry = new Saved(Guid.NewGuid(), Clone(plan));
        Commit(state with { Profiles = [.. state.Profiles, entry] });
        return entry.Id;
    }

    public void Replace(Guid id, Plan plan)
    {
        if (Get(id).Plan.Fight != plan.Fight)
            throw new InvalidDataException("A profile belongs to one duty.");
        var replacement = new Saved(id, Clone(plan));
        Commit(state with { Profiles = state.Profiles.Select(p => p.Id == id ? replacement : p).ToList() });
    }

    public void Delete(Guid id)
    {
        var fight = Get(id).Plan.Fight;
        var next = state with { Profiles = state.Profiles.Where(p => p.Id != id).ToList(), Last = new(state.Last) };
        if (Last(fight)?.ProfileId == id)
            next.Last.Remove(fight);
        Commit(next);
    }

    public void Remember(string fight, Guid id, string slot, bool fakeMelee)
    {
        if (Get(id).Plan.Fight != fight || !Visit.Slots.Contains(slot))
            throw new InvalidDataException("Check the selected duty, profile and position.");
        var choice = new Choice(id, slot, fakeMelee && slot is "M1" or "M2");
        if (choice != Last(fight))
            Commit(state with { Last = new(state.Last) { [fight] = choice } });
    }

    public void SetDisplay(Display display)
    {
        if (display != Display)
            Commit(state with { Display = display });
    }

    // Keep plans-v1 readable by older versions, which reject unknown display fields.
    private int ReadActPort()
    {
        try
        {
            using var input = File.OpenRead(portPath);
            long length = input.Length;
            if (length is < 1 or > 5)
                return 0;
            Span<byte> bytes = stackalloc byte[(int)length];
            input.ReadExactly(bytes);
            return !bytes.ContainsAnyExceptInRange((byte)'0', (byte)'9') &&
                int.TryParse(bytes, NumberStyles.None, CultureInfo.InvariantCulture, out int port) &&
                OverlaySocket.ValidPort(port) ? port : 0;
        }
        catch (FileNotFoundException) { return OverlaySocket.DefaultPort; }
        catch (DirectoryNotFoundException) { return OverlaySocket.DefaultPort; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    public void SetActPort(int port)
    {
        if (ReadOnly || !OverlaySocket.ValidPort(port))
            throw new InvalidDataException("Check the saved file and enter a port from 1 to 65535.");
        if (port == ActPort)
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(portPath)!);
        var temp = portPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, port.ToString(CultureInfo.InvariantCulture));
            File.Move(temp, portPath, overwrite: true);
            ActPort = port;
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    private Saved Get(Guid id) => state.Profiles.Find(p => p.Id == id)
        ?? throw new InvalidDataException("Choose a saved profile.");

    private static Plan Clone(Plan plan) => Exchange.Read(Exchange.Write(plan));

    private static Archive Read(string file)
    {
        using var input = File.OpenRead(file);
        if (input.Length > 16 * 1024 * 1024)
            throw new InvalidDataException("Saved profiles exceed 16 MiB.");
        try
        {
            var bytes = new byte[input.Length];
            input.ReadExactly(bytes);
            var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = Exchange.Options.MaxDepth });
            while (reader.Read())
                if (reader.TokenType == JsonTokenType.Null)
                    throw new InvalidDataException("Missing data in the profile file.");
            var result = JsonSerializer.Deserialize<Archive>(bytes, Exchange.Options);
            if (result is not { Version: 1, Display: { X: >= 0 and <= 1, Y: >= 0 and <= 1,
                    LeadMs: >= 0 and <= ReminderQueue.MaxLeadMs } })
                throw new InvalidDataException("Invalid profile file or display settings.");
            var seen = new HashSet<Guid>();
            foreach (var item in result.Profiles)
            {
                if (item.Id == Guid.Empty || !seen.Add(item.Id))
                    throw new InvalidDataException("Invalid saved profile ID.");
                Exchange.Write(item.Plan);
            }
            foreach (var (fight, choice) in result.Last)
                if (!Visit.Slots.Contains(choice.Slot) ||
                    !result.Profiles.Exists(p => p.Id == choice.ProfileId && p.Plan.Fight == fight))
                    throw new InvalidDataException("Invalid saved position.");
            return result;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Could not read the profile file.", ex);
        }
    }

    public void RestoreBackup()
    {
        if (ReadOnly)
            Commit(Read(path + ".bak"), restoring: true);
    }

    private void Commit(Archive next, bool restoring = false)
    {
        if (ReadOnly && !restoring)
            throw new InvalidDataException("Profiles are read-only. Check the saved file or restore the backup.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, next, Exchange.Options);
                file.Flush(true);
            }
            var verified = Read(temp);
            if (File.Exists(path))
                File.Replace(temp, path, restoring ? temp + ".damaged" : path + ".bak");
            else
                File.Move(temp, path);
            Load(verified);
            ReadOnly = false;
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
}
