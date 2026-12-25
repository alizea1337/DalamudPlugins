using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Game;
using Provenance.Core.Logic.SavedPlaces;
using Provenance.Core.UI.Theme;
using Provenance.Core.Workers;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI.Pages;

/// <summary>
/// The places a run crafts at and goes to when it ends: inn rooms, houses and apartments from the teleport list, and
/// spots saved where the character stood. Each has two ticks (what it's for), Go (the trip now, to watch it) and
/// Remove. Under them: adding a place, and what a run does in a zone with no crafting place.
/// <para>
/// Threads: Dalamud draws the window from its own draw event, outside the framework update, so nothing here reads the
/// game while drawing. What each place comes to, the teleport list's estates and the world come from
/// <see cref="PlaceWatch"/> (read on the framework thread); saving a spot, Go, Stop, adding and removing run on the
/// framework thread (<c>RunOnFrameworkThread</c>), so the list never changes while a run reads it. The ticks only flip
/// a flag the run reads afresh.
/// </para>
/// </summary>
internal sealed class PlacesPage : Page
{
    private const float LabelColumn = 170f;
    private const float RowIcon = 34f;
    private static string[] Rules => new[] { L("Craft where it's safe"), L("Go to the nearest place") };

    private string spotName = "";
    private int spotRadius = (int)SavedPlace.DefaultRadius;
    /// <summary>What the last add or Go did: the text, whether it's a problem, and until when it shows.</summary>
    private (string Text, bool Problem, DateTime Until)? note;
    /// <summary>Remove was clicked once on this place: a second click within a few seconds removes it.</summary>
    private (int Id, DateTime Until)? removeArmed;
    private List<GameCatalogInns>? inns;
    private List<DropdownItem>? innItems;
    private List<Teleporter.Destination>? homes;
    private List<DropdownItem>? homeItems;

    private static void OnFramework(Action action) => Services.Framework.RunOnFrameworkThread(action);

    public PlacesPage(CoreContext core) : base(core) { }

    public override string Title => L("Places");
    public override FontAwesomeIcon Icon => FontAwesomeIcon.MapMarkedAlt;

    private List<SavedPlace> List => Config.Places.List;
    private PlaceTest Test => Context.PlaceTest;

    public override (string Text, Vector4 Color)? Status
    {
        get
        {
            if (Test.Running) return (L("Going to a place"), Palette.Accent);
            if (List.Count == 0) return (L("No places yet"), Palette.TextFaint);
            var craft = List.Count(p => p.CraftHere);
            return (List.Count == 1 ? L($"1 place, {craft} to craft at") : L($"{List.Count} places, {craft} to craft at"), Palette.TextFaint);
        }
    }

    public override void Draw()
    {
        var s = Ui.S;
        var w = MathF.Min(ImGui.GetContentRegionAvail().X, 760 * s);
        if (!Ui.Collecting)
        {
            Ui.Heading(L("Places"), L("Choose where the run crafts and where it goes when it ends. By default it picks the nearest ticked place by travel time, with places in this zone first. When several are about as near, it picks one at random."));
            ImGui.Dummy(new Vector2(0, 2 * s));
            DrawOldNote(w);
        }
        DrawPlaces(w);
    }

    /// <summary>Drawn in the tour: Go is off there (its trip would move the character while the tour covers the window).</summary>
    private bool inTour;

    /// <summary>The page under its heading: the places, adding one, and the rule for a zone with none (the tour shows it too, without Go).</summary>
    internal void DrawPlaces(float w, bool tour = false)
    {
        inTour = tour;
        // With nothing saved yet, adding comes first; after that the list is what the page is for.
        if (List.Count > 0 || Ui.Collecting) DrawList(w);
        DrawAdd(w);
        DrawRule(w);
    }

    /// <summary>
    /// Once, when the crafting spot or end-of-run place of before the Places page was set: they weren't moved here. Gone
    /// once a place is added, or dismissed.
    /// </summary>
    private void DrawOldNote(float w)
    {
        var places = Config.Places;
        if (places.OldPlacesNoteDismissed || List.Count > 0) return;
        if (!Config.CraftingSpot.IsSet && !PlaceChooser.OldAfterOrder(Config)) return;
        var s = Ui.S;
        Ui.BeginCard(width: w);
        Ui.Icon(FontAwesomeIcon.InfoCircle, Palette.TextMuted, small: true);
        ImGui.SameLine(0, 8 * s);
        Ui.Wrapped(L("Your earlier crafting spot and end-of-run place weren't moved here: add them again."), Palette.TextMuted);
        if (Ui.LinkButton(L("Dismiss"), Palette.TextMuted, null, null, "##oldplaces"))
        {
            places.OldPlacesNoteDismissed = true;
            Config.Save();
        }
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ the list

    private void DrawList(float w)
    {
        var s = Ui.S;
        Ui.BeginCard(width: w);
        using (Ui.Section(L("Your places"), L("Tick \"Craft here\" where the run may craft and \"Go here when a run ends\" where it may go afterwards. Go makes the trip now, the way a run would, so you can watch it."), small: true))
        {
            if (!Ui.Collecting)
            {
                ImGui.Dummy(new Vector2(0, 6 * s));
                var list = List.ToList();
                for (var i = 0; i < list.Count; i++)
                {
                    if (i > 0) Separator();
                    DrawPlace(list[i]);
                }
            }
        }
        Ui.EndCard();
    }

    private static void Separator()
    {
        var s = Ui.S;
        ImGui.Dummy(new Vector2(0, 6 * s));
        var p = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddLine(p + new Vector2(RowIcon * s + 12 * s, 0), p + new Vector2(Ui.CardInnerWidth, 0), Palette.U32(Palette.Line), 1 * s);
        ImGui.Dummy(new Vector2(0, 8 * s));
    }

    private void DrawPlace(SavedPlace p)
    {
        var s = Ui.S;
        var inner = Ui.CardInnerWidth;
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var state = Context.PlaceWatch.Last.GetValueOrDefault(p.Id);
        var why = state?.Why;
        var reachable = why == null;
        var mine = Test.PlaceId == p.Id;
        var going = mine && Test.Running;

        // The kind, in a tinted circle: accent while it can be reached, faint while it can't.
        var d = RowIcon * s;
        var tint = reachable ? Palette.Accent : Palette.TextFaint;
        var circle = start + new Vector2(d / 2, d / 2 + 2 * s);
        var pulse = going ? 0.18f + 0.1f * MathF.Sin((float)ImGui.GetTime() * 4f) : 0.16f;
        dl.AddCircleFilled(circle, d / 2, Palette.U32(Palette.WithAlpha(tint, pulse)));
        var icon = KindIcon(p.Kind);
        var isz = Ui.IconSize(icon, small: true);
        using (Ui.F.IconSmall.Push()) dl.AddText(circle - isz / 2, Palette.U32(tint), icon.ToIconString());

        // The buttons, from the right edge: Remove, then Go.
        var armed = removeArmed is { } r && r.Id == p.Id && DateTime.UtcNow < r.Until;
        var removeW = armed ? Ui.ButtonWidth(L("Remove?")) : 30 * s;
        var goLabel = going ? L("Stop") : L("Go");
        var goIcon = going ? FontAwesomeIcon.Stop : FontAwesomeIcon.Route;
        var goW = Ui.ButtonWidth(goLabel, goIcon);
        var right = start.X + inner;
        var buttonsY = start.Y + 3 * s;
        ImGui.SetCursorScreenPos(new Vector2(right - removeW, armed ? buttonsY : buttonsY + 2 * s));
        if (armed)
        {
            if (Ui.Button(L("Remove?"), Ui.Kind.Danger, id: "##placeremove" + p.Id)) Remove(p);
        }
        else if (Ui.IconButton("##placeremove" + p.Id, FontAwesomeIcon.TrashAlt, L("Remove this place"), Ui.Kind.Danger))
            removeArmed = (p.Id, DateTime.UtcNow.AddSeconds(3));
        ImGui.SetCursorScreenPos(new Vector2(right - removeW - 8 * s - goW, buttonsY));
        if (going)
        {
            if (Ui.Button(goLabel, Ui.Kind.Danger, goIcon, id: "##placego" + p.Id)) OnFramework(Test.Stop);
        }
        else
        {
            var goWhy = inTour ? L("Go works on the Places page, once the tour is over.") : Test.Blocked ? L("A run is going.") : Test.Running ? L("On the way to another place.") : why;
            if (Ui.Button(goLabel, Ui.Kind.Secondary, goIcon, enabled: goWhy == null,
                    tooltip: goWhy ?? L("Travels there now, the way a run would, so you can check that it gets there."), id: "##placego" + p.Id))
                Go(p);
        }
        var textRight = right - removeW - 8 * s - goW - 14 * s;

        // Name (and for a named place its kind and radius), then the zone and how far it is.
        var x = start.X + d + 12 * s;
        ImGui.SetCursorScreenPos(new Vector2(x, start.Y));
        using (Ui.Group())
        {
            using (Ui.F.Strong.Push()) Ui.Text(Ui.Fit(PlaceWords.Title(p), MathF.Max(60 * s, textRight - x)), reachable ? Palette.Text : Palette.TextMuted);
            var chips = new List<string>();
            if (p.Name.Trim().Length > 0) chips.Add(PlaceWords.KindName(p.Kind));
            if (p.HasPoint) chips.Add(Math.Abs(p.Radius - 1) < 0.01f ? L($"within {p.Radius:0.#} yalm") : L($"within {p.Radius:0.#} yalms"));
            foreach (var chip in chips)
            {
                if (ImGui.GetItemRectMax().X + 8 * s + Ui.ChipWidth(chip) > textRight) break;
                ImGui.SameLine(0, 8 * s);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 1 * s);
                Ui.Chip(chip, Palette.TextMuted);
            }
            using (Ui.F.Small.Push())
            {
                var zone = PlaceWords.Describe(p);
                var away = state == null || !reachable ? "" : state.There ? L("Here now") : Away(state.Seconds);
                var awayW = away.Length > 0 ? ImGui.CalcTextSize(away).X + 10 * s : 0;
                Ui.Text(Ui.Fit(zone, MathF.Max(60 * s, textRight - x - awayW)), Palette.TextMuted);
                if (away.Length > 0)
                {
                    ImGui.SameLine(0, 10 * s);
                    Ui.Text(away, state!.There ? Palette.Accent : Palette.TextFaint);
                }
            }
        }

        // Can't be reached right now: why, under the zone, in the warning colour.
        ImGui.SetCursorScreenPos(new Vector2(x, MathF.Max(ImGui.GetItemRectMax().Y, start.Y + d) + 4 * s));
        if (why != null)
        {
            using (Ui.Group())
            {
                Ui.Icon(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, small: true);
                ImGui.SameLine(0, 6 * s);
                using (Ui.F.Small.Push()) Ui.Wrapped(why, Palette.Warn);
            }
            ImGui.SetCursorScreenPos(new Vector2(x, ImGui.GetItemRectMax().Y + 4 * s));
        }

        // What it's for.
        ImGui.PushID(p.Id);
        var craft = p.CraftHere;
        if (Ui.Checkbox(L("Craft here"), ref craft, search: false, width: 150)) { p.CraftHere = craft; Config.Save(); }
        ImGui.SameLine(0, 0);
        ImGui.SetCursorScreenPos(new Vector2(x + 150 * s, ImGui.GetCursorScreenPos().Y));
        var after = p.AfterRun;
        if (Ui.Checkbox(L("Go here when a run ends"), ref after, search: false, width: 240)) { p.AfterRun = after; Config.Save(); }
        ImGui.PopID();

        // The trip from Go: what it does, or how it ended.
        if (mine && Test.Status.Length > 0)
        {
            ImGui.SetCursorScreenPos(new Vector2(x, ImGui.GetCursorScreenPos().Y + 2 * s));
            var color = going ? Palette.Accent : Test.Failed ? Palette.Warn : Palette.TextMuted;
            using (Ui.Group())
            {
                Ui.Icon(going ? FontAwesomeIcon.Route : Test.Failed ? FontAwesomeIcon.ExclamationTriangle : FontAwesomeIcon.CheckCircle, color, small: true);
                ImGui.SameLine(0, 6 * s);
                using (Ui.F.Small.Push()) Ui.Wrapped(Test.Status, going ? Palette.Text : color);
            }
        }
        ImGui.SetCursorScreenPos(new Vector2(start.X, ImGui.GetCursorScreenPos().Y));
    }

    private static FontAwesomeIcon KindIcon(PlaceKind kind) => kind switch
    {
        PlaceKind.InnRoom => FontAwesomeIcon.Bed,
        PlaceKind.House => FontAwesomeIcon.Home,
        PlaceKind.Apartment => FontAwesomeIcon.Building,
        _ => FontAwesomeIcon.MapMarkerAlt,
    };

    /// <summary>"about 40 s away", "about 3 min away".</summary>
    private static string Away(double seconds)
    {
        if (seconds < 5) return L("a few steps away");
        if (seconds < 60) return L($"about {Math.Round(seconds / 5) * 5:0} s away");
        return L($"about {Math.Max(1, Math.Round(seconds / 60)):0} min away");
    }

    /// <summary>Sets off for the place, on the framework thread (the trip reads the house and the character).</summary>
    private void Go(SavedPlace p)
    {
        if (Ui.Collecting) return;
        OnFramework(() =>
        {
            var problem = Test.Begin(p);
            if (problem != null) note = (problem, true, DateTime.UtcNow.AddSeconds(8));
        });
    }

    private void Remove(SavedPlace p)
    {
        removeArmed = null;
        OnFramework(() =>
        {
            Test.Forget(p.Id);
            List.Remove(p);
            Config.ForgetPlace(p.Id);
            Config.Save();
        });
    }

    // ------------------------------------------------------------------ adding

    private void DrawAdd(float w)
    {
        var s = Ui.S;
        Ui.BeginCard(width: w);
        using (Ui.Section(L("Add a place"), List.Count == 0 && !Ui.Collecting
                   ? L("No places yet. Pick an inn room or one of your houses, or stand somewhere and save the spot.")
                   : L("An inn room, a house or apartment, or the spot where you stand."), small: true))
        { }
        ImGui.Dummy(new Vector2(0, 6 * s));
        var fieldW = MathF.Min(380 * s, Ui.CardInnerWidth - LabelColumn * s);

        var innText = L("The cities' inn rooms. The run talks to the innkeeper and takes the room; one the innkeeper doesn't offer yet shows here once that's known.");
        using (Ui.Setting(L("Inn room"), innText))
        {
            Label(L("Inn room"));
            var catalog = Plans.Catalog;
            if (Ui.DropdownField("##placeinn", null, L("Pick an inn"), fieldW, FontAwesomeIcon.Bed))
            {
                inns = (catalog?.Inns ?? Array.Empty<Data.GameCatalog.Inn>())
                    .Select(i => new GameCatalogInns(i, List.Any(p => p.Kind == PlaceKind.InnRoom && !p.HasPoint && p.InnNpc == i.NpcId),
                        Context.PlaceWatch.InnClosed(i.NpcId))).ToList();
                innItems = inns.Select(i => new DropdownItem(i.Inn.City, i.Inn.NpcName, Disabled: i.Listed || i.Closed,
                    Tooltip: i.Closed ? L("The innkeeper didn't offer this room: it isn't open to you yet.") : i.Listed ? L("Already in your places.") : null)).ToList();
            }
            var pick = Ui.DropdownList("##placeinn", innItems, -1, L("No inns found in the game data."));
            if (pick >= 0 && inns != null && !inns[pick].Listed && !inns[pick].Closed) Add(PlaceCapture.FromInn(inns[pick].Inn), L($"Inn room in {inns[pick].Inn.City}"));
        }
        ImGui.Dummy(new Vector2(0, 6 * s));

        var homeText = L("Your house, your free company's, a shared house or your apartment, from the teleport list. The run teleports there, or walks if you're already close by, and goes in.");
        using (Ui.Setting(L("House or apartment"), homeText))
        {
            Label(L("House or apartment"));
            if (Ui.DropdownField("##placehome", null, L("Pick from your teleport list"), fieldW, FontAwesomeIcon.Home))
            {
                homes = Context.PlaceWatch.Homes.ToList();
                homeItems = homes.Select(h =>
                {
                    var listed = List.Any(p => p.IsHome && !p.HasPoint && PlaceCapture.Matches(p, h));
                    var chambers = PlaceCapture.IsChambers(h);
                    return new DropdownItem(h.Estate ?? h.Name, Disabled: listed || chambers,
                        Tooltip: chambers ? L("A run can't open private chambers yet; pick the free company house to craft in its main rooms.")
                            : listed ? L("Already in your places.") : null);
                }).ToList();
            }
            var pick = Ui.DropdownList("##placehome", homeItems, -1, L("No house or apartment in this character's teleport list."));
            if (pick >= 0 && homes != null && homeItems != null && !homeItems[pick].Disabled)
                Add(PlaceCapture.FromHome(homes[pick], Context.PlaceWatch.World), homes[pick].Estate ?? homes[pick].Name);
        }
        ImGui.Dummy(new Vector2(0, 6 * s));

        var spotText = L("Saves where you stand, inside a house or out in the world. The run stops anywhere within the distance picked, so it doesn't stand on the same spot every time.");
        using (Ui.Setting(L("This spot"), spotText))
        {
            Label(L("This spot"));
            var nameW = MathF.Max(120 * s, fieldW - 150 * s);
            ImGui.SetNextItemWidth(nameW);
            using (Ui.F.Body.Push()) ImGui.InputTextWithHint("##placename", L("Name it, e.g. Market bench"), ref spotName, 40);
            // The name field is in the body font, so it stands taller than a slider in the default font: give the
            // slider the same height so both sit on one line.
            var nameH = ImGui.GetItemRectSize().Y;
            var nameTop = ImGui.GetItemRectMin().Y;
            ImGui.SameLine(0, 10 * s);
            // SameLine goes back to the line's start, which Label left at its text, 7 px below the field's top.
            ImGui.SetCursorScreenPos(new Vector2(ImGui.GetCursorScreenPos().X, nameTop));
            ImGui.SetNextItemWidth(140 * s);
            var pad = ImGui.GetStyle().FramePadding;
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(pad.X, pad.Y + MathF.Max(0, (nameH - ImGui.GetFrameHeight()) / 2)));
            ImGui.SliderInt("##placeradius", ref spotRadius, 1, 10, spotRadius == 1 ? L("within 1 yalm") : L("within %d yalms"));
            ImGui.PopStyleVar();
            Ui.Tooltip(L("How far from the exact spot the run may stop."));
            ImGui.Dummy(new Vector2(0, 2 * s));
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + LabelColumn * s);
            var named = spotName.Trim().Length > 0;
            var blocked = Test.Running ? L("Wait for the trip to end.") : !named ? L("Give the spot a name first.") : null;
            if (Ui.Button(L("Save where I'm standing"), Ui.Kind.Secondary, FontAwesomeIcon.MapMarkerAlt, enabled: blocked == null,
                    tooltip: blocked ?? L("Saves your position now as a place."), id: "##placesave") && !Ui.Collecting)
                SaveSpot();
        }

        if (note is { } n && DateTime.UtcNow < n.Until)
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            Ui.Icon(n.Problem ? FontAwesomeIcon.ExclamationTriangle : FontAwesomeIcon.CheckCircle, n.Problem ? Palette.Warn : Palette.Accent, small: true);
            ImGui.SameLine(0, 8 * s);
            Ui.Wrapped(n.Text, n.Problem ? Palette.Warn : Palette.Text);
        }
        Ui.EndCard();
    }

    /// <summary>A field's name in the label column, its field after it on the same line.</summary>
    private static void Label(string text)
    {
        var s = Ui.S;
        var y = ImGui.GetCursorPosY();
        ImGui.SetCursorPosY(y + 7 * s);
        Ui.Text(text);
        ImGui.SameLine(LabelColumn * s);
        ImGui.SetCursorPosY(y);
    }

    /// <summary>Saves where the character stands, on the framework thread (it reads the house and the teleport list).</summary>
    private void SaveSpot()
    {
        var name = spotName.Trim();
        var radius = spotRadius;
        OnFramework(() =>
        {
            var (place, why) = PlaceCapture.Capture(Plans.Catalog, name, radius);
            if (place == null) { note = (why ?? L("Couldn't save it here."), true, DateTime.UtcNow.AddSeconds(10)); return; }
            AddNow(place, $"\"{name}\"");
            spotName = "";
        });
    }

    /// <summary>Adds a place (on the framework thread), ticked to craft at: what places are mostly for. The note says so.</summary>
    private void Add(SavedPlace place, string what) => OnFramework(() => AddNow(place, what));

    private void AddNow(SavedPlace place, string what)
    {
        place.CraftHere = true;
        PlaceList.Add(List, place);
        Config.Save();
        note = (L($"Added {what}, ticked \"Craft here\"."), false, DateTime.UtcNow.AddSeconds(8));
    }

    // ------------------------------------------------------------------ a zone with no crafting place

    private void DrawRule(float w)
    {
        var s = Ui.S;
        var places = Config.Places;
        Ui.BeginCard(width: w);
        var randomise = places.RandomOrderCraftingPlace;
        if (Ui.Checkbox(L("Choose a random crafting place for each order"), ref randomise,
                L("Pick from all reachable places marked Craft here in this zone. If there are none, the travel setting below applies.")))
        {
            places.RandomOrderCraftingPlace = randomise;
            Config.Save();
        }
        ImGui.Dummy(new Vector2(0, 6 * s));
        var a = L("Right there when it's safe already: in a city, an inn room, a housing district or a house, or by an aetheryte. Out in the field, at the zone's nearest aetheryte.");
        var b = randomise ? L("Travels to a random reachable place ticked \"Craft here\" in another zone.")
            : L("Travels to the nearest reachable place ticked \"Craft here\" in another zone.");
        b += L(" With none it can reach, it crafts where it's safe.");
        using (Ui.Setting(L("When this zone has no crafting place"), $"{Rules[0]}: {a} {Rules[1]}: {b}"))
        {
            using (Ui.F.Strong.Push()) Ui.Text(L("When this zone has no crafting place"));
            ImGui.Dummy(new Vector2(0, 4 * s));
            var rule = (int)places.WhenNoPlace;
            if (Ui.Segmented("##noplace", Rules, ref rule, 440 * s)) { places.WhenNoPlace = (NoPlaceRule)rule; Config.Save(); }
            ImGui.Dummy(new Vector2(0, 4 * s));
            Ui.Wrapped(places.WhenNoPlace == NoPlaceRule.TravelToNearest ? b : a, Palette.TextMuted);
            using (Ui.F.Small.Push())
                Ui.Wrapped(L("Cosmic Exploration always crafts on the planet it's on: at a place there, otherwise where the character stands."), Palette.TextFaint);
        }
        Ui.EndCard();
    }

    /// <summary>
    /// The plan's note when a run will craft somewhere with no crafting place (<see cref="PlaceChooser.CraftNote"/>): one
    /// short, muted line with a map pin, and the way to the Places page.
    /// </summary>
    public static void DrawCraftNote(CoreContext core, string text, string id)
    {
        var s = Ui.S;
        ImGui.Dummy(new Vector2(0, 2 * s));
        Ui.Icon(FontAwesomeIcon.MapMarkerAlt, Palette.TextFaint, small: true);
        ImGui.SameLine(0, 8 * s);
        using (Ui.F.Small.Push()) Ui.Text(text, Palette.TextMuted);
        ImGui.SameLine(0, 4 * s);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 4 * s);
        if (Ui.LinkButton(L("Places"), Palette.TextMuted, null, L("Opens the Places page."), id)) core.Main.Select<PlacesPage>();
    }

    /// <summary>An inn for the drop-down, whether it's in the list already, and whether the innkeeper refused it this session.</summary>
    private sealed record GameCatalogInns(Data.GameCatalog.Inn Inn, bool Listed, bool Closed);
}
