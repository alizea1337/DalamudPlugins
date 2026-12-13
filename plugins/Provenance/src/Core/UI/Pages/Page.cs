using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Interface;
using Provenance.Core.Data;

namespace Provenance.Core.UI.Pages;

/// <summary>A button in the sticky action bar at the bottom of the window.</summary>
internal sealed record FooterAction(string Label, Ui.Kind Kind, FontAwesomeIcon? Icon, Action OnClick, bool Enabled = true, string? Tooltip = null);

/// <summary>One page of the sidebar. Pages draw into the scrolling content area; the window owns the sidebar and action bar.</summary>
internal abstract class Page
{
    /// <summary>The core: the settings, the plan, the activities, the window.</summary>
    protected readonly CoreContext Context;

    protected Page(CoreContext core) => Context = core;

    protected Configuration Config => Context.Config;
    protected PlanService Plans => Context.Plans;

    public abstract string Title { get; }

    /// <summary>The glyph next to the title in the sidebar.</summary>
    public abstract FontAwesomeIcon Icon { get; }

    public abstract void Draw();

    /// <summary>Drawn as a tab inside another page (the root hands it over): the page leaves out its own heading.</summary>
    public bool Embedded { get; set; }

    /// <summary>Short line on the left of the action bar.</summary>
    public virtual (string Text, Vector4 Color)? Status => null;

    /// <summary>Buttons on the right of the action bar, primary last.</summary>
    public virtual IEnumerable<FooterAction> Actions => Array.Empty<FooterAction>();

    /// <summary>Small count drawn on the sidebar row (for example items still missing).</summary>
    public virtual (int Count, Vector4 Color)? Badge => null;

    /// <summary>Not built yet: its sidebar row sits a step quieter (with a hover note) and the page only says so.</summary>
    public virtual bool Placeholder => false;

    /// <summary>
    /// The search in the sidebar finds its settings: it draws the page once, unseen, to read them each time the search
    /// opens (<see cref="Ui.Collecting"/>). False for a page with no settings, whose drawing is heavy (the plan); the
    /// search still finds it by its title.
    /// </summary>
    public virtual bool InSearch => true;

    /// <summary>A dot on the sidebar row for something under way; it pulses while it works.</summary>
    public virtual (Vector4 Color, bool Pulse)? Live => null;

    /// <summary>
    /// Drawn over the whole window after the page and its action bar (a dialog over a darkened window). True
    /// while something is shown, so Escape closes that and not the window.
    /// </summary>
    public virtual bool DrawOverlay(Vector2 windowPos, Vector2 windowSize, Vector2 pageMin, Vector2 pageSize) => false;

    protected void Go<T>() where T : Page => Context.Main.Select<T>();

    protected void Changed() => Context.Changed();
}
