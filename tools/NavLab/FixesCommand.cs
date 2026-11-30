using System.Globalization;
using System.Text;
using System.Text.Json;
using Provenance.Core.Logic.Nav.Ground;

namespace NavLab;

/// <summary>Merges the reviewed territory files and checks the shipped table against the installed game.</summary>
public sealed class FixesCommand : ICommand
{
    public string Name => "fixes";
    public string Help => "fixes build | fixes check [all|TERRITORY] [--source FOLDER] [--out FILE]\n"
        + "Build merges tools/NavLab/fixes/<territory>.json into Resources/nav-fixes.json without game files.\n"
        + "Check compares the merged file with its sources and checks the entries on the installed zone maps.";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length == 0 || args[0] is not ("build" or "check")) throw new BenchException(Help);
        var build = args[0] == "build";
        string? source = null, output = null;
        uint? territory = null;
        var firstOption = 1;
        if (!build && args.Length > 1 && !args[1].StartsWith("--", StringComparison.Ordinal))
        {
            firstOption++;
            if (args[1] != "all") territory = Territory(args[1]);
        }
        for (var i = firstOption; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length) throw new BenchException(Help);
            switch (args[i])
            {
                case "--source": source = args[i + 1]; break;
                case "--out": output = args[i + 1]; break;
                default: throw new BenchException(Help);
            }
        }
        if (source == null || output == null)
        {
            var resources = GroundBench.Resources();
            source ??= Path.GetFullPath(Path.Combine(resources, "../../../tools/NavLab/fixes"));
            output ??= Path.Combine(resources, "nav-fixes.json");
        }
        try
        {
            var zones = ReadZones(source);
            var bytes = Merge(zones);
            var table = NavFixTable.Read(Encoding.UTF8.GetString(bytes));
            if (build)
            {
                var temporary = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(temporary, bytes);
                    File.Move(temporary, output, true);
                }
                finally { File.Delete(temporary); }
                Console.WriteLine($"Wrote {output}. Territories: {zones.Count}.");
                return 0;
            }
            if (!File.Exists(output) || !File.ReadAllBytes(output).AsSpan().SequenceEqual(bytes))
                throw new BenchException($"{output} is missing or stale. Run navlab fixes build with the same sources and output.");
            if (territory.HasValue && !zones.ContainsKey(territory.Value))
                throw new BenchException($"No fixes file for territory {territory}.");
            var errors = 0;
            foreach (var id in zones.Keys.Where(id => territory == null || id == territory))
                errors += FixesCheck.Zone(bench, id, table.For(id));
            Console.WriteLine($"Fix table is current. {errors} geometry errors.");
            return errors == 0 ? 0 : 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new BenchException(e.Message);
        }
    }

    private static uint Territory(string text)
        => uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id : throw new BenchException($"Invalid territory number '{text}'.");

    private static SortedDictionary<uint, JsonElement> ReadZones(string folder)
    {
        var zones = new SortedDictionary<uint, JsonElement>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.Ordinal))
        {
            var territory = Territory(Path.GetFileNameWithoutExtension(file));
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            var zone = document.RootElement;
            if (zone.ValueKind != JsonValueKind.Object || !zone.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
                throw new BenchException($"{file}: expected an object containing an entries array.");
            if (!zones.TryAdd(territory, zone.Clone())) throw new BenchException($"Duplicate source for territory {territory}.");
        }
        return zones;
    }

    private static byte[] Merge(SortedDictionary<uint, JsonElement> zones)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("format", NavFixTable.Format);
            writer.WriteNumber("builder", TileFingerprint.BuilderVersion);
            writer.WriteStartObject("zones");
            foreach (var (id, zone) in zones)
            {
                writer.WritePropertyName(id.ToString(CultureInfo.InvariantCulture));
                WriteCanonical(writer, zone, zoneRoot: true);
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        stream.WriteByte((byte)'\n');
        return stream.ToArray();
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement value, bool zoneRoot = false)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            string? previous = null;
            foreach (var field in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                if (field.Name == previous) throw new JsonException($"Duplicate field '{field.Name}'.");
                previous = field.Name;
                writer.WritePropertyName(field.Name);
                if (zoneRoot && field.Name == "entries")
                {
                    writer.WriteStartArray();
                    foreach (var entry in field.Value.EnumerateArray().OrderBy(EntryId, StringComparer.Ordinal))
                        WriteCanonical(writer, entry);
                    writer.WriteEndArray();
                }
                else WriteCanonical(writer, field.Value);
            }
            writer.WriteEndObject();
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var item in value.EnumerateArray()) WriteCanonical(writer, item);
            writer.WriteEndArray();
        }
        else value.WriteTo(writer);
    }

    private static string EntryId(JsonElement entry) =>
        entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
            ? id.GetString()! : throw new JsonException("Every navigation fix needs a string id.");
}
