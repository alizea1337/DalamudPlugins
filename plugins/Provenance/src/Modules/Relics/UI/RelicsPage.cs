using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Appearance;
using Provenance.Core.Logic.Character;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Relics.Data;
using Provenance.Modules.Relics.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.UI;

internal sealed class RelicsPage(CoreContext core, RelicObserver observer) : Page(core)
{
    private static readonly uint[] Jobs = [.. ClassJobs.Crafters, .. ClassJobs.Gatherers];
    private RelicSettings Settings => Config.Relics;

    public override string Title => L("Relics");
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Tools;

    public override void Draw()
    {
        if (Plans.Catalog is { } catalog && catalog.FindPart<RelicCatalogue>() == null)
        {
            if (!Ui.Collecting)
                Ui.Heading(Title, L("The relic data couldn’t be read after a game update. Only the Relics page is unavailable."));
            return;
        }
        var width = MathF.Min(ImGui.GetContentRegionAvail().X, 760 * Ui.S);
        Ui.Heading(Title, L("Tick a class to see its next tool and what you still need. This page only shows your progress."));
        Ui.BeginCard(width: width);
        using (Ui.Section(L("Splendorous tools (level 90)")))
        {
            if (!Ui.Collecting) DrawClasses();
        }
        Ui.EndCard();

        if (!Ui.Collecting)
        {
            if (Jobs.Any(Settings.Classes.Contains)) DrawProgress(width);
            Ui.Wrapped(L("Skysteel tools (level 80) and older tools are not supported yet."), Palette.TextMuted, width);
            ImGui.Dummy(new Vector2(0, 4 * Ui.S));
        }

        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(L("Settings"));
        var allow = Settings.AllowBuyBack;
        if (Ui.Checkbox(L("Allow buy-back"), ref allow,
            L("Buy-back isn’t supported for Splendorous tools yet. This only saves your preference. Provenance won’t buy anything.")))
        {
            Settings.AllowBuyBack = allow;
            Config.Save();
        }
        Ui.EndCard();
    }

    private void DrawClasses()
    {
        // Fit whole labels at the player's text size. Start the gatherers on their own row.
        var gap = 10 * Ui.S;
        var width = Ui.CardInnerWidth;
        int columns;
        using (Ui.F.Body.Push())
        {
            var widest = Jobs.Max(job => ImGui.CalcTextSize(SettingRows.JobName(job)).X) + 30 * Ui.S;
            columns = Math.Clamp((int)((width + gap) / (widest + gap)), 1, 4);
        }
        var cell = (width - (columns - 1) * gap) / columns / Ui.S;
        DrawGroup(ClassJobs.Crafters);
        DrawGroup(ClassJobs.Gatherers);

        void DrawGroup(uint[] jobs)
        {
            for (var i = 0; i < jobs.Length; i++)
            {
                if (i % columns != 0) ImGui.SameLine(0, gap);
                var job = jobs[i];
                var ticked = Settings.Classes.Contains(job);
                if (!Ui.Checkbox(SettingRows.JobName(job), ref ticked, search: false, width: cell)) continue;
                if (ticked) Settings.Classes.Add(job);
                else Settings.Classes.RemoveAll(id => id == job);
                observer.SelectionChanged();
                Config.Save();
            }
        }
    }

    private void DrawProgress(float width)
    {
        if (Plans.LoadError != null) Ui.Wrapped(L("The tool data couldn’t be read."), Palette.Text, width);
        else if (observer.Failed) Ui.Wrapped(L("Your tool progress couldn’t be read. Reopen the Relics page to try again."), Palette.Text, width);
        else if (!observer.LoggedIn) Ui.Wrapped(L("Log in to see your tools."), Palette.TextMuted, width);
        else if (Plans.Catalog is not { } catalog || observer.Latest(Environment.TickCount64) is not { } snapshot)
            Ui.Wrapped(L("Reading your journal and tools…"), Palette.TextMuted, width);
        else
        {
            var relics = catalog.Part<RelicCatalogue>();
            Ui.BeginCard(width: width);
            using (Ui.F.Strong.Push()) Ui.Text(L("Next upgrades"));
            Ui.Wrapped(L("Each class is checked separately against the same stock and scrips. Estimates assume the highest collectability rewards."));
            foreach (var (id, takenBy) in snapshot.AcceptedUpgrades)
            {
                // A matching stage already reports the journal entry under its class below.
                if (snapshot.Classes.Values.Any(status => status.Next?.Stage.Quest == id)) continue;
                var name = relics.Quests[id].Name;
                Line(FontAwesomeIcon.Scroll, Palette.TextMuted, takenBy is >= 8 and <= 18
                    ? L($"You took \"{name}\" as {SettingRows.JobName(takenBy)}.")
                    : L($"\"{name}\" is in your journal. Check which class took it."));
            }
            foreach (var (job, status) in snapshot.Classes)
            {
                ImGui.Dummy(new Vector2(0, 6 * Ui.S));
                using (Ui.F.Strong.Push()) Ui.Text(SettingRows.JobName(job));
                if (status.Complete)
                {
                    Line(FontAwesomeIcon.CheckCircle, Palette.Good, L($"All stages complete. You have {catalog.ItemName(relics.Lines[job].Stages[^1].Tool)}."));
                    continue;
                }
                if (status.Next is { } next)
                {
                    var stage = next.Stage;
                    Ui.Wrapped(L($"Stage {stage.Number} of {relics.Lines[job].Stages.Count} · {catalog.ItemName(stage.Tool)}"), Palette.Text);
                    var (quest, giver) = relics.Quests[stage.Quest];
                    if (snapshot.AcceptedUpgrades.TryGetValue(stage.Quest, out var takenBy) && takenBy == job)
                        Line(FontAwesomeIcon.Scroll, Palette.Good, L($"You’ve accepted \"{quest}\" on this class."));
                    if (status.ReadyToHandIn)
                        Line(FontAwesomeIcon.CheckCircle, Palette.Good, L($"You have the tool and components to give to {giver}."));
                }
                foreach (var reason in status.Missing) DrawReason(reason, catalog, relics);
            }
            Ui.EndCard();
        }
    }

    private static void DrawReason(RelicReason reason, GameCatalog catalog, RelicCatalogue relics)
    {
        switch (reason)
        {
            case RelicReason.InventoryUnknown:
                Line(FontAwesomeIcon.QuestionCircle, Palette.Warn, L("Your equipment, Armoury Chest or bags haven’t loaded yet. The next stage is unknown."));
                break;
            case RelicReason.StoryQuest story:
                var (name, giver) = relics.Quests[story.Quest];
                Line(FontAwesomeIcon.Lock, Palette.Warn, story.Accepted ? L($"Finish \"{name}\" in your journal.") : L($"Complete \"{name}\" from {giver}."));
                break;
            case RelicReason.BaseTool tool:
                var item = catalog.ItemName(tool.Item);
                Line(FontAwesomeIcon.BoxOpen, Palette.Warn, tool.FromCoffer
                    ? L($"Open {catalog.ItemName(relics.Coffer)} on this class for a free {item}.")
                    : L($"You need {item}. {relics.QuinnanaName} sells extra starting tools for scrips (price unknown)."));
                break;
            case RelicReason.PreviousTool previous:
                Line(FontAwesomeIcon.BoxOpen, Palette.Warn, L($"You need {catalog.ItemName(previous.Item)} for this upgrade."));
                break;
            case RelicReason.CheckStorage:
                Line(FontAwesomeIcon.QuestionCircle, Palette.Warn, L("Check your retainers and saddlebags for this class’s tool."));
                break;
            case RelicReason.StageQuest stage:
                var quest = relics.Quests[stage.Quest];
                Line(FontAwesomeIcon.Scroll, Palette.Warn, stage.AcceptedAs switch
                {
                    null => L($"Take \"{quest.Name}\" from {quest.Giver} on this class."),
                    < 8 or > 18 => L($"\"{quest.Name}\" is in your journal. Check which class took it."),
                    { } job => L($"You took \"{quest.Name}\" as {SettingRows.JobName(job)}. Finish it on that class first."),
                });
                break;
            case RelicReason.Component component:
                var need = component.Need;
                var held = need.Component.Quantity - need.ToHandIn;
                var convert = need.ToHandIn - need.ToProduce;
                var stock = L($"{catalog.ItemName(need.Component.Item)} · {held} of {need.Component.Quantity} on you.");
                var more = convert == 0 ? L($"You need {need.ToProduce} more.")
                    : need.ToProduce == 0 ? L($"Exchange your collectables with {relics.QuinnanaName} for the remaining {convert}.")
                    : L($"Your collectables are worth {convert}. You still need {need.ToProduce} more.");
                Line(FontAwesomeIcon.Box, Palette.TextMuted, $"{stock} {more}");
                break;
            case RelicReason.Bait bait:
                Line(FontAwesomeIcon.Fish, Palette.TextMuted, L($"You need at least {bait.Short} more × {catalog.ItemName(bait.Item)}. Allow extra bait for missed catches."));
                break;
            case RelicReason.CurrencyUnknown unknown:
                Line(FontAwesomeIcon.QuestionCircle, Palette.Warn, L($"Your balance of {catalog.ItemNamePlural(unknown.Currency)} hasn’t loaded yet."));
                break;
            case RelicReason.Scrips scrips:
                var currency = catalog.ItemNamePlural(scrips.Currency);
                if (scrips.SuppliesShort > 0)
                    Line(FontAwesomeIcon.Coins, Palette.Warn, L($"You need about {scrips.SuppliesShort:N0} more {currency} for supplies."));
                break;
        }
    }

    private static void Line(FontAwesomeIcon icon, Vector4 colour, string text)
    {
        if (ThemeColors.Contrast(Palette.Rgb(colour), Palette.Rgb(Palette.Surface)) < ThemeColors.VisibleContrast)
            colour = Palette.Text;
        Ui.Icon(icon, colour, small: true);
        ImGui.SameLine(0, 8 * Ui.S);
        Ui.Wrapped(text, Palette.Text);
    }
}
