using System;
using System.Linq;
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

internal sealed class GrandCompanyModule : IModule, IFrameObserver, IClassExperience
{
    private readonly CoreContext core;
    private ulong character;
    private DateTime nextRead;

    public GrandCompanyModule(CoreContext core)
    {
        this.core = core;
        core.Recovery.Register(ActionKind.Company, action =>
        {
            if (CompanyMissions.Read() is not { } day) return RequestEvidence.Unknown;
            var row = day.Requests.FirstOrDefault(r => r.JobId == action.RequestJob);
            return action.Officer(day.Company, day.Reset.ToUnixTimeSeconds(), row?.JobId ?? 0, row?.ItemId ?? 0, row?.Quantity ?? 0);
        });
        Run = new CompanyRun(core, Remember);
        Page = new CompanyPage(core, this);
    }

    public ExperienceActivity? ForClass(uint job, int level)
    {
        if (character == 0 || character != Services.PlayerState.ContentId) return null;
        var request = Preview?.Day.ExperienceRequest(job, CompanyMissions.CurrentCompany, GameState.ServerTime());
        if (request == null || core.Plans.Catalog is not { } catalog) return null;
        var selection = core.Config.GrandCompany.Selection;
        var progress = CompanyMissions.Progress(job);
        if (progress.Capped || !selection.Includes(request, progress)) return null;
        var estimate = new CompanyEstimate(request, CompanyOfficer.Stock(request.ItemId), progress,
            CompanyOfficer.SealBonus(), selection.PreferNormal);
        var reward = estimate.Expected;
        var item = catalog.ItemName(request.ItemId) + (estimate.HighQuality ? " " + L("HQ") : "");
        var text = reward.LevelPercent is { } percent
            ? L($"Your last visit showed a Grand Company request for {request.Quantity} × {item} worth {reward.Experience:N0} EXP ({percent:N1}% of a full level).")
            : L($"Your last visit showed a Grand Company request for {request.Quantity} × {item} worth {reward.Experience:N0} EXP.");
        return new(text, Page, true);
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

    private void Remember(CompanyDay day)
    {
        var who = Services.PlayerState.ContentId;
        if (who == 0 || !day.Current(CompanyMissions.CurrentCompany, GameState.ServerTime())) return;
        var visits = core.Config.GrandCompany.OfficerVisits ??= new();
        var last = CompanyDay.Recall(visits, who, day.Company, GameState.ServerTime());
        // The board read on its own knows no seals: the same list keeps the balance the run saved with it.
        if (last != null && last.Requests.SequenceEqual(day.Requests) && (day.HeldSeals == null || last.HeldSeals == day.HeldSeals)) return;
        visits[who] = day;
        core.Config.Save();
        nextRead = default;
    }

    public void Observe()
    {
        var who = Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
        if (character != who)
        {
            CompanyMissions.ForgetWindow();
            Run.ForgetReceipt();
            character = who;
            Preview = null;
            nextRead = default;
        }
        var options = core.Config.GrandCompany;
        if (who == 0 || DateTime.UtcNow < nextRead && (Preview == null || Preview.Selection == options.Selection)) return;
        nextRead = DateTime.UtcNow.AddSeconds(1);
        var live = CompanyMissions.Read();
        if (live != null) Remember(live);
        var day = CompanyDay.Recall(options.OfficerVisits, who, CompanyMissions.CurrentCompany, GameState.ServerTime());
        if (day == null)
        {
            Preview = null;
            return;
        }
        if (live == null && !core.Main.IsOpen) return;
        Preview = CompanyPreview.Build(day, CompanyMissions.Progress, CompanyOfficer.Stock,
            options.Selection, CompanyOfficer.SealBonus(), CompanyMissions.SealRoom());
    }
}
