using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Ocean.Data;
using Provenance.Modules.Ocean.Logic;
using Provenance.Modules.Ocean.Run;

namespace Provenance.Modules.Ocean.UI;

internal sealed class OceanPage(CoreContext core, OceanRun run) : Page(core), ICompactView
{
    private static readonly string[] Families = ["Indigo route", "Ruby route"];
    private string? startProblem;
    private bool showAchievements;
    private DateTime watchUntil, readAfter;
    private ulong lastCharacter;
    private IReadOnlyList<VoyageAchievement> achievements = [];
    public override string Title => "Ocean Fishing";
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Ship;
    public override (Vector4 Color, bool Pulse)? Live => run.Active ? (Palette.Accent, true) : null;
    public override (string Text, Vector4 Color)? Status
        => run.Status.Length == 0 ? null : (run.Status, run.Problem ? Palette.Warn : Palette.TextMuted);

    public override IEnumerable<FooterAction> Actions
    {
        get
        {
            if (run.Active)
                yield return new("Stop", Ui.Kind.Danger, FontAwesomeIcon.Stop,
                    () => Services.Framework.RunOnFrameworkThread(() => run.Stop()),
                    Tooltip: "Stops Provenance. You can finish the voyage yourself.");
            else
                yield return new("Start voyage", Ui.Kind.Primary, FontAwesomeIcon.Play,
                    () => Services.Framework.RunOnFrameworkThread(() =>
                    {
                        startProblem = run.Start();
                        if (startProblem != null) Services.Chat.PrintError("[Provenance] " + startProblem);
                    }), Enabled: !Context.Activities.AnyActive && Plans.Catalog != null,
                    Tooltip: Context.Activities.AnyActive ? "Stop the current expedition first."
                        : Plans.Catalog == null ? "Wait for the sailing schedule to load." : "Register for one voyage, or fish on the voyage you are already on.");
        }
    }

    public override void Draw()
    {
        var width = MathF.Min(ImGui.GetContentRegionAvail().X, 760 * Ui.S);
        Ui.Heading(Title);
        if (!Ui.Collecting)
        {
            OtherPluginsNotice.Draw(Context, width);
            if (startProblem != null && !run.Active) Ui.Wrapped(startProblem, Palette.Warn, width);
            if (run.Status.Length > 0) DrawRun(width);
        }
        Ui.BeginCard(width: width);
        using (Ui.Setting("Route", "Indigo route, Ruby route"))
        {
            using (Ui.F.Strong.Push()) Ui.Text("Route");
            var family = Config.Ocean.RubyRoute ? 1 : 0;
            if (Ui.Segmented("##oceanroute", Families, ref family, 300 * Ui.S))
            {
                Config.Ocean.RubyRoute = family == 1;
                Config.Save();
            }
        }
        var focus = Config.Ocean.FocusVoyageMissions;
        if (Ui.Checkbox("Focus on voyage missions", ref focus,
                "Favour catches for your unfinished voyage missions. Otherwise fish for the highest voyage score."))
        {
            Config.Ocean.FocusVoyageMissions = focus;
            Config.Save();
        }
        Ui.EndCard();
        if (Ui.Collecting) return;
        if (Plans.Catalog?.Part<OceanCatalog>() is not { Routes.Count: > 0 } catalog)
        {
            Ui.Wrapped("Reading the sailing schedule…", Palette.TextMuted, width);
            return;
        }
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text("Sailing schedule");
        var now = DateTimeOffset.UtcNow;
        foreach (var sailing in catalog.Sailings(now, 3))
        {
            var route = Config.Ocean.RubyRoute ? sailing.Ruby : sailing.Indigo;
            var when = sailing.Opens <= now ? $"Registration open until {sailing.Opens.AddMinutes(15).ToLocalTime():HH:mm}"
                : $"Registration opens {sailing.Opens.ToLocalTime():ddd HH:mm}";
            Ui.Text(when, Palette.Text);
            Ui.Wrapped(string.Join(" · ", route.Stops.Select(stop => stop.Name)), Palette.TextMuted);
        }
        Ui.EndCard();
        if (Ui.LinkButton(showAchievements ? "Hide voyage achievements" : "Show voyage achievements", Palette.Accent, FontAwesomeIcon.Trophy))
            showAchievements = !showAchievements;
        if (showAchievements)
        {
            watchUntil = DateTime.UtcNow.AddSeconds(1);
            Ui.BeginCard(width: width);
            if (achievements.Count == 0) Ui.Muted("Reading the voyage achievements…");
            else if (achievements[0].Complete == null) Ui.Muted("Open Achievements in the game once to see which you have earned.");
            else Ui.Text($"{achievements.Count(a => a.Complete == true)} of {achievements.Count} voyage achievements earned");
            foreach (var entry in achievements)
            {
                var state = entry.Complete switch { true => "Earned", false => "Still to earn", null => "Status unknown" };
                Ui.Text($"{entry.Name} · {state}", entry.Complete == true ? Palette.Good : Palette.Text);
                Ui.Wrapped(entry.Reward.Length == 0 ? entry.Requirement : $"{entry.Requirement}  ·  {entry.Reward}", Palette.TextMuted);
            }
            Ui.EndCard();
        }
    }

    public void ObserveAchievements()
    {
        var who = Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
        if (who != lastCharacter) { lastCharacter = who; achievements = []; readAfter = default; }
        var now = DateTime.UtcNow;
        if (who == 0 || !showAchievements || now >= watchUntil || now < readAfter) return;
        achievements = VoyageAchievements.Read();
        readAfter = now.AddSeconds(5);
    }

    private void DrawRun(float width)
    {
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(run.Active ? "Under way" : "Last voyage");
        Ui.Wrapped(run.Status, run.Problem ? Palette.Warn : Palette.Text);
        if (run.Detail.Length > 0) Ui.Wrapped(run.Detail, Palette.TextMuted);
        if (run.Rewards.Length > 0) Ui.Wrapped(run.Rewards, Palette.Text);
        if (run.StopNumber > 0)
        {
            Ui.Text($"Stop {run.StopNumber} of 3   ·   {run.Points:N0} points");
            foreach (var mission in run.MissionLines) Ui.Wrapped(mission, Palette.TextMuted);
        }
        if (run.Active && run.ForGuide) Ui.Muted("Fishing for missing Fish Guide entries from Logbook");
        Ui.EndCard();
    }

    CompactClaim ICompactView.Claim => new(run.Active, false, OceanRun.Key, false);
    CompactState ICompactView.State => new(run.Problem ? Palette.Warn : Palette.Accent, Title, run.Status,
        run.StopNumber == 0 ? null : run.StopNumber / 3f, run.StopNumber == 0 ? "" : $"Stop {run.StopNumber} of 3 · {run.Points:N0} points");
    IReadOnlyList<FooterAction> ICompactView.Actions => Actions.ToArray();
}
