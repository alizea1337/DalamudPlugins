using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.GrandCompany.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.GrandCompany.UI;

internal sealed class CompanyPage(CoreContext core, GrandCompanyModule module) : Page(core), ICompactView, IPlanSection
{
    private string? startProblem;
    private CompanyRun Run => module.Run;

    public override string Title => "Grand Company";
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Flag;
    public override (Vector4 Color, bool Pulse)? Live => Run.Active ? (Run.Paused ? Palette.Warn : Palette.Accent, Run.Working) : null;
    public override (string Text, Vector4 Color)? Status => Run.Active
        ? (Run.Paused ? L("Paused") : Run.Pausing ? L("Pausing") : L("Running"), Run.Paused ? Palette.Warn : Palette.Accent) : null;

    public override IEnumerable<FooterAction> Actions
    {
        get
        {
            if (!Run.Active)
            {
                yield return new(L("Start"), Ui.Kind.Primary, FontAwesomeIcon.Play, Start,
                    Enabled: Config.GrandCompany.Supply || Config.GrandCompany.Provisioning,
                    Tooltip: L("Visit your personnel officer, prepare the requested items and hand them in."));
                yield break;
            }
            yield return new(L("Stop"), Ui.Kind.Danger, FontAwesomeIcon.Stop, () => OnFramework(() => Run.Stop()));
            if (Run.Paused) yield return new(L("Resume"), Ui.Kind.Primary, FontAwesomeIcon.Play, () => OnFramework(Run.Resume));
            else yield return new(L("Pause"), Ui.Kind.Secondary, FontAwesomeIcon.Pause, () => OnFramework(Run.Pause), Enabled: !Run.Pausing);
        }
    }

    private static void OnFramework(Action action) => Services.Framework.RunOnFrameworkThread(action);

    private void Start() => OnFramework(() =>
    {
        startProblem = Run.Start();
        if (startProblem != null) Services.Chat.PrintError("[Provenance] " + startProblem);
    });

    public override void Draw()
    {
        var width = MathF.Min(ImGui.GetContentRegionAvail().X, 760 * Ui.S);
        Ui.Heading(L("Supply and Provisioning"), L("Fill your Grand Company's daily requests for company seals and experience."));
        if (Ui.Collecting) { DrawOptions(width); return; }
        OtherPluginsNotice.Draw(Context, width);
        if (startProblem != null && !Run.Active) Ui.Wrapped(startProblem, Palette.Warn, width);
        DrawOptions(width);

        if (Run.Status.Length > 0)
        {
            Ui.BeginCard(width: width);
            using (Ui.F.Strong.Push()) Ui.Text(Run.Active ? L("Expedition") : L("Last expedition"));
            Ui.Wrapped(Run.Status, Run.Problem != null || Run.Paused ? Palette.Warn : Palette.Text);
            if (Run.Total > 0 && Run.Active) Ui.Muted(L($"{Run.Delivered} handed in this run"));
            Ui.EndCard();
        }
        DrawRequests(width);
    }

    private void DrawOptions(float width)
    {
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(L("Missions to do"));
        var settings = Config.GrandCompany;
        var supply = settings.Supply;
        var provisioning = settings.Provisioning;
        if (Ui.Checkbox(L("Supply missions"), ref supply, L("Requests for crafting classes."), enabled: !Run.Active))
        {
            settings.Supply = supply;
            Config.Save();
        }
        if (Ui.Checkbox(L("Provisioning missions"), ref provisioning, L("Requests for Miner, Botanist and Fisher."), enabled: !Run.Active))
        {
            settings.Provisioning = provisioning;
            Config.Save();
        }
        Ui.EndCard();
    }

    private void DrawRequests(float width)
    {
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(L("Today's requests"));
        if (module.Preview is not { } preview || Plans.Catalog is not { } catalog)
        {
            Ui.Wrapped(L("Start the expedition or open the supply and provisioning list at your personnel officer to see today's requests."));
        }
        else
        {
            var day = preview.Day;
            Ui.Wrapped(L($"Next allowance at {day.Reset.LocalDateTime:t} local time."));
            if (day.Requests.Count == 0) Ui.Wrapped(L("Your officer has no outstanding requests today."), Palette.Text);
            foreach (var row in day.Requests)
            {
                ImGui.Dummy(new Vector2(0, 4 * Ui.S));
                Ui.Wrapped($"{ClassJobs.Abbreviation(row.JobId)}   {row.Quantity} × {catalog.ItemName(row.ItemId)}", Palette.Text);
                using (Ui.F.Small.Push())
                {
                    var have = preview.InBags.GetValueOrDefault(row.ItemId);
                    var stock = have >= row.Quantity ? L("Ready to hand in") : L($"{have} of {row.Quantity} in a usable stack");
                    Ui.Wrapped(row.Bonus ? L($"{stock}  ·  Bonus request  ·  {row.Seals:N0} seals  ·  {row.Experience:N0} EXP") : L($"{stock}  ·  {row.Seals:N0} seals  ·  {row.Experience:N0} EXP"));
                }
            }
        }
        Ui.EndCard();
    }

    CompactClaim ICompactView.Claim => new(Run.Active, false, CompanyRun.Key, false);
    CompactState ICompactView.State => new(Run.Paused ? Palette.Warn : Run.Active ? Palette.Accent : Palette.TextMuted,
        L("Grand Company"), Run.Pausing ? L("Pausing") : Run.Status, Run.Total > 0 ? Math.Clamp((float)Run.Delivered / Run.Total, 0, 1) : null,
        Run.Total > 0 ? L($"{Run.Delivered} handed in this run") : "");
    IReadOnlyList<FooterAction> ICompactView.Actions => Actions.ToArray();

    /// <summary>The requests still to hand in after the ones delivered.</summary>
    CompactDetails ICompactView.Details
    {
        get
        {
            if (!Run.Active || Plans.Catalog is not { } catalog) return CompactDetails.Empty with { Glyph = Icon };
            var next = CompactText.First(Run.Requests.Skip(Run.Delivered).Select(r =>
                new CompactStep(catalog.ItemName(r.ItemId), L($"{r.Quantity} to hand in"), catalog.ItemIcon(r.ItemId))), 3);
            return new(Icon, null, next, [], "");
        }
    }

    bool IPlanSection.Shows => Run.Active;
    void IPlanSection.Draw(GameCatalog catalog)
    {
        Ui.BeginCard(width: MathF.Min(ImGui.GetContentRegionAvail().X, 760 * Ui.S));
        using (Ui.F.Strong.Push()) Ui.Text(L("Grand Company"));
        Ui.Wrapped(Run.Status, Run.Paused ? Palette.Warn : Palette.Text);
        if (Ui.LinkButton(L("Open Grand Company"), Palette.Accent, Icon)) Context.Main.Select(this);
        Ui.EndCard();
    }
}
