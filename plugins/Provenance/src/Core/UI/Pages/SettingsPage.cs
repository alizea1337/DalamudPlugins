using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Logic.Appearance;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI.Pages;

/// <summary>The settings pages in the sidebar, one per part of a run.</summary>
internal enum SettingsSection
{
    General,
    /// <summary>Interface scale, text size, tooltip size, colours, motion.</summary>
    Interface,
    Crafting,
    Gathering,
    Fishing,
    MonsterDrops,
    AfterOrder,
}

/// <summary>One of the settings pages; which one is fixed when it's created.</summary>
internal sealed class SettingsPage : Page
{
    private readonly SettingsSection section;

    public SettingsPage(CoreContext core, SettingsSection section) : base(core) => this.section = section;

    public override string Title => section switch
    {
        SettingsSection.General => L("General"),
        SettingsSection.Interface => L("Interface"),
        SettingsSection.Crafting => L("Crafting"),
        SettingsSection.Gathering => L("Gathering"),
        SettingsSection.Fishing => L("Fishing"),
        SettingsSection.MonsterDrops => L("Monster drops"),
        _ => L("After the order"),
    };

    public override FontAwesomeIcon Icon => section switch
    {
        SettingsSection.General => FontAwesomeIcon.SlidersH,
        SettingsSection.Interface => FontAwesomeIcon.Desktop,
        SettingsSection.Crafting => FontAwesomeIcon.Hammer,
        SettingsSection.Gathering => FontAwesomeIcon.Leaf,
        SettingsSection.Fishing => FontAwesomeIcon.Fish,
        SettingsSection.MonsterDrops => FontAwesomeIcon.Paw,
        _ => FontAwesomeIcon.Home,
    };

    public override (string Text, Vector4 Color)? Status => (L("Changes are saved as you make them"), Palette.TextFaint);

    private List<Game.Teleporter.Destination> aetherytes = new();
    private List<DropdownItem>? aetheryteItems;

    private void BellPicker()
    {
        var s = Ui.S;
        var id = Config.Run.BellAetheryte;
        var name = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>().GetRowOrDefault(id)?.PlaceName.ValueNullable?.Name.ExtractText() ?? L($"Aetheryte {id}");
        if (Ui.DropdownField("##bell", name, L("Pick an aetheryte"), 340 * s, FontAwesomeIcon.MapMarkerAlt))
        {
            aetherytes = Game.Teleporter.Unlocked().OrderBy(d => d.Name).ToList();
            // The zone, when the aetheryte's own name doesn't say it (Wineport: Eastern La Noscea).
            aetheryteItems = aetherytes.Select(d => new DropdownItem(d.Name, ZoneName(d.TerritoryId) is { } zone && zone != d.Name ? zone : null)).ToList();
        }
        var pick = Ui.DropdownList("##bell", aetheryteItems, aetherytes.FindIndex(d => d.AetheryteId == id), L("No aetheryte unlocked."));
        if (pick >= 0) { Config.Run.BellAetheryte = aetherytes[pick].AetheryteId; Config.Save(); }
    }

    private static string? ZoneName(uint territoryId)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territoryId)?.PlaceName.ValueNullable?.Name.ExtractText() is { Length: > 0 } n ? n : null;

    private static string[] AfterPlaces => new[] { L("Stay"), L("Where it started"), L("A saved place") };
    private static readonly AfterOrderPlace[] AfterPlaceValues = { AfterOrderPlace.Stay, AfterOrderPlace.WhereStarted, AfterOrderPlace.SavedPlace };

    /// <summary>Where to go once an order is finished: stay, back to the start, or the nearest place ticked on the Places page.</summary>
    private void DrawAfterOrder(float w)
    {
        var s = Ui.S;
        var a = Config.AfterOrder;
        Ui.Heading(L("After the order"), L("Where to go once an order is finished. A stopped run stays where it is."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        Ui.BeginCard(width: w);
        Ui.SettingRef where;
        using (var choice = Ui.Setting(L("Where to go"), string.Join(", ", AfterPlaces)))
        {
            where = choice.Ref;
            // The inn, home and crafting spot of before the Places page behave as Stay until "A saved place" is picked.
            var place = a.Place switch { AfterOrderPlace.WhereStarted => 1, AfterOrderPlace.SavedPlace => 2, _ => 0 };
            if (Ui.Segmented("##afterplace", AfterPlaces, ref place, 480 * s)) { a.Place = AfterPlaceValues[place]; Config.Save(); }
            ImGui.Dummy(new Vector2(0, 4 * s));
            switch (place)
            {
                case 0:
                    Ui.Wrapped(Workers.PlaceChooser.OldAfterOrder(Config)
                        ? L("The character stays wherever the last step ended. The inn or house picked before the Places page no longer applies: pick \"A saved place\" to go to one.")
                        : L("The character stays wherever the last step ended."), Palette.TextMuted);
                    break;
                case 1:
                    Ui.Wrapped(L("Teleports and walks back to the spot where you pressed Start. Started in an inn room: back into that inn."), Palette.TextMuted);
                    break;
                default:
                    var ticked = Config.Places.List.Count(p => p.AfterRun);
                    Ui.Wrapped(ticked == 0
                        ? L("No place is ticked \"Go here when a run ends\" yet: the run stays where it ends until one is.")
                        : ticked == 1 ? L($"Goes to the nearest of the place ticked \"Go here when a run ends\", one in the zone it's in first.")
                        : L($"Goes to the nearest of the {ticked} places ticked \"Go here when a run ends\", one in the zone it's in first."),
                        ticked == 0 ? Palette.Warn : Palette.TextMuted);
                    PlacesLink("##afterplaces");
                    break;
            }
        }
        using var afterCosmic = Ui.Reveal(a.Place is AfterOrderPlace.WhereStarted or AfterOrderPlace.SavedPlace, where);
        if (afterCosmic)
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            var cosmic = a.AfterCosmic;
            if (Ui.Checkbox(L("Also after Cosmic Exploration"), ref cosmic,
                    L("When the Cosmic Exploration loop finishes on its own (its goal, its time limit, the shopping list bought), it goes there too, after any cosmic fortunes it still draws. Stopping it yourself, or a problem, leaves you where you are.")))
            {
                a.AfterCosmic = cosmic;
                Config.Save();
            }
        }
        Ui.EndCard();
    }

    /// <summary>The way to the Places page from a setting that depends on it.</summary>
    private void PlacesLink(string id)
    {
        if (Ui.LinkButton(L("Places are managed on the Places page"), Palette.Accent, FontAwesomeIcon.MapMarkerAlt, null, id) && !Ui.Collecting) Go<PlacesPage>();
    }

    /// <summary>Where the run crafts: a short line, since the places have a page of their own.</summary>
    private void DrawCraftingPlaces(float w)
    {
        var s = Ui.S;
        Ui.BeginCard(width: w);
        using (Ui.Section(L("Where the run crafts"), L("By default an order uses the nearest place ticked \"Craft here\", with places in this zone first. Choose crafting places and travel rules on the Places page.")))
        {
            ImGui.Dummy(new Vector2(0, 2 * s));
            PlacesLink("##craftplaces");
        }
        Ui.EndCard();
    }
    private static readonly int[] Percentages = { 75, 90, 100, 110, 125, 150 };
    private static List<DropdownItem> PercentageItems => Percentages
        .Select(p => new DropdownItem($"{p}%", p == 100 ? L("default") : null)).ToList();

    /// <summary>A size in percent from a drop-down (interface scale, text size), its name over it and a hint under it.</summary>
    private void PercentPicker(string label, string hint, string id, int value, Action<int> set, FontAwesomeIcon icon)
    {
        var s = Ui.S;
        using var setting = Ui.Setting(label, hint);
        Ui.Text(label);
        var current = Array.IndexOf(Percentages, value);
        Ui.DropdownField(id, $"{value}%", L(L("Pick a size")), 220 * s, icon);
        var pick = Ui.DropdownList(id, PercentageItems, current, "");
        if (pick >= 0) { set(Percentages[pick]); Config.Save(); }
        using (Ui.F.Small.Push()) Ui.Wrapped(hint, Palette.TextMuted);
    }

    /// <summary>How big the window and its text are, the tooltips, the colours, and motion.</summary>
    private void DrawInterface(float w)
    {
        var s = Ui.S;
        var win = Config.Window;
        Ui.Heading(L("Interface"), L("How big the window and its text are, its colours, the tooltips, and how much moves."));
        ImGui.Dummy(new Vector2(0, 2 * s));

        Ui.BeginCard(width: w);
        // The sharp fonts for a new size are being built meanwhile; the text is stretched to it until then.
        if (CardHeader(L("Size"), win.Scale != 100 || win.TextScale != 100 || win.TooltipSize != TooltipSize.Normal || !Context.Main.AtDefaultSize,
                L("Interface scale and text size back to 100%, tooltips to Normal, and the window to its first size. Colours and Reduce motion stay as they are."),
                "##resetinterface", Ui.F.Building ? L("sharpening the text…") : null))
        {
            win.Scale = 100;
            win.TextScale = 100;
            win.TooltipSize = TooltipSize.Normal;
            Context.Main.ResetSize();
            Config.Save();
        }
        ImGui.Dummy(new Vector2(0, 2 * s));
        PercentPicker(L("Interface scale"), L("Spacing, buttons, icons and the window itself, on top of Dalamud's own scale. The text keeps its own size."),
            "##uiscale", win.Scale, v => win.Scale = v, FontAwesomeIcon.ExpandArrowsAlt);
        ImGui.Dummy(new Vector2(0, 4 * s));
        PercentPicker(L("Text size"), L("All the text in the window: item names, page names, headings and buttons."),
            "##textscale", win.TextScale, v => win.TextScale = v, FontAwesomeIcon.Font);
        ImGui.Dummy(new Vector2(0, 4 * s));
        SettingRows.TooltipSizePicker(Context);
        Ui.EndCard();

        DrawColors(w);

        Ui.BeginCard(width: w);
        SettingRows.Language(Context);
        Ui.EndCard();

        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(L("Motion"));
        SettingRows.ReduceMotion(Context);
        Ui.EndCard();
    }

    /// <summary>A card's title, with "Reset to defaults" on its right while there's something to reset.</summary>
    /// <param name="note">Small muted text after the title.</param>
    /// <returns>True when the reset is clicked.</returns>
    private static bool CardHeader(string title, bool canReset, string resetTooltip, string resetId, string? note = null)
    {
        var s = Ui.S;
        var resetLabel = L("Reset to defaults");
        var resetSize = Ui.LinkButtonSize(resetLabel, FontAwesomeIcon.Undo);
        var head = ImGui.GetCursorScreenPos();
        using (Ui.F.Strong.Push())
        {
            ImGui.SetCursorScreenPos(head + new Vector2(0, MathF.Max(0, (resetSize.Y - ImGui.GetTextLineHeight()) / 2)));
            Ui.Text(title);
        }
        if (note != null)
        {
            ImGui.SameLine(0, 10 * s);
            using (Ui.F.Small.Push()) Ui.Muted(note);
        }
        var below = ImGui.GetCursorScreenPos();
        var reset = false;
        if (canReset)
        {
            ImGui.SetCursorScreenPos(new Vector2(head.X + Ui.CardInnerWidth - resetSize.X, head.Y));
            reset = Ui.LinkButton(resetLabel, Palette.TextMuted, FontAwesomeIcon.Undo, resetTooltip, resetId);
        }
        ImGui.SetCursorScreenPos(new Vector2(head.X, MathF.Max(below.Y, head.Y + resetSize.Y)));
        return reset;
    }

    // Swatches under each colour wheel. The accents are the plugin's own pastels (not the amber and coral that
    // mean warnings and problems); the greys come in matching sets, so a background and cards of one name fit.
    private static ColorSwatch[] AccentSwatches => new ColorSwatch[]
    {
        new(ThemeColors.Default.Accent, L("Sea Glass")), new(ThemeColors.PhoenixEmber.Accent, L("Phoenix Ember")), new(0x93C5F0, L("Sky")), new(0xB7A6F0, L("Lavender")),
        new(0xE3A9C8, L("Orchid")), new(0xE9A3B8, L("Rose")), new(0xF2B880, L("Peach")), new(0x9FD39A, L("Leaf")),
    };
    private static ColorSwatch[] BackgroundSwatches => new ColorSwatch[]
    {
        new(ThemeColors.Default.Window, L("Sea Glass")), new(ThemeColors.PhoenixEmber.Window, L("Phoenix Ember")), new(0x18181B, L("Graphite")), new(0x11141B, L("Ink")),
        new(0x1B1722, L("Plum")), new(0x141B1A, L("Pine")), new(0x1C1916, L("Mocha")),
    };
    private static ColorSwatch[] CardSwatches => new ColorSwatch[]
    {
        new(ThemeColors.Default.Surface, L("Sea Glass")), new(ThemeColors.PhoenixEmber.Surface, L("Phoenix Ember")), new(0x232327, L("Graphite")), new(0x191D27, L("Ink")),
        new(0x25202D, L("Plum")), new(0x1C2523, L("Pine")), new(0x27221E, L("Mocha")),
    };
    private static ColorSwatch[] TextSwatches => new ColorSwatch[]
    {
        new(ThemeColors.Default.Text, L("Sea Glass")), new(ThemeColors.PhoenixEmber.Text, L("Phoenix Ember")), new(0xF4F5F7, L("Bright white")), new(0xEFE8DC, L("Warm white")),
        new(0xD5DCE6, L("Soft grey")),
    };

    /// <summary>The four colours to pick, two by two, and a word when the text or the accent gets hard to see.</summary>
    private void DrawColors(float w)
    {
        var s = Ui.S;
        var window = Config.Window;
        var colors = window.ActiveColors();
        var defaults = window.ThemeDefaults();
        Ui.BeginCard(width: w);
        if (CardHeader(L("Colours"), !colors.Matches(defaults), L("Restore the four colours of this theme. Your other theme stays as it is."), "##resetcolors"))
        {
            colors.Reset(defaults);
            Config.Save();
        }
        var ember = window.SeaGlass == false;
        if (Ui.Checkbox(L("Use Phoenix Ember colours"), ref ember,
                L("Switch off to return to Sea Glass. Each theme remembers your colour choices.")))
        {
            window.SeaGlass = !ember;
            Config.Save();
        }
        ImGui.Dummy(new Vector2(0, 4 * s));

        var inner = Ui.CardInnerWidth;
        var columns = inner >= 460 * s ? 2 : 1;
        var gap = 24 * s;
        var colW = (inner - gap * (columns - 1)) / columns;
        var fieldW = MathF.Min(220 * s, colW);
        var origin = ImGui.GetCursorScreenPos();
        var y = origin.Y;
        var rowBottom = y;
        for (var i = 0; i < 4; i++)
        {
            var col = i % columns;
            if (col == 0 && i > 0) y = rowBottom + 12 * s;
            ImGui.SetCursorScreenPos(new Vector2(origin.X + col * (colW + gap), y));
            bool save;
            using (Ui.Group())
            save = i switch
            {
                0 => ColorCell(L("Accent"), L("Primary buttons, switches, the open page and progress."), "##accent", colors.Accent, v => colors.Accent = v,
                    defaults.Accent, AccentSwatches, fieldW, colW),
                1 => ColorCell(L("Background"), L("The window behind the cards."), "##background", colors.Background, v => colors.Background = v,
                    defaults.Window, BackgroundSwatches, fieldW, colW),
                2 => ColorCell(L("Cards"), L("Cards, the sidebar and the bottom bar. Fields and buttons are a shade of it."), "##cards", colors.Cards, v => colors.Cards = v,
                    defaults.Surface, CardSwatches, fieldW, colW),
                _ => ColorCell(L("Text"), L("Muted text and hints are shades of it."), "##text", colors.Text, v => colors.Text = v,
                    defaults.Text, TextSwatches, fieldW, colW),
            };
            rowBottom = MathF.Max(rowBottom, ImGui.GetItemRectMax().Y);
            if (save) Config.Save();
        }
        ImGui.SetCursorScreenPos(new Vector2(origin.X, rowBottom));
        ImGui.Dummy(Vector2.Zero);

        // Picked freely, the text can end up too close to the cards or the background; say so, with the numbers.
        var onCards = ThemeColors.Contrast(colors.Text, colors.Cards);
        var onBackground = ThemeColors.Contrast(colors.Text, colors.Background);
        var accent = ThemeColors.Contrast(colors.Accent, colors.Cards);
        string? warning = null;
        if (Math.Min(onCards, onBackground) < ThemeColors.ReadableContrast)
            warning = onCards <= onBackground
                ? L($"The text is hard to read on the cards: contrast {onCards:0.0}:1, where 4.5:1 or more reads well.")
                : L($"The text is hard to read on the background: contrast {onBackground:0.0}:1, where 4.5:1 or more reads well.");
        else if (accent < ThemeColors.VisibleContrast)
            warning = L($"The accent is hard to see on the cards: contrast {accent:0.0}:1, where 3:1 or more stands out.");
        if (warning != null)
        {
            ImGui.Dummy(new Vector2(0, 2 * s));
            Ui.Icon(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, small: true);
            ImGui.SameLine(0, 8 * s);
            Ui.Wrapped(warning, Palette.Warn);
        }
        Ui.EndCard();
    }

    /// <summary>One colour: its name, the field with the wheel, and what it colours.</summary>
    /// <returns>True when the change is done and worth saving.</returns>
    private static bool ColorCell(string label, string hint, string id, uint value, Action<uint> set, uint fallback, ColorSwatch[] swatches, float fieldW, float colW)
    {
        using var setting = Ui.Setting(L($"{label} colour"), hint);
        Ui.Text(label);
        var picked = value;
        var save = Ui.ColorField(id, ref picked, fallback, fieldW, swatches);
        if (picked != value) set(picked);
        using (Ui.F.Small.Push()) Ui.Wrapped(hint, Palette.TextMuted, colW);
        return save;
    }

    /// <summary>Combat job for monster drops (jobs with a saved gearset), the chocobo, and when to heal.</summary>
    private void DrawCombat(float w)
    {
        var s = Ui.S;
        var c = Config.Combat;
        Ui.Heading(L("Monster drops"), L("Items only monsters drop are farmed with a basic combo on the job picked here, in its highest item level gearset. One monster at a time; whatever attacks you is fought first."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        Ui.BeginCard(width: w);
        SettingRows.CombatJob(Context);
        ImGui.Dummy(new Vector2(0, 2 * s));
        SettingRows.Chocobo(Context);
        ImGui.Dummy(new Vector2(0, 2 * s));
        var heal = c.HealBelow;
        if (Ui.SliderSetting(L("Heal below"), "##healbelow", ref heal, 10, 90, L("%d%% health"),
                L("The job's own heal (or Second Wind, or Rampart for tanks) when health drops under this.")))
        { c.HealBelow = heal; Config.Save(); }
        Ui.EndCard();
    }

    /// <summary>Rod fishing and spearfishing in a run: buying bait, the Versatile Lure stand-in, buffs and cordials, fish windows, by-catch.</summary>
    private void DrawFishing(float w)
    {
        var s = Ui.S;
        var f = Config.Fishing;
        Ui.Heading(L("Fishing"), L("Fish are caught from recorded places to stand, with the bait each one bites on. Only the fish the order needs, and the ones that lead to them (mooching, Fisher's Intuition), are hooked; anything else is let go."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        Ui.BeginCard(width: w);
        var v = f.BuyBait;
        if (Ui.Checkbox(L("Buy bait"), ref v, L("Buys the bait each fish needs before fishing: from a gil vendor (up to the vendor price cap under General), or at a scrip exchange when only that sells it, with your scrips or ones the run earns first. More from a gil vendor if it runs out during the run."))) { f.BuyBait = v; Changed(); }
        using (var buying = Ui.Reveal(f.BuyBait, Ui.Last))
        {
            if (buying)
            {
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * s);
                var spareHint = L("per kind, on top of what the catches need");
                using (Ui.Setting(L("Spare bait"), spareHint, label: true))
                {
                    var spare = f.SpareBait;
                    ImGui.SetNextItemWidth(160 * s);
                    if (ImGui.InputInt("##sparebait", ref spare, 5, 20)) { f.SpareBait = Math.Clamp(spare, 0, 999); Changed(); }
                    ImGui.SameLine(0, 10 * s);
                    ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 6 * s);
                    Ui.Muted(spareHint);
                }
            }
        }
        v = f.VersatileLureFallback;
        if (Ui.Checkbox(L("Versatile Lure when the bait can't be bought"), ref v, L("Some bait has to be crafted, or is sold for scrips you don't have and the run won't earn. With this on, those fish are caught with Versatile Lure from Limsa Lominsa Lower Decks instead: every fish there bites on it, so the one you want comes much more slowly. Off: that bait has to be in your bags."))) { f.VersatileLureFallback = v; Changed(); }
        v = f.UseBuffs;
        if (Ui.Checkbox(L("Use fishing buffs"), ref v, L("Patience, Prize Catch, Makeshift Bait, Chum, Surface Slap and Identical Cast, when the catch needs them and there's GP. Lures are always used for fish that only come to a lure, and Mooch II and Thaliak's Favor whenever a catch needs them."))) { f.UseBuffs = v; Config.Save(); }
        SettingRows.FishingCordials(Context);
        var lead = f.WindowLeadMinutes;
        if (Ui.SliderSetting(L("Be at the fishing hole"), "##fishlead", ref lead, 0, 30, L("%d min before"),
                L("Real minutes before a fish's time or weather window opens. Catching the fish for Fisher's Intuition comes on top. Crafting while waiting stops at the longer of this and \"Back to gathering\" under Gathering.")))
        { f.WindowLeadMinutes = lead; Config.Save(); }
        ImGui.Dummy(new Vector2(0, 4 * s));
        v = f.DiscardByCatch;
        if (Ui.Checkbox(L("Throw away fish caught on the side"), ref v, L("Fish the order doesn't need are kept while fishing and thrown away once gathering is done: main bags only, never anything the order uses, never what you had before."))) { f.DiscardByCatch = v; Config.Save(); }
        v = f.FishForReduction;
        if (Ui.Checkbox(L("Fish for aetherial reduction"), ref v, L("Many items from aetherial reduction come from a fish as well as from gathered collectables. Off by default, because fishing can take hours of bad luck and the plan can't tell how long it will take; gathering can be planned. On: the run also fishes for them, with their bait, while no node of theirs is up; fish that only bite in a time window or weather are left out. Off: only gathered collectables are reduced, and the run waits for their nodes (crafting meanwhile); an item that only comes from fish is then one to get yourself."))) { f.FishForReduction = v; Changed(); }
        v = f.FishForScrips;
        if (Ui.Checkbox(L("Fish for collectable scrips"), ref v, L("When \"Earn scrips when short\" is on, collectable fish may be among the ways to earn scrips. Off by default: it is untested and fishing can take a long time."))) { f.FishForScrips = v; Config.Save(); Plans.Invalidate(); }
        v = f.ShowFishTimer;
        if (Ui.Checkbox(L("Show the fish timer"), ref v, L("While you fish, by hand or in a run, a small window lists the fish at the spot with when each one bites, its tug and hookset, and the time since your cast. Drag it where you like."))) { f.ShowFishTimer = v; Config.Save(); }
        Ui.EndCard();
    }

    public override void Draw()
    {
        var w = MathF.Min(ImGui.GetContentRegionAvail().X, 720 * Ui.S);
        switch (section)
        {
            case SettingsSection.General: DrawGeneral(w); break;
            case SettingsSection.Interface: DrawInterface(w); break;
            case SettingsSection.Crafting: DrawCrafting(w); break;
            case SettingsSection.Gathering: DrawGathering(w); break;
            case SettingsSection.Fishing: DrawFishing(w); break;
            case SettingsSection.MonsterDrops: DrawCombat(w); break;
            default: DrawAfterOrder(w); break;
        }
    }

    /// <summary>Owned items, vendors, scrips, the summoning bell, the plugins a run needs, and the bug report.</summary>
    private void DrawGeneral(float w)
    {
        var s = Ui.S;
        Ui.Heading(L("General"), L("What a run counts as yours, what it may buy, and what it works with."));
        ImGui.Dummy(new Vector2(0, 2 * s));

        // Owned items
        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(L("Items you already have"));
        Ui.Wrapped(L("Owned items are used before anything is gathered, bought or crafted. Gear you wear or keep in the Armoury Chest only counts for ordered items, and only with the last box below ticked."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        var st = Config.Stock;
        var v = st.Inventory;
        if (Ui.Checkbox(L("Inventory and crystals"), ref v)) { st.Inventory = v; Changed(); }
        SettingRows.Saddlebag(Context);
        SettingRows.Retainers(Context);
        v = st.CountFinishedItems;
        if (Ui.Checkbox(L("Count ordered items I already have"), ref v, L("Off: ordered items are crafted or gathered in full, on top of what's already in your bags. Materials, and collectables for scrips, always use what you have."))) { st.CountFinishedItems = v; Changed(); }
        Ui.EndCard();

        // Vendors
        Ui.BeginCard(width: w);
        using (Ui.Section(L("Vendors"), L("Materials sold for gil are bought up to this price per item. Anything more expensive becomes an item to get yourself.")))
        {
            ImGui.Dummy(new Vector2(0, 2 * s));
            var price = (int)Config.Buying.VendorMaxPrice;
            ImGui.SetNextItemWidth(160 * s);
            if (ImGui.InputInt("##vendorcap", ref price, 100, 1000)) { Config.Buying.VendorMaxPrice = (uint)Math.Clamp(price, 0, 9_999_999); Changed(); }
            ImGui.SameLine(0, 10 * s);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 6 * s);
            Ui.Muted(Config.Buying.VendorMaxPrice == 0 ? L("gil per item, no limit") : L("gil per item"));
        }
        v = Config.Buying.PreferVendor;
        if (Ui.Checkbox(L("Buy instead of gathering when a vendor sells it"), ref v, L("Faster for common materials such as shards and basic ores."))) { Config.Buying.PreferVendor = v; Changed(); }
        Ui.EndCard();

        // Scrips
        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(L("Scrips"));
        Ui.Wrapped(L("Master books, folklore tomes and materials the order needs that are sold at a scrip exchange (white, purple or orange scrips) are bought there. When they cost more scrips than you have, the run can earn them first."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        var rs = Config.Run;
        v = rs.EarnScrips;
        if (Ui.Checkbox(L("Earn scrips when short"), ref v, L("Makes or gathers the quickest collectables your jobs can handle (fewest items for the scrips missing), turns them in at a collectable appraiser, buys what the order needs, then runs the order."))) { rs.EarnScrips = v; Config.Save(); Plans.Invalidate(); }
        Ui.EndCard();

        // Summoning bell
        Ui.BeginCard(width: w);
        using (Ui.Section(L("Summoning bell"), L("The run compares travel times to nearby bells, this aetheryte and bells seen in your own house or apartment. Pick an aetheryte with a bell nearby.")))
        {
            ImGui.Dummy(new Vector2(0, 2 * s));
            BellPicker();
        }
        Ui.EndCard();

        // Chat
        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(L("Chat and notices"));
        var updates = Config.ChatUpdates;
        if (Ui.Checkbox(L("Updates in the chat"), ref updates,
                L("Provenance's updates such as \"Run started\", \"Stopped.\" and \"Arrived.\" show in the chat. Errors, warnings and answers to /prov commands always show.")))
        { Config.ChatUpdates = updates; Changed(); }
        var versions = Config.NewVersionNotices;
        if (Ui.Checkbox(L("Tell me about new versions"), ref versions,
                L("When a new version of Provenance is out, a notice says so once, with what's new and a button to the plugin installer. Provenance looks for one when you log in and every 6 hours.")))
        { Config.NewVersionNotices = versions; Changed(); }
        Ui.EndCard();

        DrawBugReport(w);
        DrawTour(w);
    }

    /// <summary>Taking the first-time tour again: it covers the window from its welcome, with the settings as they are.</summary>
    private void DrawTour(float w)
    {
        var s = Ui.S;
        Ui.BeginCard(width: w);
        using (Ui.Section(L("Take the tour again"), L("A short walk through what Provenance needs and the settings that matter most. Your settings stay as they are until you change them.")))
        {
            ImGui.Dummy(new Vector2(0, 2 * s));
            // Not while a run goes: the tour would cover its page and its Stop button.
            var busy = Ui.Collecting ? null : Tour.TourView.Busy(Context);
            if (Ui.Button(L("Take the tour again"), Ui.Kind.Secondary, FontAwesomeIcon.Route, enabled: busy == null, tooltip: busy, id: "##tourrestart")
                && !Ui.Collecting)
            {
                Config.Tour!.Restart();
                Config.Save();
            }
        }
        Ui.EndCard();
    }

    /// <summary>The last copy of the bug report: when, how long, and whether the GitHub form was opened with it.</summary>
    private (DateTime At, int Lines, int Length, bool Opened, bool AsFile)? reportCopied;

    /// <summary>Copies what Provenance knows right now, to paste into a bug report.</summary>
    private void CopyBugReport(bool opened)
    {
        var (text, lines, length) = Data.BugReport.BuildCompressed(Context);
        // The GitHub form takes text; Discord gets a file under its own name (no "replace message.txt" question).
        var asFile = !opened && Game.ReportClipboard.Copy(text) != null;
        if (!asFile) ImGui.SetClipboardText(text);
        reportCopied = (DateTime.UtcNow, lines, length, opened, asFile);
    }

    private void DrawBugReport(float w)
    {
        var s = Ui.S;
        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(L("Bug report"));
        Ui.Wrapped(L("Copies what Provenance knows right now: the settings, the order and its plan, what the run is doing and its log, the gathering nodes around you and where you stand. Your character's name, world and retainers aren't in it. It's compressed into one block of letters, about seven times shorter, with nothing left out; paste all of it. Open on GitHub also opens a new bug report with the plugin and version filled in, to paste it into. Copy bug report puts the report on the clipboard as a file: paste it into Discord to attach it, or drop it on a GitHub issue."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        var lineStart = ImGui.GetCursorScreenPos().X;
        if (Ui.Button(L("Copy bug report"), Ui.Kind.Secondary, FontAwesomeIcon.Bug, id: "##bugreport"))
            CopyBugReport(opened: false);
        ImGui.SameLine(0, 8 * s);
        if (Ui.Button(L("Open on GitHub"), Ui.Kind.Secondary, FontAwesomeIcon.ExternalLinkAlt, id: "##bugreportgithub",
                tooltip: L("Copies the report and opens a new bug report on GitHub in your browser. Paste it into the \"Provenance bug report\" box there.")))
        {
            CopyBugReport(opened: true);
            Dalamud.Utility.Util.OpenLink(Data.BugReport.IssueFormUrl());
        }
        if (reportCopied is { } copied && DateTime.UtcNow - copied.At < TimeSpan.FromSeconds(copied.Opened ? 12 : 6))
        {
            var size = L($"{copied.Lines:N0} lines in {Data.BugReport.Size(copied.Length)}");
            var note = copied.Opened ? L($"Copied, {size}. Paste it into the page that just opened.")
                : copied.AsFile ? L($"Copied as a file, {size}. Paste it into Discord or drop it on a GitHub issue.") : L($"Copied, {size}");
            // Beside the buttons when it fits; on the line below when the card is narrow or the text large.
            var width = 18 * s + ImGui.CalcTextSize(note).X;
            if (ImGui.GetItemRectMax().X - lineStart + 12 * s + width <= Ui.CardInnerWidth)
            {
                ImGui.SameLine(0, 12 * s);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (34 * s - ImGui.GetTextLineHeight()) / 2);
            }
            else ImGui.Dummy(new Vector2(0, 2 * s));
            Ui.Icon(FontAwesomeIcon.Check, Palette.Accent, small: true);
            ImGui.SameLine(0, 6 * s);
            Ui.Text(note, Palette.Accent);
        }
        using (Ui.F.Small.Push())
            Ui.Wrapped(L("Copy it right when something goes wrong, while the run still shows it. In the middle of a run, /prov bugreport does the same without opening this page."), Palette.TextMuted);
        Ui.EndCard();
    }

    private void DrawCrafting(float w)
    {
        var s = Ui.S;
        Ui.Heading(L("Crafting"), L("Rotations come from Raphael and are worked out for your stats right before each recipe, with the food and medicine from the Character page."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        Ui.BeginCard(width: w);
        var cr = Config.Crafting;
        var v = cr.AimForHq;
        if (Ui.Checkbox(L("High quality by default"), ref v, L("New items in the order start with HQ on; switch it per item in Browse or on the plan. Crafted materials that go into an HQ item are made HQ too, unless your crafter is level 80 or higher and at least 10 levels above that recipe; everything else gets the fastest rotation."))) { cr.AimForHq = v; Config.Save(); }
        v = cr.UseSpecialistActions;
        if (Ui.Checkbox(L("Use specialist actions"), ref v, L("Heart and Soul and Quick Innovation, when a specialist soul is equipped."))) { cr.UseSpecialistActions = v; Config.Save(); }
        v = cr.ReactToConditions;
        if (Ui.Checkbox(L("Adapt to crafting conditions"), ref v,
                L("Raphael checks each step of every supported craft. If conditions change what the remaining actions can achieve, it can plan them again. It keeps a rotation that already reaches its target. Cosmic missions can also use Material Miracle."))) { cr.ReactToConditions = v; Config.Save(); }
        using (var adapting = Ui.Reveal(cr.ReactToConditions, Ui.Last))
        if (adapting)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * s);
            v = cr.AllowExpertRisk;
            if (Ui.Checkbox(L("Allow risky actions on expert recipes"), ref v,
                    L("When adapting to conditions, try actions that can fail if the planned rotation falls short on a difficult expert recipe. You can lose materials. Switch this off to use only actions with a guaranteed success rate."))) { cr.AllowExpertRisk = v; Config.Save(); }
        }
        v = cr.QuickSynthesisFarAbove;
        if (Ui.Checkbox(L("Use Quick Synthesis for normal-quality materials when far above the recipe"), ref v,
                L($"For crafts that need no quality, when your crafter is at least {Logic.Crafting.QuickSynthesis.LevelGap} levels above the recipe, has crafted it before and meets its recommended Craftsmanship. Only NQ materials go in and the results come out NQ. At least {Logic.Crafting.QuickSynthesis.MinBatch} crafts at a time."))) { cr.QuickSynthesisFarAbove = v; Config.Save(); }
        SettingRows.RepairBelow(Context);
        Ui.EndCard();
        DrawCraftingPlaces(w);
    }

    /// <summary>Timed nodes and waiting, extras, collectables, materia and reduction.</summary>
    private void DrawGathering(float w)
    {
        var s = Ui.S;
        Ui.Heading(L("Gathering"), L("When only timed nodes and fish with time or weather windows are left and none is open, the run crafts what it already has materials for and hands back to gathering or fishing shortly before the next window opens. For a timed node it first goes to where the node spawns."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        Ui.BeginCard(width: w);
        var rs = Config.Run;
        var nearby = rs.CrowdedSpotPlayers;
        if (Ui.SliderSetting(L("Offer another instance at crowded nodes"), "##crowdedPlayers", ref nearby, 0, 30,
                nearby == 0 ? L("off") : "%d", L("How many other players within 20 yalms of a regular gathering node trigger an offer. Use /prov instance to accept. Each zone gets at most one offer per hour.")))
        { rs.CrowdedSpotPlayers = nearby; Config.Save(); }
        var v = rs.CraftWhileWaiting;
        if (Ui.Checkbox(L("Craft while waiting for timed nodes and fish windows"), ref v)) { rs.CraftWhileWaiting = v; Config.Save(); }
        v = rs.TravelAhead;
        if (Ui.Checkbox(L("Go to the next timed node while waiting"), ref v, L("Changes to the gathering job and sets off at the time set under Back to gathering. During longer waits, the run can craft or wait by an aetheryte or at a saved crafting place."))) { rs.TravelAhead = v; Config.Save(); }
        v = rs.CheckNodesFromTheAir;
        if (Ui.Checkbox(L("Check nodes from the air"), ref v, L("On the way to a gathering spot, a spot with no node near it is skipped without landing there. Only counts once you are close enough to see the spot, and for timed nodes only after their time has come. Off: the run always goes to the spot first."))) { rs.CheckNodesFromTheAir = v; Config.Save(); }
        var lead = rs.TimedLeadMinutes;
        if (Ui.SliderSetting(L("Back to gathering"), "##lead", ref lead, 1, 10, L("%d min before"),
                L("Real minutes before a timed node or fish window opens; enough for the craft under way and the trip there. For fish, \"Be at the fishing hole\" under Fishing counts instead when it is longer.")))
        { rs.TimedLeadMinutes = lead; Config.Save(); }
        ImGui.Dummy(new Vector2(0, 4 * s));
        v = rs.DiscardExtras;
        if (Ui.Checkbox(L("Throw away extra gathered items"), ref v, L("A node is always gathered to the end, so the last one usually brings in a few more than the order needs. With this on, the run throws those away once gathering is done (normal quality only, never what you had before)."))) { rs.DiscardExtras = v; Config.Save(); }
        using (var discarding = Ui.Reveal(rs.DiscardExtras, Ui.Last))
        if (discarding)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * s);
            v = rs.DiscardTimedExtras;
            if (Ui.Checkbox(L("Also from timed nodes and rare fish"), ref v, L("Unspoiled, legendary and ephemeral nodes often bring in far more than the order needs. Rare fish are the ones that only bite at some hours or in some weather. Off keeps those extras."))) { rs.DiscardTimedExtras = v; Config.Save(); }
        }
        SettingRows.CollectableGp(Context);
        v = rs.KeepGpForTimedNodes;
        if (Ui.Checkbox(L("Keep GP for the next timed node"), ref v, L("While a timed node of the order opens within 15 minutes, regular nodes spend only the GP its best rotation won't need by then (counting the GP that comes back meanwhile). Waiting for GP and cordials for collectables are skipped meanwhile. Off spends GP as usual."))) { rs.KeepGpForTimedNodes = v; Config.Save(); }
        v = rs.ExtractMateria;
        if (Ui.Checkbox(L("Extract materia"), ref v, L("Extracts materia from gear at 100% spiritbond between gathering nodes, when the recipe changes or when crafting ends. Requires the materia extraction quest and leaves your free-slot limit intact."))) { rs.ExtractMateria = v; Config.Save(); }
        v = rs.ReduceCollectables;
        if (Ui.Checkbox(L("Reduce spare collectables"), ref v, L("When the bags run low on space, aetherially reduces collectables the order doesn't need. Never runs while a reducible collectable the order or the scrip earning needs is in the bags."))) { rs.ReduceCollectables = v; Config.Save(); }
        Ui.EndCard();
    }
}
