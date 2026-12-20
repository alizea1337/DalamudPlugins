using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Character;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.GrandCompany.Logic;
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
                    Enabled: Config.GrandCompany.Selection.AnyJob,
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
            if (Run.LastReceipt is { } receipt && Plans.Catalog is { } catalog)
            {
                ImGui.Dummy(new Vector2(0, 2 * Ui.S));
                Ui.ListRow(RowLead.Item(catalog.ItemIcon(receipt.Request.ItemId), receipt.HighQuality),
                    L($"{receipt.Request.Quantity} × {catalog.ItemName(receipt.Request.ItemId)}"), L("Last hand-in"),
                    receipt.HighQuality ? new RowChip(L("HQ"), Palette.Gold) : null,
                    receipt.Seals is { } seals ? L($"+{seals:N0} seals") : L("Seals not confirmed yet"),
                    receipt.Seals == null ? Palette.Warn : Palette.Good);
            }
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
        if (supply) DrawJobs(ClassJobs.Crafters);
        if (Ui.Checkbox(L("Provisioning missions"), ref provisioning, L("Requests for Miner, Botanist and Fisher."), enabled: !Run.Active))
        {
            settings.Provisioning = provisioning;
            Config.Save();
        }
        if (provisioning) DrawJobs(ClassJobs.Gatherers);
        ImGui.Dummy(new Vector2(0, 4 * Ui.S));
        using (Ui.F.Strong.Push()) Ui.Text(L("Which requests"));
        var bonusOnly = settings.BonusOnly;
        if (Ui.Checkbox(L("Star requests only"), ref bonusOnly, L("Hand in only the requests your officer marks with a star."), enabled: !Run.Active))
        {
            settings.BonusOnly = bonusOnly;
            Config.Save();
        }
        var levelling = settings.Levelling;
        if (Ui.Checkbox(L("Only jobs that can earn EXP"), ref levelling, L("Leave out jobs at the maximum level."), enabled: !Run.Active))
        {
            settings.Levelling = levelling;
            Config.Save();
        }
        var preferNormal = settings.PreferNormal;
        if (Ui.Checkbox(L("Save HQ items when normal quality is available"), ref preferNormal,
                L("Hand in a normal quality stack when you have one and keep your HQ items."), enabled: !Run.Active))
        {
            settings.PreferNormal = preferNormal;
            Config.Save();
        }
        var fitsFirst = settings.FitsFirst;
        if (Ui.Checkbox(L("Hand in what fits"), ref fitsFirst,
                L("Try other ready requests before pausing at the seal limit."), enabled: !Run.Active))
        {
            settings.FitsFirst = fitsFirst;
            Config.Save();
        }
        if (!settings.Selection.AnyJob) Ui.Wrapped(L("Select at least one crafting or gathering job."), Palette.Warn);
        Ui.EndCard();
    }

    private void DrawJobs(uint[] jobs)
    {
        if (Ui.Collecting) return;
        var settings = Config.GrandCompany;
        var gap = 6 * Ui.S;
        ImGui.Indent(30 * Ui.S);
        ImGui.BeginDisabled(Run.Active);
        var right = ImGui.GetCursorScreenPos().X + Ui.RemainingWidth();
        foreach (var job in jobs)
        {
            var name = ClassJobs.Abbreviation(job);
            if (job != jobs[0] && ImGui.GetItemRectMax().X + gap + Ui.ToggleChipWidth(name, job) <= right)
                ImGui.SameLine(0, gap);
            if (Ui.ToggleChip("##companyJob" + job, name, Palette.ClassJobColor(job), settings.Selection.IncludesJob(job), job))
            {
                settings.ExcludedJobs ^= CompanySelection.JobBit(job);
                Config.Save();
            }
            Ui.Tooltip(JobNames.Of(job));
        }
        ImGui.EndDisabled();
        ImGui.Unindent(30 * Ui.S);
        ImGui.Dummy(new Vector2(0, 2 * Ui.S));
    }

    private void DrawRequests(float width)
    {
        Ui.BeginCard(width: width);
        var preview = module.Preview;
        using (Ui.F.Strong.Push()) Ui.Text(L("Today's requests"));
        if (preview != null)
        {
            ImGui.SameLine(0, 10 * Ui.S);
            Ui.Muted(L($"resets at {preview.Day.Reset.LocalDateTime:t}"));
        }
        if (preview == null || Plans.Catalog is not { } catalog)
        {
            Ui.Wrapped(L("Start the expedition or open the supply and provisioning list at your personnel officer to see today's requests."), Palette.TextMuted);
            Ui.EndCard();
            return;
        }
        var day = preview.Day;
        if (day.Requests.Count == 0)
        {
            Ui.Wrapped(L("Your officer has no outstanding requests today."), Palette.TextMuted);
            Ui.EndCard();
            return;
        }
        if (preview.Rows.Count == 0)
        {
            Ui.Wrapped(L($"None of the {day.Requests.Count} requests match your choices above."), Palette.Warn);
            Ui.EndCard();
            return;
        }

        // The totals, as figures side by side.
        ImGui.Dummy(new Vector2(0, 2 * Ui.S));
        var over = preview.Seals > preview.Room;
        var col = Ui.CardInnerWidth / 4;
        var origin = ImGui.GetCursorScreenPos();
        var stats = new (string Value, string Label, Vector4? Color)[]
        {
            (L($"{preview.Rows.Count} of {day.Requests.Count}"), L("requests chosen"), null),
            (preview.Seals is { } total ? total.ToString("N0", Culture) : "?", L("seals expected"), over ? Palette.Warn : null),
            (preview.Experience.ToString("N0", Culture), L("EXP expected"), null),
            (preview.Room is { } space ? space.ToString("N0", Culture) : "?", L("seals of room left"), null),
        };
        var bottom = origin.Y;
        for (var i = 0; i < stats.Length; i++)
        {
            ImGui.SetCursorScreenPos(origin + new Vector2(col * i, 0));
            Ui.Stat(stats[i].Value, stats[i].Label, stats[i].Color);
            bottom = MathF.Max(bottom, ImGui.GetItemRectMax().Y);
        }
        ImGui.SetCursorScreenPos(new Vector2(origin.X, bottom));
        ImGui.Dummy(new Vector2(0, 2 * Ui.S));
        if (over) Ui.Wrapped(L("These hand-ins would go over your seal limit. The run pauses when the limit is reached."), Palette.Warn);
        if (preview.Rows.Any(r => !r.Estimate.Ready))
            using (Ui.F.Small.Push()) Ui.Wrapped(L("Rewards for items you still need to make are worked out at normal quality."), Palette.TextMuted);
        ImGui.Dummy(new Vector2(0, 4 * Ui.S));
        foreach (var row in preview.Rows) DrawRequest(row, catalog);
        Ui.EndCard();
    }

    private static void DrawRequest(CompanyForecast row, GameCatalog catalog)
    {
        var estimate = row.Estimate;
        var request = estimate.Request;
        var job = JobNames.Of(request.JobId);
        var stock = estimate.Ready
            ? estimate.HighQuality ? L("HQ stack ready") : L("ready to hand in")
            : L($"{estimate.Stock.LargestStack} of {request.Quantity} in one stack");
        var detail = row.RoomAfter < 0 ? L($"{job} · {stock} · {-row.RoomAfter:N0} seals over the limit") : $"{job} · {stock}";
        var reward = estimate.Expected;
        var exp = estimate.Job.Capped ? L("max level") : L($"{reward.Experience:N0} EXP");
        var value = reward.Seals is { } seals ? L($"{seals:N0} seals · {exp}") : exp;
        Ui.ListRow(RowLead.Item(catalog.ItemIcon(request.ItemId), estimate.HighQuality),
            L($"{request.Quantity} × {catalog.ItemName(request.ItemId)}"), detail,
            request.Bonus ? new RowChip(L("Starred"), Palette.Gold, FontAwesomeIcon.Star) : new RowChip(ClassJobs.Abbreviation(request.JobId), Palette.ClassJobColor(request.JobId), Job: request.JobId),
            value, estimate.Ready ? Palette.Text : Palette.TextMuted,
            done: false, detailColor: row.RoomAfter < 0 ? Palette.Warn : null);
    }

    Page? ICompactView.Home => this;
    CompactClaim ICompactView.Claim => new(Run.Active, false, CompanyRun.Key, false);
    CompactState ICompactView.State => new(Run.Paused ? Palette.Warn : Run.Active ? Palette.Accent : Palette.TextMuted,
        L("Grand Company"), Run.Pausing ? L("Pausing") : Run.Status, Run.Total > 0 ? Math.Clamp((float)Run.Delivered / Run.Total, 0, 1) : null,
        Run.Total > 0 ? L($"{Run.Delivered} handed in this run") : "");
    IReadOnlyList<FooterAction> ICompactView.Actions => Actions.ToArray();

    /// <summary>
    /// The request being handed in, the requests still to hand in after it, and the run's log (also once it ended, so the
    /// Run page keeps how it stopped).
    /// </summary>
    CompactDetails ICompactView.Details
    {
        get
        {
            var log = RunFeed.Latest(Run.Lines);
            if (!Run.Active || Plans.Catalog is not { } catalog) return CompactDetails.Empty with { Glyph = Icon, Log = log };
            var handing = Run.HandingIn;
            CompactNow? now = handing is { } h ? new(catalog.ItemName(h.ItemId), Run.Status, catalog.ItemIcon(h.ItemId), Job: h.JobId) : null;
            var next = CompactText.First(Run.Requests.Where(r => r != handing).Select(r =>
                new CompactStep(catalog.ItemName(r.ItemId), L($"{r.Quantity} to hand in"), catalog.ItemIcon(r.ItemId))), RunFeed.NextSteps);
            return new(Icon, now, next, log, "");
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
