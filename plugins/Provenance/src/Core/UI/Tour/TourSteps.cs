using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.SavedPlaces;
using Provenance.Core.Logic.Tour;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;

namespace Provenance.Core.UI.Tour;

/// <summary>The tour's steps: what each says, what it recommends, and the settings it shows (the pages' own code).</summary>
internal sealed partial class TourView
{
    public const string FaqUrl = "https://github.com/alizea1337/DalamudPlugins/blob/main/plugins/Provenance/docs/faq.md";

    private static string Title(TourStep step) => step switch
    {
        TourStep.Plugins => "What you need",
        TourStep.Character => "Your character",
        TourStep.Places => "Where the run crafts",
        TourStep.Supplies => "Supplies",
        TourStep.Safety => "Safety",
        TourStep.Interface => "Interface",
        _ => "",
    };

    private static string Subtitle(TourStep step) => step switch
    {
        TourStep.Plugins => "A run moves with vnavmesh, and a few plugins get in its way. This list updates as you install, enable or switch them.",
        TourStep.Character => "A run equips each job's best gearset, so Provenance needs to know them. Pick a combat job too, for monster drops.",
        TourStep.Places => "A run crafts at the nearest place you tick, or somewhere safe from monsters when there's none. Add one now, or keep crafting where it's safe.",
        TourStep.Supplies => "What a run counts as yours, when it stops for bag space, how it keeps your gear repaired, and what it eats and drinks.",
        TourStep.Safety => "A run stops by itself when something looks wrong, and keeps to limits.",
        TourStep.Interface => "How much the window moves, and how big its hover texts are. Size and colours are on the Interface page.",
        _ => "",
    };

    private static bool HasRecommendations(TourStep step) => step is TourStep.Plugins or TourStep.Character or TourStep.Places
        or TourStep.Supplies or TourStep.Safety or TourStep.Interface;

    private static string RecommendTooltip(TourStep step) => step switch
    {
        TourStep.Plugins => "Turns on pausing YesAlready and TextAdvance while a run is going.",
        TourStep.Character => "Calls the chocobo in the attacker stance. The combat job is yours to pick.",
        TourStep.Places => "Crafts where it's safe when a zone has no crafting place. Places are yours to add.",
        TourStep.Supplies => $"Stops at {Recommended.MinFreeSlots} free slots, repairs below {Recommended.RepairBelow}%, counts the saddlebag and retainers, "
                             + "drinks cordials, and picks the best food and medicine at your stats once your character is checked.",
        TourStep.Safety => $"Stops when the character is moved, a game master is around or a hidden player is within {Recommended.NearbyYalms} yalms, "
                           + "refuses trade requests during runs, and sets no gil or time limit.",
        _ => "Normal tooltips, and the window moving as it usually does.",
    };

    /// <summary>"Use recommended" on a step: the step's settings to the values tagged "Recommended".</summary>
    private void UseRecommended(TourStep step)
    {
        var c = core.Config;
        switch (step)
        {
            case TourStep.Plugins:
                c.Security.PauseOtherPlugins = Recommended.PauseOtherPlugins;
                break;
            case TourStep.Character:
                c.Combat.Chocobo = Recommended.Chocobo;
                c.Combat.ChocoboStance = Recommended.ChocoboStance;
                break;
            case TourStep.Places:
                c.Places.WhenNoPlace = NoPlaceRule.CraftWhereSafe;
                if (!c.Places.List.Any(p => p.CraftHere)) Tour.KeptSafeCrafting = true;
                break;
            case TourStep.Supplies:
                c.Security.MinFreeSlots = Recommended.MinFreeSlots;
                c.Crafting.RepairBelow = Recommended.RepairBelow;
                c.Stock.Saddlebag = Recommended.Saddlebag;
                c.Stock.Retainers = Recommended.Retainers;
                c.Run.WaitForCollectableGp = Recommended.WaitForCollectableGp;
                c.Run.UseCordials = Recommended.GatheringCordials;
                c.Fishing.UseCordials = Recommended.FishingCordials;
                if (core.Main.Page<CharacterPage>() is { } character)
                {
                    PickBest(character, ConsumableKind.Food, Discipline.Hand, c.Consumables.CraftFood);
                    PickBest(character, ConsumableKind.Medicine, Discipline.Hand, c.Consumables.CraftMedicine);
                    PickBest(character, ConsumableKind.Food, Discipline.Land, c.Consumables.GatherFood);
                    PickBest(character, ConsumableKind.Medicine, Discipline.Land, c.Consumables.GatherMedicine);
                }
                break;
            case TourStep.Safety:
                c.Security.UseRecommended();
                break;
            case TourStep.Interface:
                c.Window.ReduceMotion = Recommended.ReduceMotion;
                c.Window.TooltipSize = SettingRows.RecommendedTooltipSize;
                break;
        }
        core.Changed();
    }

    /// <summary>The best food or medicine at the character's stats, HQ where it comes HQ; nothing before the character is checked.</summary>
    private static void PickBest(CharacterPage character, ConsumableKind kind, Discipline d, ConsumableChoice choice)
    {
        if (character.Best(kind, d) is not { } best) return;
        choice.ItemId = best.ItemId;
        choice.Hq = best.CanBeHq;
    }

    private void DrawStepBody(TourStep step)
    {
        switch (step)
        {
            case TourStep.Plugins: DrawPlugins(); break;
            case TourStep.Character: DrawCharacter(); break;
            case TourStep.Places: DrawPlaces(); break;
            case TourStep.Supplies: DrawSupplies(); break;
            case TourStep.Safety: DrawSafety(); break;
            case TourStep.Interface: DrawInterface(); break;
        }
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
        CardTitle("While a run is going", "YesAlready and TextAdvance answer the game's windows by themselves, including the ones a run is working with.");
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
        CardTitle("Gearsets", "The check reads each crafter's and gatherer's gearsets, stats and books, the same as the Character page.");
        if (!Services.ClientState.IsLoggedIn) Ui.Wrapped("Log in to check your character.", Palette.Warn);
        else if (page != null)
        {
            var ready = core.Plans.Catalog != null && !page.Checking;
            var label = page.Checking ? "Checking" : profile == null ? "Check character" : "Check again";
            if (Ui.Button(label, profile == null ? Ui.Kind.Primary : Ui.Kind.Secondary, FontAwesomeIcon.UserCheck, enabled: ready,
                    tooltip: core.Plans.Catalog == null ? "Still reading game data" : null, id: "##tourcheck"))
                page.Check();
            ImGui.SameLine(0, 12 * s);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (34 * s - ImGui.GetTextLineHeight()) / 2);
            if (profile == null) Ui.Text("Not checked yet", Palette.Warn);
            else Ui.Text("Checked " + Ago(profile.CheckedAtUtc), Palette.TextMuted);
            if (page.CheckError is { } error) Ui.Wrapped(error, Palette.Danger);
        }
        if (profile != null)
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            JobRow("Crafters", ClassJobs.Crafters, profile);
            JobRow("Gatherers", ClassJobs.Gatherers, profile);
            using (Ui.F.Small.Push())
                Ui.Wrapped("A cross is a job you've unlocked with no gearset saved: save one in the game's gear set list, then check again.", Palette.TextMuted);
        }
        Ui.EndCard();

        Ui.BeginCard(width: w);
        CardTitle("Monster drops and battle dailies",
            "Items only monsters drop, and the allied societies' battle dailies, are fought on this job with a basic combo, in its best gearset.");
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
            var (color, icon, tip) = js == null || js.Level <= 0
                ? (Palette.TextFaint, FontAwesomeIcon.Minus, "Not unlocked.")
                : js.Source == StatSource.None
                    ? (Palette.Danger, FontAwesomeIcon.Times, "No gearset saved for this job.")
                    : (Palette.Good, FontAwesomeIcon.Check, $"{(js.GearsetName.Length > 0 ? js.GearsetName : "Gearset " + js.GearsetNumber)}, item level {js.ItemLevel}.");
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

    private static string Ago(DateTime utc)
    {
        var span = DateTime.UtcNow - utc;
        if (span.TotalMinutes < 1) return "just now";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} min ago";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours} h ago";
        return utc.ToLocalTime().ToString("d MMM");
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
            if (Ui.Checkbox("Craft where it's safe for now", ref kept,
                    "No crafting place needed: the run crafts in a city, an inn room, a housing district or a house, or by an aetheryte. "
                    + "Places can be added later on the Places page.", search: false, tag: Ui.Recommendation(true, kept, true)))
            {
                Tour.KeptSafeCrafting = kept;
                Save();
            }
            Ui.EndCard();
        }
        core.Main.Page<PlacesPage>()?.DrawPlaces(w);
    }

    // ------------------------------------------------------------------ supplies

    private void DrawSupplies()
    {
        var s = Ui.S;
        var w = columnWidth;

        Ui.BeginCard(width: w);
        CardTitle("Bags", "A run counts what's in your saddlebag and with your retainers as yours, and stops before the inventory is full.");
        SettingRows.FreeSlots(core, tour: true);
        ImGui.Dummy(new Vector2(0, 2 * s));
        SettingRows.Saddlebag(core, tour: true);
        SettingRows.Retainers(core, tour: true);
        Ui.EndCard();

        Ui.BeginCard(width: w);
        CardTitle("Gear");
        SettingRows.RepairBelow(core, tour: true);
        Ui.EndCard();

        Ui.BeginCard(width: w);
        CardTitle("Food and medicine", "Used while crafting and while gathering. The lists mark the best three at your stats.");
        var character = core.Main.Page<CharacterPage>();
        if (core.Plans.Catalog == null) Ui.Wrapped("Still reading game data.", Palette.TextMuted);
        else if (character != null)
        {
            using (Ui.F.Small.Push()) Ui.Muted("Crafters");
            character.FoodRow(Discipline.Hand);
            using (Ui.F.Small.Push()) Ui.Muted("Gatherers");
            character.FoodRow(Discipline.Land);
            if (core.Plans.Profile == null)
                using (Ui.F.Small.Push())
                    Ui.Wrapped("Check your character on the step before to see which suit your stats best.", Palette.TextMuted);
        }
        Ui.EndCard();

        Ui.BeginCard(width: w);
        CardTitle("Cordials", "From your bags only: a run never buys them.");
        SettingRows.CollectableGp(core, tour: true);
        SettingRows.FishingCordials(core, tour: true);
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ safety

    private void DrawSafety()
    {
        var s = Ui.S;
        var w = columnWidth;
        var on = SafetyOn();
        Ui.BeginCard(Palette.WithAlpha(on.Count > 0 ? Palette.Good : Palette.Warn, 0.07f), width: w);
        Ui.Icon(on.Count > 0 ? FontAwesomeIcon.ShieldAlt : FontAwesomeIcon.ExclamationTriangle, on.Count > 0 ? Palette.Good : Palette.Warn, small: true);
        ImGui.SameLine(0, 10 * s);
        Ui.Wrapped(on.Count > 0 ? "On now: " + Join(on) + "." : "None of the stops or limits is on.", Palette.Text);
        Ui.EndCard();

        Ui.BeginCard(width: w);
        CardTitle("Stop everything", "While a run or the Cosmic loop works, any of these stops it at once. Your own teleports and your party never count.");
        SettingRows.Tripwire(core, tour: true);
        Ui.EndCard();

        Ui.BeginCard(width: w);
        CardTitle("Trades", "A trade window another player opens is cancelled straight away and noted in the run log and chat.");
        SettingRows.Trades(core, tour: true);
        Ui.EndCard();

        Ui.BeginCard(width: w);
        CardTitle("Limits for a run", "A run stops itself when it reaches one of these. 0 means no limit.");
        SettingRows.GilLimit(core, tour: true);
        SettingRows.TimeLimit(core, tour: true);
        Ui.EndCard();
    }

    /// <summary>The safety settings that are on, in plain words.</summary>
    private List<string> SafetyOn()
    {
        var sec = core.Config.Security;
        var stops = new List<string>();
        if (sec.StopWhenMoved) stops.Add("the character is moved");
        if (sec.StopForGameMaster) stops.Add("a game master is around");
        if (sec.StopWhenPlayerAppears) stops.Add("a player appears close by");
        if (sec.StopForHiddenPlayer) stops.Add("a hidden player is close by");
        var on = new List<string>();
        if (stops.Count > 0)
            on.Add("stop when " + Join(stops, " or ") + (sec.StopWhenPlayerAppears || sec.StopForHiddenPlayer ? $" (within {sec.NearbyYalms} yalms)" : ""));
        if (sec.DeclineTrades) on.Add(sec.TradesOnlyDuringRuns ? "refuse trade requests during runs" : "refuse trade requests");
        if (sec.MaxRunMinutes > 0)
            on.Add(sec.MaxRunMinutes % 60 == 0 ? $"a {sec.MaxRunMinutes / 60}-hour time limit" : $"a {sec.MaxRunMinutes}-minute time limit");
        if (sec.MaxGilPerRun > 0) on.Add($"a {sec.MaxGilPerRun:N0} gil limit");
        return on;
    }

    /// <summary>"a, b and c" (or "a, b or c").</summary>
    private static string Join(IReadOnlyList<string> parts, string last = " and ")
        => parts.Count <= 1 ? string.Join("", parts) : string.Join(", ", parts.Take(parts.Count - 1)) + last + parts[^1];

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
        var center = new Vector2(start.X + w / 2, start.Y + 8 * s + radius);
        var (stroke, alpha) = TourMotion.Tick(seconds, reduce);
        var (spread, burst) = TourMotion.Burst(seconds, reduce);
        TourEffects.Tick(dl, center, radius, stroke, alpha, spread, burst);
        ImGui.Dummy(new Vector2(w, radius * 2 + 22 * s));

        var title = missing.Count == 0 ? "You're all set" : "Nearly set";
        var sub = missing.Count == 0
            ? "Everything important is in place. You can change any of it later in the settings."
            : "A few things are still missing, marked below. You can set them later on their pages.";
        using (Ui.F.Title.Push()) Centered(title, Palette.Text, w);
        Centered(sub, Palette.TextMuted, w);
        ImGui.Dummy(new Vector2(0, 8 * s));

        Ui.BeginCard(width: w);
        var lines = TourChecks.Summary(facts);
        var column = 112 * s;
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0) ImGui.Dummy(new Vector2(0, 2 * s));
            SummaryRow(lines[i], column);
        }
        Ui.EndCard();

        Ui.BeginCard(width: w);
        Ui.Icon(FontAwesomeIcon.QuestionCircle, Palette.Accent, small: true);
        ImGui.SameLine(0, 10 * s);
        using (Ui.Group())
        {
            using (Ui.F.Strong.Push()) Ui.Text("Questions?");
            Ui.Wrapped("The FAQ explains what Provenance does, what it leaves to you, and why.");
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() - 10 * s);
            if (Ui.LinkButton("Open the FAQ", Palette.Accent, FontAwesomeIcon.ExternalLinkAlt, "Opens the FAQ in your browser.", "##tourfaq"))
                Dalamud.Utility.Util.OpenLink(FaqUrl);
        }
        Ui.EndCard();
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

    /// <summary>One part of the summary: its name in a column, then a tick, an amber mark or a quiet dot, and what it comes to.</summary>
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
        ImGui.SetCursorScreenPos(new Vector2(start.X + column, start.Y));
        var isz = Ui.IconSize(icon, small: true);
        var dl = ImGui.GetWindowDrawList();
        using (Ui.F.IconSmall.Push())
        {
            dl.AddText(new Vector2(start.X + column, start.Y + (ImGui.GetTextLineHeight() - isz.Y) / 2 + 1 * s), Palette.U32(color), icon.ToIconString());
        }
        ImGui.SetCursorScreenPos(new Vector2(start.X + column + 22 * s, start.Y));
        Ui.Wrapped(line.Text, text);
        ImGui.SetCursorScreenPos(new Vector2(start.X, ImGui.GetItemRectMax().Y + 2 * s));
        ImGui.Dummy(Vector2.Zero);
    }
}
