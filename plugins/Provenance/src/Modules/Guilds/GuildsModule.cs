using Provenance.Core;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Guilds.Run;
using Provenance.Modules.Guilds.UI;

namespace Provenance.Modules.Guilds;

/// <summary>Unlocks the crafting and gathering classes not yet unlocked, by a trip to their guilds (the Character page starts it).</summary>
internal sealed class GuildsModule : IModule, IClassUnlocker, IFrameObserver
{
    private readonly GuildRun run;
    private readonly GuildSection section;

    public GuildsModule(CoreContext core)
    {
        run = new GuildRun(core);
        section = new GuildSection(run);
        CompactView = new GuildCompact(core, run);
    }

    public string Name => "Guilds";
    public IActivity Activity => run;
    public IFrameObserver Observer => this;
    public ICompactView CompactView { get; }

    public void Observe() => section.Observe();
    public bool Shows => section.Shows;
    public void Draw() => section.Draw();
    public bool CanUnlock(uint job) => section.CanUnlock(job);
    public string? Unlock(uint job) => section.Start([job]);
}
