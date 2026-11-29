using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.UI.Pages;

namespace Provenance.Core.UI;

/// <summary>
/// The search in the sidebar, as the window uses it: the box (<see cref="SearchBox"/>), what it finds
/// (<see cref="SearchIndex"/>), and showing what was picked (<see cref="SearchJump"/>).
/// </summary>
internal sealed class SettingsSearch
{
    private readonly SearchIndex index;
    private readonly SearchBox box;
    private readonly SearchJump jump;
    private bool collect;

    /// <param name="captionOf">A page's group in the sidebar ("Settings"), or null outside any.</param>
    /// <param name="open">Shows a page, unfolding its group in the sidebar.</param>
    public SettingsSearch(IReadOnlyList<Page> pages, Func<int, string?> captionOf, Action<int> open)
    {
        index = new SearchIndex(pages, captionOf);
        jump = new SearchJump(open);
        box = new SearchBox(index, pages, jump.Go);
    }

    /// <summary>The list is open: Escape is its own then, not the window's.</summary>
    public bool Open => box.Open;

    /// <summary>The box in the sidebar, and its list while it's open.</summary>
    public void DrawBox(Vector2 min, float width)
    {
        box.Draw(min, width);
        collect |= box.Opened;
    }

    /// <summary>Reads every page's settings when the box was just opened (in the window, outside the page).</summary>
    public void CollectIfAsked(Vector2 windowPos, float pageWidth)
    {
        if (!collect) return;
        collect = false;
        index.Collect(windowPos, pageWidth);
    }

    public void BeforePage(int page) => jump.BeforePage(page);

    public void AfterPage(int page, bool settled) => jump.AfterPage(page, settled);
}
