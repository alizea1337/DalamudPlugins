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
                var item = catalog.ItemName(receipt.Request.ItemId) + (receipt.HighQuality ? " " + L("HQ") : "");
                var count = receipt.Request.Quantity;
                Ui.Wrapped(receipt.Seals is { } seals
                    ? L($"Last hand-in • {count} × {item} • {seals:N0} seals received")
                    : L($"Last hand-in • {count} × {item} • Seal gain unconfirmed"),
                    receipt.Seals == null ? Palette.Warn : Palette.TextMuted);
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
        var bonusOnly = settings.BonusOnly;
        if (Ui.Checkbox(L("Starred requests only"), ref bonusOnly, enabled: !Run.Active))
        {
            settings.BonusOnly = bonusOnly;
            Config.Save();
        }
        var levelling = settings.Levelling;
        if (Ui.Checkbox(L("Only jobs that can earn EXP"), ref levelling, enabled: !Run.Active))
        {
            settings.Levelling = levelling;
            Config.Save();
        }
        var preferNormal = settings.PreferNormal;
        if (Ui.Checkbox(L("Save HQ items when normal quality is available"), ref preferNormal, enabled: !Run.Active))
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
            if (Ui.ToggleChip("##companyJob" + job, name, Palette.Accent, settings.Selection.IncludesJob(job), job))
            {
                settings.ExcludedJobs ^= CompanySelection.JobBit(job);
                Config.Save();
            }
        }
        ImGui.EndDisabled();
        ImGui.Unindent(30 * Ui.S);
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
            Ui.Wrapped(L($"Last officer list • {preview.Rows.Count} of {day.Requests.Count} selected • Resets at {day.Reset.LocalDateTime:t} local time."));
            if (day.Requests.Count == 0) Ui.Wrapped(L("Your officer has no outstanding requests today."), Palette.Text);
            else if (preview.Rows.Count == 0) Ui.Wrapped(L("No requests match your selection."), Palette.Warn);
            else
            {
                var seals = SealText(preview.Seals);
                var room = preview.Room is { } space ? L($"Room for {space:N0} seals") : L("Seal limit unknown");
                Ui.Wrapped(L($"Estimated total • {seals} • {preview.Experience:N0} EXP • {room}"),
                    preview.Seals > preview.Room ? Palette.Warn : Palette.Text);
                if (preview.Rows.Any(r => !r.Estimate.Ready))
                    Ui.Wrapped(L("Estimates assume normal quality until a full stack is ready."));
                foreach (var row in preview.Rows) DrawRequest(row, catalog);
            }
        }
        Ui.EndCard();
    }

    private static void DrawRequest(CompanyForecast row, GameCatalog catalog)
    {
        var estimate = row.Estimate;
        var request = estimate.Request;
        var name = catalog.ItemName(request.ItemId);
        var job = ClassJobs.Abbreviation(request.JobId);
        var title = $"{job}   {request.Quantity} × {name}";
        ImGui.Dummy(new Vector2(0, 4 * Ui.S));
        Ui.Wrapped(request.Bonus ? L($"{title} • Starred") : title, Palette.Text);
        using var font = Ui.F.Small.Push();
        var have = estimate.Stock.LargestStack;
        var stock = estimate.Ready ? L("Ready to hand in") : L($"{have} of {request.Quantity} in a usable stack");
        var room = row.RoomAfter switch
        {
            null => L("Space after hand-in unknown"),
            < 0 and var shortfall => L($"Free up {-shortfall:N0} more seals in total"),
            var remaining => L($"Room for {remaining:N0} more seals afterwards"),
        };
        Ui.Wrapped($"{stock} • {RewardText(estimate, estimate.HighQuality)} • {room}",
            row.RoomAfter < 0 ? Palette.Warn : Palette.TextMuted);
        if (ClassJobs.IsCrafter(request.JobId) && estimate.Stock.LargestNormalStack >= request.Quantity
            && estimate.Stock.LargestHighStack >= request.Quantity)
        {
            var alternative = RewardText(estimate, !estimate.HighQuality);
            Ui.Wrapped(L($"Also available • {alternative}"));
        }
    }

    private static string SealText(long? seals) => seals is { } amount ? L($"{amount:N0} seals") : L("Seal reward unknown");

    private static string RewardText(CompanyEstimate estimate, bool highQuality)
    {
        var reward = estimate.Reward(highQuality);
        var quality = highQuality ? L("HQ") : L("Normal quality");
        var exp = estimate.Job.Capped ? L("At maximum level")
            : reward.LevelPercent is { } percent ? L($"{reward.Experience:N0} EXP ({percent:N1}% of a full level)")
            : L($"{reward.Experience:N0} EXP");
        return $"{quality} • {SealText(reward.Seals)} • {exp}";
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
            var next = CompactText.First(Run.Requests.Select(r =>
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
