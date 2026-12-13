using System;
using System.Collections.Generic;
using static Provenance.Core.Logic.Text.Loc;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using Provenance.Modules.GrandCompany.Data;
using Provenance.Modules.GrandCompany.Game;
using Provenance.Modules.GrandCompany.Logic;
using Provenance.Modules.GrandCompany.Run;
using Provenance.Modules.GrandCompany.UI;

namespace Provenance.Modules.GrandCompany;

internal sealed record CompanyPreview(CompanyDay Day, IReadOnlyDictionary<uint, int> InBags);

internal sealed class GrandCompanyModule : IModule, IFrameObserver, IClassExperience
{
    private readonly CoreContext core;
    private ulong character;
    private DateTime nextRead;

    public GrandCompanyModule(CoreContext core)
    {
        this.core = core;
        Run = new CompanyRun(core);
        Page = new CompanyPage(core, this);
    }

    public ExperienceActivity? ForClass(uint job, int level)
    {
        if (character == 0 || character != Services.PlayerState.ContentId) return null;
        var request = Preview?.Day.ExperienceRequest(job, CompanyMissions.CurrentCompany, GameState.ServerTime());
        return request != null && core.Config.GrandCompany.Selection.Includes(request, CompanyMissions.Progress(job))
            && core.Plans.Catalog is { } catalog
            ? new(L($"Your last visit showed a Grand Company request for {request.Quantity} × {catalog.ItemName(request.ItemId)} worth {request.Experience:N0} EXP."), Page, true) : null;
    }

    public string Name => "GrandCompany";
    public CompanyRun Run { get; }
    public CompanyPage Page { get; }
    public IActivity Activity => Run;
    public IFrameObserver Observer => this;
    public ICompactView CompactView => Page;
    public IPlanSection PlanSection => Page;
    public ISelfCheckPart SelfCheck { get; } = new CompanyOfficers();
    public CompanyPreview? Preview { get; private set; }

    public void Observe()
    {
        var who = Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
        if (character != who)
        {
            CompanyMissions.ForgetWindow();
            character = who;
            Preview = null;
            nextRead = default;
        }
        if (who == 0 || DateTime.UtcNow < nextRead) return;
        nextRead = DateTime.UtcNow.AddSeconds(1);
        var live = CompanyMissions.Read();
        var day = live ?? Preview?.Day;
        if (day == null || !day.Current(CompanyMissions.CurrentCompany, GameState.ServerTime()))
        {
            Preview = null;
            return;
        }
        if (live == null && !core.Main.IsOpen) return;
        var counts = new Dictionary<uint, int>();
        foreach (var request in day.Requests)
            counts[request.ItemId] = CompanyOfficer.HandInQuantity(request.ItemId);
        Preview = new(day, counts);
    }
}
