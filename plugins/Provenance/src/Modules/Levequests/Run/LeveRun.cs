using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Levequests.Run;

/// <summary>
/// The levequest run. Not built yet: it never starts, so it is never under way. The page only reads the game for now.
/// </summary>
internal sealed class LeveRun : IActivity
{
    public string Name => "levequests";
    public string BusyMessage => L("Levequests are under way; stop them first.");
    public bool Active => false;
    public bool Working => false;
    public bool Paused => false;
    public void Tick() { }
    public void Stop(string? reason = null, bool problem = false, bool now = false) { }
    public void Unload() { }
    public void Note(string text) { }
}
