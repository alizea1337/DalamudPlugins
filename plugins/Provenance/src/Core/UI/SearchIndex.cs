using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Provenance.Core.Logic.Search;
using Provenance.Core.UI.Pages;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI;

/// <summary>Where a found entry is: its page, and the setting on it (null for the page itself).</summary>
/// <param name="Parent">What it shows under, lit up instead while it's hidden: a setting, or the page's "not read yet" part.</param>
/// <param name="Note">Said under the parent when it's lit up instead: why the setting asked for isn't there.</param>
/// <param name="Location">"Settings › Crafting": what the result row shows before the name.</param>
internal sealed record SearchPlace(int Page, string? Setting, string? Parent, string? Note, string Location);

/// <summary>
/// What the search finds: the window's pages by their titles, and every setting on them by its name and explanation.
/// Nothing is listed by hand: each time the box opens, every page that takes part (<see cref="Page.InSearch"/>) is
/// drawn once more, unseen, while the widget kit notes the settings it draws (<see cref="Ui.Collecting"/>). So a page
/// a module adds is searched as it is, and settings hidden behind another one are included (<see cref="Ui.Reveal"/>).
/// </summary>
internal sealed class SearchIndex
{
    private readonly IReadOnlyList<Page> pages;
    private readonly Func<int, string?> captionOf;
    private readonly List<SearchEntry> entries = new();
    private readonly List<SearchPlace> places = new();

    /// <param name="captionOf">A page's group in the sidebar ("Settings"), or null outside any.</param>
    public SearchIndex(IReadOnlyList<Page> pages, Func<int, string?> captionOf)
    {
        this.pages = pages;
        this.captionOf = captionOf;
    }

    public IReadOnlyList<SearchEntry> Entries => entries;

    /// <summary>Where each of <see cref="Entries"/> is, by the same index.</summary>
    public IReadOnlyList<SearchPlace> Places => places;

    /// <summary>Counts up with each reading, so what was searched in the last one is searched again.</summary>
    public int Version { get; private set; }

    /// <summary>
    /// Reads every page's settings. Called in the window, outside the page: the pages are drawn into a child window
    /// placed far above it, which ImGui then skips whole (nothing shows, nothing can be hovered or clicked). A page that
    /// throws is left out, and the widget kit closes what it left open.
    /// </summary>
    public void Collect(Vector2 windowPos, float pageWidth)
    {
        Version++;
        entries.Clear();
        places.Clear();
        var s = Ui.S;
        ImGui.SetCursorScreenPos(windowPos - new Vector2(0, 20000 * s));
        ImGui.BeginChild("##searchcollect", new Vector2(pageWidth, 100 * s), false,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoNav);
        for (var i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            var caption = captionOf(i);
            // Every page is found by its title, one not built yet too; only built ones are read for settings.
            entries.Add(new SearchEntry(page.Title, Page: true));
            places.Add(new SearchPlace(i, null, null, null, caption ?? ""));
            if (page.Placeholder || !page.InSearch) continue;
            IReadOnlyList<SettingMark> marks;
            var failed = false;
            Ui.BeginCollect();
            try { page.Draw(); }
            catch (Exception e)
            {
                failed = true;
                Services.Log.Debug(e, "Reading the settings of {Page} for the search failed; its settings are left out", page.Title);
            }
            finally { marks = Ui.EndCollect(); }
            if (!failed) Add(i, caption == null ? page.Title : caption + " › " + page.Title, marks);
        }
        ImGui.EndChild();
    }

    /// <summary>A page's settings, each name once: the one showing now over one that's hidden.</summary>
    private void Add(int page, string location, IReadOnlyList<SettingMark> marks)
    {
        var kept = new List<SettingMark>();
        foreach (var m in marks.Where(m => m.Indexed))
        {
            var at = kept.FindIndex(k => k.Name == m.Name);
            if (at < 0) kept.Add(m);
            else if (kept[at].Hidden && !m.Hidden) kept[at] = m;
        }
        foreach (var m in kept)
        {
            var parent = m.Parent != null && m.Parent != m.Name ? m.Parent : null;
            entries.Add(new SearchEntry(m.Name, m.Text));
            places.Add(new SearchPlace(page, m.Name, parent, parent == null ? null : Note(m, kept), location));
        }
    }

    /// <summary>Why a hidden setting isn't there: as its page said, else from what it shows under.</summary>
    private static string Note(SettingMark mark, List<SettingMark> kept)
        => mark.Note ?? (kept.FirstOrDefault(k => k.Name == mark.Parent)?.Toggle == true
            ? L($"“{mark.Name}” shows once this is on.")
            : L($"“{mark.Name}” shows with another choice here."));
}
