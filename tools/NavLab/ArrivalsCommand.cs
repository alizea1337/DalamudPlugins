using System.Globalization;

namespace NavLab;

/// <summary>Count recovery actions without printing log text or double counting session copies.</summary>
public sealed class ArrivalsCommand : ICommand
{
    public string Name => "arrivals";
    public string Help => "<log folder> [last day yyyy-MM-dd]  Review seven daily logs ending yesterday by default.";

    public int Run(string[] args, Bench bench)
    {
        var end = DateOnly.FromDateTime(DateTime.Today).AddDays(-1);
        if (args.Length is < 1 or > 2 || !Directory.Exists(args[0])
            || args.Length == 2 && !DateOnly.TryParseExact(args[1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out end)
            || end.DayNumber < 6)
            throw new BenchException(Help);

        int days = 0, flightDays = 0, plans = 0, noFly = 0, cruise = 0, land = 0;
        int raised = 0, first = 0, cover = 0, stand = 0, open = 0;
        int hover = 0, drop = 0, retry = 0, timeout = 0;
        for (var i = 6; i >= 0; i--)
        {
            var date = end.AddDays(-i).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var file = Path.Combine(args[0], $"provenance-{date}.log");
            if (!File.Exists(file)) continue;
            days++;
            var before = land;
            foreach (var line in File.ReadLines(file))
            {
                // DailyLogTail.Stamp writes HH:mm:ss.fff followed by a space.
                if (line.Length < 14 || line[2] != ':' || line[5] != ':' || line[8] != '.') continue;
                var message = line[13..];
                if (message.StartsWith("[nav] ", StringComparison.Ordinal))
                {
                    if (message.StartsWith("[nav] plan asked:", StringComparison.Ordinal))
                    {
                        plans++;
                        if (message.Contains("--no-fly")) noFly++;
                    }
                    if (message.EndsWith(" -> Cruise", StringComparison.Ordinal)) cruise++;
                    if (message == "[nav] Cruise -> Land") land++;
                }
                else if (message.StartsWith("[travel] ", StringComparison.Ordinal))
                {
                    if (message.Contains("right above or below the target") || message.Contains("yalms above or below; dismounting")) raised++;
                    if (message.Contains("still in the air; landing first")) first++;
                    if (message.Contains(": hovering ")) hover++;
                    if (message.Contains("the mount comes straight down")) drop++;
                    if (message.Contains("couldn't come down")) timeout++;
                    if (message.Contains("descent retry ")) retry++;
                    if (message.Contains("coming down on open ground") || message.Contains("coming down right here")
                        || message.Contains("no floor right below") || message.Contains("Dismount didn't land")) cover++;
                }
                else if (message.StartsWith("[gather] landing fallback:", StringComparison.Ordinal)
                    || message.StartsWith("[fish] landing fallback:", StringComparison.Ordinal))
                {
                    if (message.Contains("routing to")) stand++;
                    if (message.Contains("trying open ground")) open++;
                }
            }
            if (land > before) flightDays++;
        }
        Console.WriteLine($"Daily files={days}/7 through {end:yyyy-MM-dd}, days with landing attempts={flightDays}");
        Console.WriteLine($"plans={plans} no-fly={noFly} cruise={cruise} land={land}");
        Console.WriteLine($"Recovery actions: W8={raised} W9={first} W19={hover + drop + retry + timeout} W20={cover} W22={stand + open}");
        Console.WriteLine($"hover={hover} drop={drop} retry={retry} timeout={timeout} stand={stand} open={open}");
        Console.WriteLine("Cruise includes dives. Land counts attempts. Multiple actions can belong to one arrival.");
        Console.WriteLine(days < 7 || land == 0 ? "Evidence insufficient: missing days or no landing attempts."
            : "Verify the build and representative flight coverage before retiring any fallback.");
        return 0;
    }
}
