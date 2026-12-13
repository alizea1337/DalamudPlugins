using Provenance.Core;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Sightseeing.Game;
using Provenance.Modules.Sightseeing.Run;
using Provenance.Modules.Sightseeing.UI;

namespace Provenance.Modules.Sightseeing;

internal sealed class SightseeingModule : IModule
{
    private readonly VistaJournal journal;

    public SightseeingModule(CoreContext core)
    {
        journal = new(core);
        var trip = new VistaTrip(core, journal);
        Activity = trip;
        Page = new VistaPage(core, journal, trip);
    }

    public string Name => "Sightseeing";
    public VistaPage Page { get; }
    public IActivity Activity { get; }
    public IFrameObserver Observer => journal;
    public ICompactView CompactView => Page;
    public ISelfCheckPart SelfCheck => journal;
}
