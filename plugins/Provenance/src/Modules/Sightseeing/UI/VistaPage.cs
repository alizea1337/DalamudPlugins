using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Sightseeing.Game;
using Provenance.Modules.Sightseeing.Logic;
using Provenance.Modules.Sightseeing.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Sightseeing.UI;

internal sealed class VistaPage(CoreContext core, VistaJournal journal, VistaTrip trip) : Page(core), ICompactView
{
    private const int Step = 8;
    private string query = "";
    private int filter;
    private int shown = Step;
    private VistaSnapshot? last;
    private VistaEntry[] matches = [];
    private string? problem;
    // The unlock quests whose locked vistas are shown (collapsed by default).
    private readonly HashSet<uint> opened = [];

    public override string Title => L("Sightseeing Log");
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Binoculars;
    public override bool InSearch => false;
    public override (Vector4 Color, bool Pulse)? Live => trip.Active ? (Palette.Accent, true) : null;
    public override (string Text, Vector4 Color)? Status => trip.Active ? (trip.Status, Palette.Accent) : null;

    public override IEnumerable<FooterAction> Actions
    {
        get
        {
            if (trip.Active)
            {
                yield return new(L("Stop"), Ui.Kind.Danger, FontAwesomeIcon.Stop,
                    () => Services.Framework.RunOnFrameworkThread(() => trip.Stop()));
                yield break;
            }
            var book = last;
            var reachable = book == null ? 0 : book.Entries.Count(e => e.CanTravel(book.Now, Context.Config.Security.MaxRunMinutes));
            var emote = Config.Sightseeing.FinishVistas;
            yield return new(L("Visit every vista"), Ui.Kind.Primary, FontAwesomeIcon.Binoculars,
                () => Services.Framework.RunOnFrameworkThread(() =>
                {
                    problem = trip.StartTour();
                    if (problem != null) Services.Chat.PrintError("[Provenance] " + problem);
                }), Enabled: emote && reachable > 0 && !Context.Activities.AnyActive,
                Tooltip: !emote ? L("Turn on “Use the emote at the vista” to visit them one after another.")
                    : reachable > 0 ? L($"Visit the {reachable} vistas that are ready now or open soon, one after another, and use each emote. A vista that fails is skipped; moving the character stops the tour.")
                    : L("No vista is ready now or opens within the trip limit."));
        }
    }

    Page? ICompactView.Home => this;
    CompactClaim ICompactView.Claim => new(trip.Active, false, null, false);
    CompactState ICompactView.State => new(trip.Failed ? Palette.Warn : Palette.Accent, Title, trip.Status, null,
        trip.Tally is { } t ? L($"Tour: {t.Recorded} recorded, {t.Skipped} skipped") : "");
    IReadOnlyList<FooterAction> ICompactView.Actions => Actions.ToArray();

    /// <summary>
    /// The vista under way and, on a tour, the next ones in the tour's order; the trip's log throughout (also once it ended, so
    /// the Run page keeps how it stopped).
    /// </summary>
    CompactDetails ICompactView.Details
    {
        get
        {
            var log = RunFeed.Latest(trip.Lines);
            if (!trip.Active) return CompactDetails.Empty with { Glyph = Icon, Log = log };
            if (trip.Unlocking is { } quest) return new(Icon, new CompactNow(quest.Name, trip.UnlockStep), [], log, "");
            // The compact card reads the log too, also with the page closed.
            journal.Request();
            CompactNow? now = trip.Target is { } v ? new(v.Name, trip.Status) : null;
            IReadOnlyList<CompactStep> next = [];
            if (trip.Touring && journal.Snapshot is { } book)
                next = CompactText.First(trip.TourAhead(book).Where(e => e.Spot.Id != trip.Target?.Id)
                    .Select(e => new CompactStep(e.Spot.Name, e.ReadyNow ? e.Spot.Zone : $"{e.Spot.Zone} · {VistaWait.Text(e.Next!.Value - book.Now)}")), RunFeed.NextSteps);
            return new(Icon, now, next, log, "");
        }
    }

    public override void Draw()
    {
        if (Ui.Collecting) return;
        journal.Request();
        var width = MathF.Min(ImGui.GetContentRegionAvail().X, 760 * Ui.S);
        if (!Embedded) Ui.Heading(Title, L("Travel to a vista, step into its spot and use its emote when the time and weather match. Only the game can record it."));
        if (problem != null) Ui.Wrapped(problem, Palette.Warn, width);
        if (trip.Status.Length > 0) Ui.Wrapped(trip.Status, trip.Failed ? Palette.Warn : Palette.Text, width);
        if (journal.Snapshot is not { } book)
        {
            Ui.Wrapped(L("Log in and wait for the Sightseeing Log to load."), wrapWidth: width);
            return;
        }

        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(L($"{book.Recorded} of {book.Entries.Count} vistas recorded"));
        ImGui.Dummy(new Vector2(0, 2 * Ui.S));
        Ui.Bar("##vistaProgress", book.Entries.Count == 0 ? 0 : (float)book.Recorded / book.Entries.Count, Palette.Accent, Ui.CardInnerWidth);
        if (book.Unavailable > 0)
            using (Ui.F.Small.Push()) Ui.Wrapped(L($"{book.Unavailable} vistas have incomplete game data and are hidden."), Palette.Warn);
        ImGui.Dummy(new Vector2(0, 4 * Ui.S));
        var finish = Config.Sightseeing.FinishVistas;
        if (Ui.Checkbox(L("Use the emote at the vista"), ref finish,
                L("Steps into the spot, waits for the time and weather, and uses the emote once, with one more try if the log misses it. Ledges stay with you."),
                enabled: !trip.Active))
        {
            Config.Sightseeing.FinishVistas = finish;
            Config.Save();
        }
        using (var drawn = Ui.Reveal(Config.Sightseeing.FinishVistas && JumpRoutes.ClimbReady, Ui.Last))
        {
            if (drawn)
            {
                ImGui.Dummy(new Vector2(0, 2 * Ui.S));
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * Ui.S);
                var climb = Config.Sightseeing.ClimbJumpPuzzles;
                if (Ui.Checkbox(L("Climb jump puzzles"), ref climb,
                        L("Climbs the jump puzzles Provenance knows a route for, jump by jump. Moving, turning or jumping yourself stops the climb. A missed jump is tried again a few times; after that the climb is left to you. The other puzzles stay with you."),
                        enabled: !trip.Active))
                {
                    Config.Sightseeing.ClimbJumpPuzzles = climb;
                    Config.Save();
                }
            }
        }
        ImGui.Dummy(new Vector2(0, 4 * Ui.S));
        var filters = new[] { L("Missing"), L("Ready now"), L("Recorded") };
        bool changed;
        changed = Ui.Segmented("vistaFilter", filters, ref filter, MathF.Min(320 * Ui.S, Ui.CardInnerWidth - 8 * Ui.S));
        ImGui.SetNextItemWidth(Ui.CardInnerWidth);
        using (Ui.F.Body.Push())
            changed |= ImGui.InputTextWithHint("##vistaSearch", L("Find a vista by name, area, expansion or number"), ref query, 100);
        Ui.EndCard();

        if (changed) shown = Step;
        if (changed || !ReferenceEquals(book, last))
        {
            matches = VistaEntry.Find(book.Entries, (VistaFilter)filter, query);
            last = book;
        }
        // The vistas locked behind a quest show once, under their quest, instead of one row each.
        var groups = (VistaFilter)filter == VistaFilter.Missing ? Unlocks(book) : [];
        var flat = groups.Count > 0 ? matches.Where(e => e.State != VistaState.NeedsQuest).ToArray() : matches;
        if (groups.Count > 0)
        {
            Ui.BeginCard(width: width);
            using (Ui.F.Strong.Push()) Ui.Text(L("Unlock quests"));
            using (Ui.F.Small.Push()) Ui.Wrapped(L("These quests unlock more of the log. Provenance can travel to each one, accept it, talk it through and hand it in."), Palette.TextMuted);
            ImGui.Dummy(new Vector2(0, 2 * Ui.S));
            foreach (var (offer, vistas) in groups) DrawUnlock(offer, vistas, book);
            Ui.EndCard();
        }
        Ui.BeginCard(width: width);
        if (flat.Length == 0) Ui.Wrapped(groups.Count > 0 ? L("Every vista still missing needs one of the quests above.") : L("No vistas match these filters."), Palette.TextMuted);
        for (var i = 0; i < Math.Min(shown, flat.Length); i++) DrawEntry(flat[i], book);
        if (shown < flat.Length)
        {
            ImGui.Dummy(new Vector2(0, 2 * Ui.S));
            if (Ui.LinkButton(L($"Show more ({flat.Length - shown} left)"), Palette.Accent, FontAwesomeIcon.ChevronDown)) shown += Step;
        }
        Ui.EndCard();
    }

    /// <summary>The unlock quests with the locked vistas that match the search (all of them when it's empty).</summary>
    private List<(UnlockOffer Offer, VistaEntry[] Vistas)> Unlocks(VistaSnapshot book)
    {
        var shownIds = matches.Select(e => e.Spot.Id).ToHashSet();
        return book.Unlocks.Select(o => (o, o.Group.Vistas.Where(v => shownIds.Contains(v.Spot.Id)).ToArray()))
            .Where(g => g.Item2.Length > 0).ToList();
    }

    /// <summary>One unlock quest: what it unlocks and the button, or why it can't be done yet; its vistas fold out under it.</summary>
    private void DrawUnlock(UnlockOffer offer, VistaEntry[] vistas, VistaSnapshot book)
    {
        var s = Ui.S;
        var q = offer.Quest;
        var v = offer.Verdict;
        ImGui.PushID((int)q.QuestId);
        var running = trip.Unlocking?.QuestId == q.QuestId;
        var count = offer.Group.Vistas.Count;
        var unlocks = count == 1 ? L("Unlocks 1 vista") : L($"Unlocks {count} vistas");
        var detail = running ? trip.Status
            : v.Can switch
            {
                UnlockCan.NeedsQuest => unlocks + " · " + L($"Needs “{v.Quest}” first"),
                UnlockCan.NeedsLevel => unlocks + " · " + L($"Needs a class at level {v.Level} with a gearset"),
                UnlockCan.GoAsOther => unlocks + " · " + L($"Changes to {ClassJobs.Abbreviation(v.Job)} for it, and back afterwards"),
                UnlockCan.ChangeYourself => unlocks + " · " + L($"Needs {ClassJobs.Abbreviation(v.Job)}: change class yourself (what you wear isn't a saved gearset)"),
                UnlockCan.Resume => unlocks + " · " + L("In your journal"),
                _ => unlocks,
            };
        var chip = v.CanStart ? new RowChip(v.Can == UnlockCan.Resume ? L("Started") : L("Ready"), Palette.Accent, FontAwesomeIcon.Scroll)
            : new RowChip(L("Not yet"), Palette.TextMuted, FontAwesomeIcon.Lock);
        var label = v.Can == UnlockCan.Resume ? L("Resume the quest") : L("Do the quest");
        var button = v.CanStart && !running ? Ui.ButtonWidth(label, FontAwesomeIcon.Play) + 8 * s : 0;
        var at = Ui.ListRow(RowLead.Of(FontAwesomeIcon.Scroll, v.CanStart ? Palette.Accent : Palette.TextMuted), q.Name, detail, chip,
            actions: 30 * s + button, detailColor: running ? Palette.Accent : null);
        var open = opened.Contains(q.QuestId) || query.Trim().Length > 0;
        Ui.AtRowEnd(at, () =>
        {
            if (button > 0)
            {
                var free = !Context.Activities.AnyActive;
                ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() - new Vector2(0, 2 * s));
                if (Ui.Button(label, Ui.Kind.Secondary, FontAwesomeIcon.Play, enabled: free, id: "##unlock",
                        tooltip: free ? L("Travels to the quest giver, accepts the quest, talks it through and hands it in. Cutscenes are skipped. Moving the character while it changes class or accepts, or a step Provenance can't do, stops it.")
                            : L("Wait until the current run ends.")))
                    Services.Framework.RunOnFrameworkThread(() =>
                    {
                        problem = trip.StartUnlock(q.QuestId);
                        if (problem != null) Services.Chat.PrintError("[Provenance] " + problem);
                    });
                ImGui.SameLine(0, 8 * s);
                ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() + new Vector2(0, 2 * s));
            }
            if (Ui.IconButton("##fold", open ? FontAwesomeIcon.ChevronUp : FontAwesomeIcon.ChevronDown,
                    open ? L("Hide the vistas") : L("Show the vistas"), Ui.Kind.Secondary) && query.Trim().Length == 0)
                if (!opened.Remove(q.QuestId)) opened.Add(q.QuestId);
        });
        if (open)
        {
            ImGui.Indent(44 * s);
            foreach (var e in vistas) DrawEntry(e, book, Ui.RemainingWidth());
            ImGui.Unindent(44 * s);
        }
        ImGui.PopID();
    }

    private void DrawEntry(VistaEntry entry, VistaSnapshot book, float rowWidth = 0)
    {
        var s = Ui.S;
        var v = entry.Spot;
        ImGui.PushID((int)v.Id);
        var parts = new List<string> { v.Zone, v.Emote };
        if (v.MinTime != 0 || v.MaxTime != 0) parts.Add($"{v.MinTime / 100:00}:00–{v.MaxTime / 100:00}:59 ET");
        if (v.Weather.Length > 0) parts.Add(v.Weather);
        var where = string.Join(" · ", parts.Where(p => p.Length > 0));
        var guideNote = entry.State == VistaState.NeedsFirst && book.Guide is { } guide
            ? L($"Speak to {guide.Name} in {guide.Place} to unlock entries 21–80.") : null;
        // Under its unlock quest a locked vista needs no reason of its own: its quest says it once.
        var locked = entry.State is VistaState.NeedsFirst or VistaState.NoRoute;
        var detail = guideNote ?? (locked ? Availability(entry) : where);
        var chip = entry.State switch
        {
            VistaState.Recorded => new RowChip(L("Recorded"), Palette.Good, FontAwesomeIcon.Check),
            VistaState.Ready => new RowChip(L("Ready now"), Palette.Accent, FontAwesomeIcon.Eye),
            VistaState.Later when entry.Next is { } next => new RowChip(VistaWait.Text(next - book.Now), Palette.TextMuted, FontAwesomeIcon.Clock),
            VistaState.NoRoute => new RowChip(L("No route"), Palette.Warn, FontAwesomeIcon.Route),
            VistaState.NeedsQuest or VistaState.NeedsFirst => new RowChip(L("Locked"), Palette.Warn, FontAwesomeIcon.Lock),
            _ => new RowChip(L("Not this week"), Palette.TextMuted, FontAwesomeIcon.CloudSun),
        };
        var travel = entry.CanTravel(book.Now, Context.Config.Security.MaxRunMinutes);
        var room = 30 * s + (travel ? 38 * s : 0);
        var at = Ui.ListRow(RowLead.Of(FontAwesomeIcon.Binoculars, entry.ReadyNow ? Palette.Accent : Palette.TextMuted),
            v.Name, detail, chip, L($"No. {v.Number:000}"), Palette.TextMuted, room, entry.State == VistaState.Recorded,
            guideNote != null || locked ? Palette.Warn : null, rowWidth);
        Ui.AtRowEnd(at, () =>
        {
            if (Ui.IconButton("##map", FontAwesomeIcon.MapMarkedAlt, L("Show on the map"), Ui.Kind.Secondary))
                Services.Framework.RunOnFrameworkThread(() =>
                {
                    problem = Services.ClientState.IsLoggedIn && !Scene.Busy
                        && Services.GameGui.OpenMapWithMapLink(v.Territory, v.Map, v.Position)
                        ? null : L("The map could not be opened.");
                });
            if (!travel) return;
            ImGui.SameLine(0, 8 * s);
            var free = !Context.Activities.AnyActive;
            if (Ui.IconButton("##travel", FontAwesomeIcon.Route,
                    free ? L("Travel to the area even if the window closes. Teleporting can cost gil. Finish the approach by hand.")
                        : L("Wait until the current run ends."), Ui.Kind.Secondary, enabled: free))
                Services.Framework.RunOnFrameworkThread(() => { problem = trip.Start(v); });
        });
        ImGui.PopID();
    }

    /// <summary>Why a locked vista can't be done yet (those locked behind a quest show under it).</summary>
    private static string Availability(VistaEntry entry) => entry.State switch
    {
        VistaState.NeedsFirst => L("Record the first 20 vistas."),
        _ => L("No route to this area. Use the map to get there by hand."),
    };
}
