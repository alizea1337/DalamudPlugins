using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Text;
using Provenance.Core.Logic.Tour;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI.Tour;

/// <summary>The tour's steps: what each says, what it recommends, and the settings it shows (the pages' own code).</summary>
internal sealed partial class TourView
{
    public const string FaqUrl = "https://github.com/alizea1337/DalamudPlugins/blob/main/plugins/Provenance/docs/faq.md";

    /// <summary>One step: its title and line under it, its body, and (where it has some) its recommendations.</summary>
    /// <param name="UseRecommended">"Use recommended": the step's settings to the values tagged "Recommended"; null for none.</param>
    private sealed class StepInfo
    {
        private readonly Func<string> title, subtitle;
        private readonly Func<string?>? recommendTooltip;

        public StepInfo(Func<string> title, Func<string> subtitle, Action body, Func<string?>? recommendTooltip = null, Action? useRecommended = null)
        {
            this.title = title;
            this.subtitle = subtitle;
            Body = body;
            this.recommendTooltip = recommendTooltip;
            UseRecommended = useRecommended;
        }

        // Read when drawn, so a language picked during the tour shows at once.
        public string Title => title();
        public string Subtitle => subtitle();
        public Action Body { get; }
        public string? RecommendTooltip => recommendTooltip?.Invoke();
        public Action? UseRecommended { get; }
    }

    /// <summary>The steps, by <see cref="TourStep"/>; the welcome and the end draw themselves.</summary>
    private readonly StepInfo[] steps;

    private StepInfo[] Steps()
    {
        var c = core.Config;
        var list = new StepInfo[TourProgress.Count];
        list[(int)TourStep.Welcome] = new StepInfo(() => "", () => "", () => { });
        list[(int)TourStep.Plugins] = new StepInfo(() => L("What you need"),
            () => L("A few plugins get in a run's way. This list updates as you install, enable or switch them."),
            DrawPlugins, () => L("Turns on pausing YesAlready and TextAdvance while a run is going."),
            () => c.Security.PauseOtherPlugins = Recommended.PauseOtherPlugins);
        list[(int)TourStep.Character] = new StepInfo(() => L("Your character"),
            () => L("A run equips each job's best gearset, so Provenance needs to know them. Pick a combat job too, for monster drops."),
            DrawCharacter, () => L("Calls the chocobo in the attacker stance. The combat job is yours to pick."), () =>
            {
                c.Combat.Chocobo = Recommended.Chocobo;
                c.Combat.ChocoboStance = Recommended.ChocoboStance;
            });
        list[(int)TourStep.Places] = new StepInfo(() => L("Where the run crafts"),
            () => L("By default an order crafts at the nearest place you tick, with places in this zone first. Add one now, or keep crafting where it's safe."),
            DrawPlaces, () => L("Crafts where it's safe when a zone has no crafting place. Places are yours to add."), () =>
            {
                c.Places.WhenNoPlace = Recommended.WhenNoPlace;
                if (!c.Places.List.Any(p => p.CraftHere)) Tour.KeptSafeCrafting = true;
            });
        list[(int)TourStep.Supplies] = new StepInfo(() => L("Supplies"),
            () => L("What a run counts as yours, when it stops for bag space, when it repairs gear, and what it eats and drinks."),
            DrawSupplies, () => L($"Stops at {Recommended.MinFreeSlots} free slots, repairs gear below {Recommended.RepairBelow}% around crafts and between gathering points, counts the saddlebag and retainers, drinks cordials, and picks the best food and medicine at your stats once your character is checked."), () =>
            {
                c.Security.MinFreeSlots = Recommended.MinFreeSlots;
                c.Crafting.RepairBelow = Recommended.RepairBelow;
                c.Stock.Saddlebag = Recommended.Saddlebag;
                c.Stock.Retainers = Recommended.Retainers;
                (c.Run.WaitForCollectableGp, c.Run.SkipCollectableGpWait) = CollectableGpModes.Settings(Recommended.CollectableGp);
                c.Run.UseCordials = Recommended.GatheringCordials;
                c.Fishing.UseCordials = Recommended.FishingCordials;
                if (core.Main.Page<CharacterPage>() is not { } character) return;
                PickBest(character, ConsumableKind.Food, Discipline.Hand, c.Consumables.CraftFood);
                PickBest(character, ConsumableKind.Medicine, Discipline.Hand, c.Consumables.CraftMedicine);
                PickBest(character, ConsumableKind.Food, Discipline.Land, c.Consumables.GatherFood);
                PickBest(character, ConsumableKind.Medicine, Discipline.Land, c.Consumables.GatherMedicine);
            });
        list[(int)TourStep.Safety] = new StepInfo(() => L("Safety"), () => L("A run stops by itself when something looks wrong, and keeps to limits."),
            DrawSafety, () => $"{Capitalised(TourChecks.Join(TourChecks.SafetyWords(Recommended.Safety)))}; {Limits(Recommended.MaxGilPerRun, Recommended.MaxRunMinutes)}.", () => c.Security.UseRecommended());
        list[(int)TourStep.Interface] = new StepInfo(() => L("Interface"),
            () => L("How much the window moves, and how big its hover texts are. Size and colours are on the Interface page."),
            DrawInterface, () => L("Normal tooltips, and the window moving as it usually does."), () =>
            {
                c.Window.ReduceMotion = Recommended.ReduceMotion;
                c.Window.TooltipSize = SettingRows.RecommendedTooltipSize;
            });
        list[(int)TourStep.Done] = new StepInfo(() => "", () => "", () => { });
        return list;
    }

    private static string Capitalised(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>The recommended gil and time limits in words: "no gil or time limit" with neither.</summary>
    private static string Limits(int gil, int minutes)
    {
        if (gil <= 0 && minutes <= 0) return L("no gil or time limit");
        var gilPart = gil <= 0 ? L("no gil limit") : L($"a {gil:N0} gil limit");
        var timePart = TourChecks.TimeLimit(minutes);
        return L($"{gilPart} and {timePart}");
    }

    /// <summary>The best food or medicine at the character's stats, HQ where it comes HQ; nothing before the character is checked.</summary>
    private static void PickBest(CharacterPage character, ConsumableKind kind, Discipline d, ConsumableChoice choice)
    {
        if (character.Best(kind, d) is not { } best) return;
        choice.ItemId = best.ItemId;
        choice.Hq = best.CanBeHq;
    }

    /// <summary>A card's title, with a line under it.</summary>
    private static void CardTitle(string title, string? text = null)
    {
        using (Ui.F.Strong.Push()) Ui.Text(title);
        if (text != null) Ui.Wrapped(text);
        ImGui.Dummy(new Vector2(0, 2 * Ui.S));
    }

    // ------------------------------------------------------------------ what you need

    private void DrawPlugins()
    {
        var s = Ui.S;
        var w = columnWidth;
        var lines = TourChecks.PluginLines(TourFacts.Read(core));
        Ui.BeginCard(width: w);
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0) ImGui.Dummy(new Vector2(0, 4 * s));
            PluginRow(lines[i]);
        }
        Ui.EndCard();

        Ui.BeginCard(width: w);
        CardTitle(L("While a run is going"), L("YesAlready and TextAdvance answer the game's windows by themselves, including the ones a run is working with."));
        SettingRows.PauseOtherPlugins(core, tour: true);
        Ui.EndCard();
    }

    /// <summary>A tick or a cross in a tinted circle, the plugin's name and state, and a sentence on what it does.</summary>
    private static void PluginRow(PluginLine line)
    {
        var s = Ui.S;
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var d = 26 * s;
        var color = line.Ok ? Palette.Good : Palette.Danger;
        var center = start + new Vector2(d / 2, d / 2 - 2 * s);
        // The tick or cross fades over when the plugin's state changes.
        var ok = Ui.Fade(ImGui.GetID("##tourplugin" + line.Plugin), line.Ok ? 1f : 0f, 14f);
        dl.AddCircleFilled(center, d / 2, Palette.U32(Palette.WithAlpha(Palette.Mix(Palette.Danger, Palette.Good, ok), 0.16f)));
        using (Ui.F.IconSmall.Push())
        {
            foreach (var (icon, a, c) in new[] { (FontAwesomeIcon.Check, ok, Palette.Good), (FontAwesomeIcon.Times, 1f - ok, Palette.Danger) })
            {
                if (a < 0.01f) continue;
                var g = icon.ToIconString();
                dl.AddText(center - ImGui.CalcTextSize(g) / 2, Palette.U32(Palette.WithAlpha(c, a)), g);
            }
        }
        var x = start.X + d + 12 * s;
        ImGui.SetCursorScreenPos(new Vector2(x, start.Y));
        using (Ui.Group())
        {
            using (Ui.F.Strong.Push()) Ui.Text(line.Plugin);
            ImGui.SameLine(0, 10 * s);
            Ui.Text(line.State, line.Ok ? Palette.TextMuted : color);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6 * s);
            using (Ui.F.Small.Push()) Ui.Wrapped(line.Note, Palette.TextMuted);
        }
        ImGui.SetCursorScreenPos(new Vector2(start.X, MathF.Max(ImGui.GetItemRectMax().Y, start.Y + d) + 4 * s));
        ImGui.Dummy(Vector2.Zero);
    }

    // ------------------------------------------------------------------ your character

    private void DrawCharacter()
    {
        var s = Ui.S;
        var w = columnWidth;
        var page = core.Main.Page<CharacterPage>();
        var profile = core.Plans.Profile;

        Ui.BeginCard(width: w);
        CardTitle(L("Gearsets"), L("Check your crafting and gathering gearsets, stats and books here. To plan materia melds for a job, open Character after the tour."));
        if (!Services.ClientState.IsLoggedIn) Ui.Wrapped(L("Log in to check your character."), Palette.Warn);
        else if (page != null)
        {
            var ready = core.Plans.Catalog != null && !page.Checking;
            var label = page.Checking ? L("Checking") : profile == null ? L("Check character") : L("Check again");
            if (Ui.Button(label, profile == null ? Ui.Kind.Primary : Ui.Kind.Secondary, FontAwesomeIcon.UserCheck, enabled: ready,
                    tooltip: core.Plans.Catalog == null ? L("Still reading game data") : null, id: "##tourcheck"))
                page.Check();
            ImGui.SameLine(0, 12 * s);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (34 * s - ImGui.GetTextLineHeight()) / 2);
            if (profile == null) Ui.Text(L("Not checked yet"), Palette.Warn);
            else Ui.Text(L($"Checked {Words.Ago(profile.CheckedAtUtc)}"), Palette.TextMuted);
            if (page.CheckError is { } error) Ui.Wrapped(error, Palette.Danger);
        }
        if (profile != null)
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            JobRow(L("Crafters"), ClassJobs.Crafters, profile);
            JobRow(L("Gatherers"), ClassJobs.Gatherers, profile);
            using (Ui.F.Small.Push())
                Ui.Wrapped(L("A cross is a job you've unlocked with no gearset saved: save one in the game's gear set list, then check again."), Palette.TextMuted);
        }
        Ui.EndCard();

        Ui.BeginCard(width: w);
        CardTitle(L("Monster drops and battle dailies"),
            L("Items only monsters drop, and the allied societies' battle dailies, are fought on this job with a basic combo, in its best gearset."));
        SettingRows.CombatJob(core);
        ImGui.Dummy(new Vector2(0, 2 * s));
        SettingRows.Chocobo(core, tour: true);
        Ui.EndCard();
    }

    /// <summary>One chip per job: a tick with a gearset, a cross without one, a dash while not unlocked.</summary>
    private static void JobRow(string label, uint[] jobs, CharacterProfile profile)
    {
        var s = Ui.S;
        var labelW = 92 * s;
        var start = ImGui.GetCursorScreenPos();
        var inner = Ui.CardInnerWidth;
        using (Ui.F.Small.Push())
            ImGui.GetWindowDrawList().AddText(new Vector2(start.X, start.Y + (20 * s - ImGui.GetTextLineHeight()) / 2), Palette.U32(Palette.TextMuted), label);
        var x = start.X + labelW;
        var y = start.Y;
        foreach (var job in jobs)
        {
            var js = profile.Job(job);
            var abbr = ClassJobs.Abbreviation(job);
            var gearset = js == null || js.GearsetName.Length > 0 ? js?.GearsetName ?? "" : L($"Gearset {js.GearsetNumber}");
            var (color, icon, tip) = js == null || js.Level <= 0
                ? (Palette.TextFaint, FontAwesomeIcon.Minus, L("Not unlocked."))
                : js.Source == StatSource.None
                    ? (Palette.Danger, FontAwesomeIcon.Times, L("No gearset saved for this job."))
                    : (Palette.Good, FontAwesomeIcon.Check, L($"{gearset}, item level {js.ItemLevel}."));
            var cw = Ui.ChipWidth(abbr, icon);
            if (x + cw > start.X + inner && x > start.X + labelW) { x = start.X + labelW; y += 26 * s; }
            ImGui.SetCursorScreenPos(new Vector2(x, y));
            Ui.Chip(abbr, color, icon);
            Ui.Tooltip(tip);
            x += cw + 6 * s;
        }
        ImGui.SetCursorScreenPos(new Vector2(start.X, y + 28 * s));
        ImGui.Dummy(Vector2.Zero);
    }

    // ------------------------------------------------------------------ where the run crafts

    private void DrawPlaces()
    {
        var w = columnWidth;
        var c = core.Config;
        if (!c.Places.List.Any(p => p.CraftHere))
        {
            Ui.BeginCard(width: w);
            var kept = Tour.KeptSafeCrafting;
            if (Ui.Checkbox(L("Craft where it's safe for now"), ref kept,
                    L("No crafting place needed: the run crafts in a city, an inn room, a housing district or a house, or by an aetheryte. Places can be added later on the Places page."), search: false, tag: Ui.Recommendation(true, kept, true)))
            {
                Tour.KeptSafeCrafting = kept;
                Save();
            }
            Ui.EndCard();
        }
        // The page's own cards, without Go: that trip would move the character while the tour covers the window.
        core.Main.Page<PlacesPage>()?.DrawPlaces(w, tour: true);
    }

    // ------------------------------------------------------------------ supplies

    private void DrawSupplies()
    {
        var s = Ui.S;
        var w = columnWidth;

        Ui.BeginCard(width: w);
        CardTitle(L("Bags"), L("A run counts what's in your saddlebag and with your retainers as yours, and stops before the inventory is full."));
        SettingRows.FreeSlots(core, tour: true);
        ImGui.Dummy(new Vector2(0, 2 * s));
        SettingRows.Saddlebag(core, tour: true);
        SettingRows.Retainers(core, tour: true);
        Ui.EndCard();

        Ui.BeginCard(width: w);
        CardTitle(L("Gear"));
        SettingRows.RepairBelow(core, tour: true);
        Ui.EndCard();

        Ui.BeginCard(width: w);
        CardTitle(L("Food and medicine"), L("Used while crafting and while gathering. The lists mark the best three at your stats."));
        var character = core.Main.Page<CharacterPage>();
        if (core.Plans.Catalog == null) Ui.Wrapped(L("Still reading game data."), Palette.TextMuted);
        else if (character != null)
        {
            using (Ui.F.Small.Push()) Ui.Muted(L("Crafters"));
            character.FoodRow(Discipline.Hand, tour: true);
            using (Ui.F.Small.Push()) Ui.Muted(L("Gatherers"));
            character.FoodRow(Discipline.Land, tour: true);
            if (core.Plans.Profile == null)
                using (Ui.F.Small.Push())
                    Ui.Wrapped(L("Check your character on the step before to see which suit your stats best."), Palette.TextMuted);
        }
        Ui.EndCard();

        Ui.BeginCard(width: w);
        CardTitle(L("Cordials"), L("From your bags only: a run never buys them."));
        SettingRows.CollectableGp(core, tour: true);
        SettingRows.FishingCordials(core, tour: true);
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ safety

    private void DrawSafety()
    {
        var s = Ui.S;
        var w = columnWidth;
        var on = TourChecks.SafetyWords(TourFacts.Safety(core.Config.Security));
        // A first settings file: these were switched on for the player, as the recommended set. Replaying: what's on now.
        var recommended = TourChecks.Join(TourChecks.SafetyWords(Recommended.Safety));
        var onNow = TourChecks.Join(on);
        var text = Tour.SafetyDefaultsSet
            ? L($"Switched on for you as the recommended set: {recommended}. Change any of them below.")
            : on.Count > 0 ? L($"On now: {onNow}.") : L("None of the stops or limits is on.");
        var good = Tour.SafetyDefaultsSet || on.Count > 0;
        Ui.BeginCard(Palette.WithAlpha(good ? Palette.Good : Palette.Warn, 0.07f), width: w);
        Ui.Icon(good ? FontAwesomeIcon.ShieldAlt : FontAwesomeIcon.ExclamationTriangle, good ? Palette.Good : Palette.Warn, small: true);
        ImGui.SameLine(0, 10 * s);
        Ui.Wrapped(text, Palette.Text);
        Ui.EndCard();

        Ui.BeginCard(width: w);
        CardTitle(L("Stop everything"), L("While a run or the Cosmic loop works, any of these stops it at once. Your own teleports and your party never count."));
        SettingRows.Tripwire(core, tour: true);
        Ui.EndCard();

        Ui.BeginCard(width: w);
        CardTitle(L("Trades"), L("A trade window another player opens is cancelled straight away and noted in the run log and chat."));
        SettingRows.Trades(core, tour: true);
        Ui.EndCard();

        Ui.BeginCard(width: w);
        CardTitle(L("Limits for a run"), L("A run stops itself when it reaches one of these. 0 means no limit."));
        SettingRows.GilLimit(core, tour: true);
        SettingRows.TimeLimit(core, tour: true);
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ interface

    private void DrawInterface()
    {
        var s = Ui.S;
        Ui.BeginCard(width: columnWidth);
        SettingRows.ReduceMotion(core, tour: true);
        ImGui.Dummy(new Vector2(0, 4 * s));
        SettingRows.TooltipSizePicker(core, tour: true);
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ done

    private void DrawDone(double seconds)
    {
        var s = Ui.S;
        var w = columnWidth;
        var dl = ImGui.GetWindowDrawList();
        var reduce = Ui.ReduceMotion;
        var facts = TourFacts.Read(core);
        var missing = TourChecks.Missing(facts);

        // The tick, drawing itself in the middle of the column with its burst of light.
        var start = ImGui.GetCursorScreenPos();
        var radius = 30 * s;
        // Room above for the whole burst (see TourEffects.Tick), so none of it is cut off under the bar.
        var center = new Vector2(start.X + w / 2, start.Y + TourEffects.BurstReach * radius);
        var (stroke, alpha) = TourMotion.Tick(seconds, reduce);
        var (spread, burst) = TourMotion.Burst(seconds, reduce);
        tickCenter = center;
        tickRadius = radius;
        var gathering = Finale.Gathering;
        var since = Finale.Seconds;
        if (gathering)
        {
            // "Start using Provenance": the light draws in tight around the tick, brighter as it gathers.
            var g = TourFinale.GlowIn(since);
            TourEffects.SoftLight(dl, center, radius * (BurstGlowFrom - (BurstGlowFrom - 1.25f) * g), Palette.Accent, 0.1f + 0.24f * g);
            burst *= 1f - g;
        }
        TourEffects.Tick(dl, center, radius, gathering ? 1f : stroke, gathering ? 1f : alpha, spread, burst);
        ImGui.Dummy(new Vector2(w, (TourEffects.BurstReach + 1f) * radius + 22 * s));

        var title = missing.Count == 0 ? L("You're all set") : L("Nearly set");
        var sub = missing.Count == 0
            ? L("Everything important is in place. You can change any of it later in the settings.")
            : L("A few things are still missing, marked below. You can set them later on their pages.");
        var part = dl.VtxBuffer.Size;
        using (Ui.F.Title.Push()) Centered(title, Palette.Text, w);
        Gather(dl, part, 3, gathering, since);
        part = dl.VtxBuffer.Size;
        Centered(sub, Palette.TextMuted, w);
        Gather(dl, part, 2, gathering, since);
        ImGui.Dummy(new Vector2(0, 8 * s));

        part = dl.VtxBuffer.Size;
        Ui.BeginCard(width: w);
        var lines = TourChecks.Summary(facts);
        var column = 112 * s;
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0) ImGui.Dummy(new Vector2(0, 2 * s));
            SummaryRow(lines[i], column);
        }
        Ui.EndCard();
        Gather(dl, part, 1, gathering, since);

        part = dl.VtxBuffer.Size;
        Ui.BeginCard(width: w);
        Ui.Icon(FontAwesomeIcon.QuestionCircle, Palette.Accent, small: true);
        ImGui.SameLine(0, 10 * s);
        using (Ui.Group())
        {
            using (Ui.F.Strong.Push()) Ui.Text(L("Choosing your first expedition"));
            Ui.Wrapped(L("Open Expeditions for daily hand-ins, missing log entries and fishing voyages. The FAQ explains how to start each one."));
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() - 10 * s);
            if (Ui.LinkButton(L("Open the FAQ"), Palette.Accent, FontAwesomeIcon.ExternalLinkAlt, L("Opens the FAQ in your browser."), "##tourfaq"))
                Dalamud.Utility.Util.OpenLink(FaqUrl);
        }
        Ui.EndCard();
        Gather(dl, part, 0, gathering, since);
    }

    /// <summary>How wide the tick's light starts when it begins to gather in, in tick radii.</summary>
    private const float BurstGlowFrom = 2.3f;

    /// <summary>While the end gathers away: part <paramref name="index"/> (0 leaves first) lifting toward the tick and fading.</summary>
    private static void Gather(ImDrawListPtr dl, int first, int index, bool gathering, double seconds)
    {
        if (!gathering) return;
        var (alpha, lift) = TourFinale.Gather(seconds, index);
        TourEffects.Transform(dl, first, new Vector2(0, -lift * 12 * Ui.S), alpha);
    }

    private static void Centered(string text, Vector4 color, float width)
    {
        var tw = ImGui.CalcTextSize(text).X;
        if (tw > width)
        {
            Ui.Wrapped(text, color);
            return;
        }
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (width - tw) / 2);
        Ui.Text(text, color);
    }

    /// <summary>One part of the summary: its name in a column, then a tick, an amber mark or a quiet dash, and what it comes to.</summary>
    private static void SummaryRow(SummaryLine line, float column)
    {
        var s = Ui.S;
        var start = ImGui.GetCursorScreenPos();
        var (icon, color, text) = line.Tone switch
        {
            SummaryTone.Set => (FontAwesomeIcon.Check, Palette.Good, Palette.Text),
            SummaryTone.Missing => (FontAwesomeIcon.ExclamationTriangle, Palette.Warn, Palette.Warn),
            _ => (FontAwesomeIcon.Minus, Palette.TextFaint, Palette.TextMuted),
        };
        using (Ui.F.Strong.Push()) Ui.Text(line.Part);
        var isz = Ui.IconSize(icon, small: true);
        var dl = ImGui.GetWindowDrawList();
        using (Ui.F.IconSmall.Push())
            dl.AddText(new Vector2(start.X + column, start.Y + (ImGui.GetTextLineHeight() - isz.Y) / 2 + 1 * s), Palette.U32(color), icon.ToIconString());
        ImGui.SetCursorScreenPos(new Vector2(start.X + column + 22 * s, start.Y));
        Ui.Wrapped(line.Text, text);
        ImGui.SetCursorScreenPos(new Vector2(start.X, ImGui.GetItemRectMax().Y + 2 * s));
        ImGui.Dummy(Vector2.Zero);
    }
}
