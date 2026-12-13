using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Game;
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

    CompactClaim ICompactView.Claim => new(trip.Active, false, null, false);
    CompactState ICompactView.State => new(trip.Failed ? Palette.Warn : Palette.Accent, Title, trip.Status, null,
        trip.Tally is { } t ? L($"Tour: {t.Recorded} recorded, {t.Skipped} skipped") : "");
    IReadOnlyList<FooterAction> ICompactView.Actions => Actions.ToArray();

    /// <summary>The vista under way and, on a tour, the next ones in the tour's order.</summary>
    CompactDetails ICompactView.Details
    {
        get
        {
            if (!trip.Active) return CompactDetails.Empty with { Glyph = Icon };
            // The compact card reads the log too, also with the page closed.
            journal.Request();
            CompactNow? now = trip.Target is { } v ? new(v.Name, trip.Status) : null;
            IReadOnlyList<CompactStep> next = [];
            if (trip.Touring && journal.Snapshot is { } book)
                next = CompactText.First(trip.TourAhead(book).Where(e => e.Spot.Id != trip.Target?.Id)
                    .Select(e => new CompactStep(e.Spot.Name, e.ReadyNow ? e.Spot.Zone : $"{e.Spot.Zone} · {VistaWait.Text(e.Next!.Value - book.Now)}")), 3);
            return new(Icon, now, next, [], "");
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
        using (var drawn = Ui.Reveal(Config.Sightseeing.FinishVistas, Ui.Last))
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
        Ui.BeginCard(width: width);
        if (matches.Length == 0) Ui.Wrapped(L("No vistas match these filters."), Palette.TextMuted);
        for (var i = 0; i < Math.Min(shown, matches.Length); i++) DrawEntry(matches[i], book);
        if (shown < matches.Length)
        {
            ImGui.Dummy(new Vector2(0, 2 * Ui.S));
            if (Ui.LinkButton(L($"Show more ({matches.Length - shown} left)"), Palette.Accent, FontAwesomeIcon.ChevronDown)) shown += Step;
        }
        Ui.EndCard();
    }

    private void DrawEntry(VistaEntry entry, VistaSnapshot book)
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
        var locked = entry.State is VistaState.NeedsQuest or VistaState.NeedsFirst or VistaState.NoRoute;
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
            guideNote != null || locked ? Palette.Warn : null);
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

    /// <summary>Why a locked vista can't be done yet.</summary>
    private static string Availability(VistaEntry entry) => entry.State switch
    {
        VistaState.NeedsQuest => L($"Complete “{entry.Spot.QuestName}” to unlock these vistas."),
        VistaState.NeedsFirst => L("Record the first 20 vistas."),
        _ => L("No route to this area. Use the map to get there by hand."),
    };
}
