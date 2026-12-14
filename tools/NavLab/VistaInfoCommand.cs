using Lumina.Excel.Sheets;

namespace NavLab;

/// <summary>
/// Checks the Sightseeing facts the plugin reads from the sheets (VistaData.ReadSpot): which vistas it would drop and why, and
/// whether each vista's time and weather can ever come together in its zone (a weather the zone never has would never open).
/// </summary>
public sealed class VistaInfoCommand : ICommand
{
    public string Name => "vistainfo";
    public string Help => "vistainfo\nChecks every vista's sheet facts as the plugin reads them: dropped rows, time windows, and weathers the zone never has.";

    public int Run(string[] args, Bench bench)
    {
        var game = bench.Game;
        var phases = game.GetExcelSheet<AdventureExPhase>()!.ToArray();
        var quests = game.GetExcelSheet<Quest>()!;
        var categories = game.GetExcelSheet<WeatherCategory>()!;
        var skies = game.GetExcelSheet<Weather>()!;
        var first = phases.GroupBy(p => p.Expansion.RowId).ToDictionary(g => g.Key, g => g.Min(p => p.AdventureBegin.RowId));
        var problems = new List<string>();
        int total = 0, fine = 0, timed = 0, weathered = 0;
        foreach (var row in game.GetExcelSheet<Adventure>()!)
        {
            if (row.Level.ValueNullable is not { } level || level.Territory.ValueNullable is not { } zone) continue;
            total++;
            string Where() => $"{row.RowId} {row.Name.ExtractText()} (zone {zone.RowId})";
            if (zone.ExVersion.ValueNullable is not { } expansion) { problems.Add($"{Where()}: no expansion"); continue; }
            var start = expansion.RowId switch { 0 => 2162688u, 1 => 2162768u, _ => first.GetValueOrDefault(expansion.RowId) };
            if (start == 0 || row.RowId < start) { problems.Add($"{Where()}: no number in its expansion"); continue; }
            var number = (int)(row.RowId - start) + 1;
            var questId = expansion.RowId switch
            {
                0 => 65698u,
                1 => 67643u,
                _ => phases.Where(p => p.Expansion.RowId == expansion.RowId && p.AdventureBegin.RowId <= row.RowId && row.RowId <= p.AdventureEnd.RowId)
                    .Select(p => p.Quest.RowId).FirstOrDefault(),
            };
            if (questId == 0 || quests.GetRowOrDefault(questId) is not { } quest || quest.Name.IsEmpty) { problems.Add($"{Where()}: no unlock quest"); continue; }
            if (level.Map.ValueNullable is not { } map || map.RowId == 0 || map.TerritoryType.RowId != zone.RowId) { problems.Add($"{Where()}: map not of its zone"); continue; }
            if (level.X == 0 && level.Y == 0 && level.Z == 0) { problems.Add($"{Where()}: Level point at zero"); continue; }
            if (row.Name.IsEmpty || string.IsNullOrWhiteSpace(row.Emote.ValueNullable?.TextCommand.ValueNullable?.Command.ExtractText())) { problems.Add($"{Where()}: no name or emote command"); continue; }
            if (row.Unknown1 != (expansion.RowId == 0 && number <= 20)) { problems.Add($"{Where()}: first-twenty flag disagrees (number {number})"); continue; }

            // The time window, as VistaWindow.FromSheet reads it.
            var hours = Enumerable.Range(0, 24).ToHashSet();
            if (row.MinTime != 0 || row.MaxTime != 0)
            {
                if (row.MinTime is < 0 or > 2300 || row.MinTime % 100 != 0 || row.MaxTime is < 59 or > 2359 || row.MaxTime % 100 != 59)
                { problems.Add($"{Where()}: odd time window {row.MinTime}-{row.MaxTime}"); continue; }
                var from = row.MinTime / 100;
                var to = row.MaxTime / 100 + 1;
                hours = Enumerable.Range(0, 24).Where(h => from < to ? h >= from && h < to : h >= from || h < to).ToHashSet();
                timed++;
            }
            uint[] wanted;
            if (row.IsInitial == 0) wanted = row.Unknown0 == 0 ? [] : [row.Unknown0];
            else
            {
                if (categories.GetRowOrDefault(row.IsInitial) is not { } c) { problems.Add($"{Where()}: weather category {row.IsInitial} missing"); continue; }
                wanted = new[] { (uint)c.Unknown0, (uint)c.Unknown1, (uint)c.Unknown2, (uint)c.Unknown3, (uint)c.Unknown4 }.Where(id => id != 0).ToArray();
                if (!wanted.Contains(row.Unknown0)) { problems.Add($"{Where()}: weather {row.Unknown0} not in its category {row.IsInitial}"); continue; }
            }
            if (expansion.RowId == 0 && wanted.Length == 0) { problems.Add($"{Where()}: an original vista without weather"); continue; }
            if (wanted.Any(id => skies.GetRowOrDefault(id) is not { } s || s.Name.IsEmpty)) { problems.Add($"{Where()}: a weather without a name"); continue; }
            if (wanted.Length > 0)
            {
                weathered++;
                var has = new HashSet<uint>();
                if (zone.WeatherRate.ValueNullable is { } rate)
                    for (var i = 0; i < rate.Weather.Count && i < rate.Rate.Count; i++)
                        if (rate.Rate[i] > 0) has.Add(rate.Weather[i].RowId);
                if (!wanted.Any(has.Contains))
                {
                    problems.Add($"{Where()}: none of its weathers ({string.Join(", ", wanted.Select(id => skies.GetRow(id).Name.ExtractText()))}) ever comes in the zone");
                    continue;
                }
            }
            if (hours.Count == 0) { problems.Add($"{Where()}: empty time window"); continue; }
            fine++;
        }
        Console.WriteLine($"{fine} of {total} vistas read cleanly ({timed} with a time window, {weathered} with a weather).");
        foreach (var p in problems) Console.WriteLine("  " + p);
        return 0;
    }
}
