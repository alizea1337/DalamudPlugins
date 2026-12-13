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
                yield return new(L("Stop"), Ui.Kind.Danger, FontAwesomeIcon.Stop,
                    () => Services.Framework.RunOnFrameworkThread(() => trip.Stop()));
        }
    }

    CompactClaim ICompactView.Claim => new(trip.Active, false, null, false);
    CompactState ICompactView.State => new(Palette.Accent, Title, trip.Status, null, "");
    IReadOnlyList<FooterAction> ICompactView.Actions => Actions.ToArray();

    public override void Draw()
    {
        if (Ui.Collecting) return;
        journal.Request();
        var width = MathF.Min(ImGui.GetContentRegionAvail().X, 760 * Ui.S);
        Ui.Heading(Title, L("Travel close to a vista, then make the final jumps and use the emote yourself. Only the game can record it."));
        if (problem != null) Ui.Wrapped(problem, Palette.Warn, width);
        if (trip.Status.Length > 0) Ui.Wrapped(trip.Status, trip.Failed ? Palette.Warn : Palette.Text, width);
        if (journal.Snapshot is not { } book)
        {
            Ui.Wrapped(L("Log in and wait for the Sightseeing Log to load."), wrapWidth: width);
            return;
        }

        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(L($"{book.Recorded} of {book.Entries.Count} vistas recorded"));
        if (book.Unavailable > 0) Ui.Wrapped(L($"{book.Unavailable} vistas have incomplete game data and are hidden."), Palette.Warn);
        ImGui.SetNextItemWidth(Ui.CardInnerWidth);
        bool changed;
        using (Ui.F.Body.Push())
            changed = ImGui.InputTextWithHint("##vistaSearch", L("Find a vista by name, area, expansion or number"), ref query, 100);
        changed |= Ui.Segmented("vistaFilter", [L("Missing"), L("Ready now"), L("Recorded")], ref filter);
        Ui.EndCard();

        if (changed) shown = Step;
        if (changed || !ReferenceEquals(book, last))
        {
            matches = VistaEntry.Find(book.Entries, (VistaFilter)filter, query);
            last = book;
        }
        if (matches.Length == 0) Ui.Wrapped(L("No vistas match these filters."), wrapWidth: width);
        for (var i = 0; i < Math.Min(shown, matches.Length); i++) DrawEntry(matches[i], book, width);
        if (shown < matches.Length && Ui.Button(L($"Show more ({matches.Length - shown} left)"), Ui.Kind.Secondary)) shown += Step;
    }

    private void DrawEntry(VistaEntry entry, VistaSnapshot book, float width)
    {
        var v = entry.Spot;
        ImGui.PushID((int)v.Id);
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Wrapped($"{v.Number:000}   {v.Name}", Palette.Text);
        Ui.Wrapped($"{v.Expansion}  ·  {v.Zone}  ·  {v.Emote}");
        if (v.MinTime != 0 || v.MaxTime != 0)
            Ui.Wrapped($"{v.MinTime / 100:00}:00–{v.MaxTime / 100:00}:59 ET" + (v.Weather.Length == 0 ? "" : $"  ·  {v.Weather}"));
        Ui.Wrapped(Availability(entry, book.Now), entry.ReadyNow ? Palette.Accent : Palette.Text);
        if (v.NeedsFirst && entry.State is (VistaState.NeedsFirst or VistaState.Ready or VistaState.Later) && book.Guide is { } guide)
            Ui.Wrapped(L($"Speak to {guide.Name} in {guide.Place} to unlock entries 21–80."));

        if (Ui.Button(L("Map"), Ui.Kind.Secondary, FontAwesomeIcon.MapMarkerAlt))
            Services.Framework.RunOnFrameworkThread(() =>
            {
                problem = Services.ClientState.IsLoggedIn && !Scene.Busy
                    && Services.GameGui.OpenMapWithMapLink(v.Territory, v.Map, v.Position)
                    ? null : L("The map could not be opened.");
            });
        if (entry.CanTravel(book.Now, Context.Config.Security.MaxRunMinutes))
        {
            ImGui.SameLine(0, 8 * Ui.S);
            if (Ui.Button(L("Travel"), Ui.Kind.Secondary, FontAwesomeIcon.Route, enabled: !Context.Activities.AnyActive,
                tooltip: L("Travel to the area even if the window closes. Teleporting can cost gil. Finish the approach by hand.")))
                Services.Framework.RunOnFrameworkThread(() => { problem = trip.Start(v); });
        }
        Ui.EndCard();
        ImGui.PopID();
    }

    private static string Availability(VistaEntry entry, DateTimeOffset now) => entry.State switch
    {
        VistaState.Recorded => L("Recorded"),
        VistaState.NeedsQuest => L($"Complete “{entry.Spot.QuestName}” to unlock these vistas."),
        VistaState.NeedsFirst => L("Record the first 20 vistas."),
        VistaState.NoRoute => L("No route to this area. Use the map to get there by hand."),
        VistaState.Later when entry.Next is { } next => L($"Next window in {Math.Ceiling((next - now).TotalMinutes):N0} min"),
        VistaState.Ready => L("Ready now"),
        _ => L("No matching conditions found in the next seven days."),
    };
}
