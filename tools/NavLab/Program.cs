// The offline test bench of Provenance's own pathfinding. It reads a zone's collision from the installed game
// files (read-only; the game doesn't have to run) and runs whatever command is named:
//
//   navlab <command> [arguments] [--game <sqpack folder>]
//   navlab help
//
// The game is found from XIVLauncher's settings; --game or the NAVLAB_SQPACK variable name another install.
// Commands are the classes with ICommand, one per file (see ICommand.cs).
using System.Reflection;
using NavLab;
using Provenance.Core.Logic.Nav.Ground;

var commands = Assembly.GetExecutingAssembly().GetTypes()
    .Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(ICommand).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) != null)
    .Select(t => (ICommand)Activator.CreateInstance(t)!)
    .OrderBy(c => c.Name, StringComparer.Ordinal)
    .ToList();

var rest = args.ToList();
string? sqpack = null;
var gameAt = rest.IndexOf("--game");
if (gameAt >= 0 && gameAt + 1 < rest.Count)
{
    sqpack = rest[gameAt + 1];
    rest.RemoveRange(gameAt, 2);
}

GroundTileBuilder.ProfileEnabled = rest.Remove("--profile-ground");
if (rest.Count == 0 || rest[0] is "help" or "--help" or "-h")
{
    Console.WriteLine("navlab <command> [arguments] [--game <sqpack folder>] [--profile-ground]");
    Console.WriteLine("  --profile-ground writes ground build allocation counts to stderr.");
    foreach (var c in commands)
    {
        Console.WriteLine();
        Console.WriteLine("  " + c.Name);
        foreach (var line in c.Help.Split('\n')) Console.WriteLine("      " + line.TrimEnd());
    }
    return rest.Count == 0 ? 1 : 0;
}

var command = commands.FirstOrDefault(c => string.Equals(c.Name, rest[0], StringComparison.OrdinalIgnoreCase));
if (command == null)
{
    Console.Error.WriteLine($"No command \"{rest[0]}\". Known: {string.Join(", ", commands.Select(c => c.Name))}.");
    return 1;
}

try
{
    var result = command.Run(rest.Skip(1).ToArray(), new Bench(sqpack));
    if (GroundTileBuilder.ProfileEnabled) GroundTileBuilder.PrintProfile();
    return result;
}
catch (BenchException e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
