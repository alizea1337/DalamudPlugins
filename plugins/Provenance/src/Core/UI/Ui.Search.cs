using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Provenance.Core.UI;

/// <summary>A setting as a page drew it during the search's unseen pass (<see cref="Ui.Collecting"/>).</summary>
/// <param name="Parent">What it shows under: a setting it's hidden behind, or the page's "not read yet" part; null for none.</param>
/// <param name="Hidden">It wasn't showing when it was read: another setting, or the page's state, hides it right now.</param>
/// <param name="Toggle">A tick: "on" says what it does to the settings under it.</param>
/// <param name="Note">Why it's hidden, said under its parent when it's picked; null: worked out from the parent.</param>
/// <param name="Indexed">Found by the search; false for a part a hidden setting points to, which isn't a setting itself.</param>
internal sealed record SettingMark(string Name, string Text, string? Parent, bool Hidden, bool Toggle, string? Note, bool Indexed);

/// <summary>
/// The search's side of the widget kit. A setting's name and explanation are written once, where the page draws it:
/// <see cref="Checkbox"/> says them itself, anything else says them through <see cref="Found"/>, <see cref="Setting"/>
/// or <see cref="Section"/>. The settings search runs the pages' drawing once without showing it to read them
/// (<see cref="Collecting"/>), and later asks the page it opens where one of them was drawn (<see cref="Seek"/>).
/// </summary>
internal static partial class Ui
{
    /// <summary>A setting, or a part of a page, that what only shows under it points to (<see cref="Reveal"/>).</summary>
    public readonly record struct SettingRef(string Name);

    /// <summary>
    /// The pages are being drawn unseen so the search can read their settings: nothing shows and nothing can be
    /// clicked. While this is on a page draws its settings and nothing else: no plan worked out, no file read, nothing
    /// asked of the game or another plugin, nothing changed. <see cref="Reveal"/> draws what's hidden too.
    /// </summary>
    public static bool Collecting { get; private set; }

    /// <summary>The setting drawn last, for what shows under it: <c>Ui.Reveal(on, Ui.Last)</c> after a tick.</summary>
    public static SettingRef Last { get; private set; }

    private static readonly List<SettingMark> Marks = new();
    private static readonly Stack<(string? Parent, bool Hidden, string? Note)> Revealing = new();
    private static (int Windows, int Cards) beforeCollect;

    // Looking for settings on the page being drawn: by name, where each was drawn this frame.
    private static readonly Dictionary<string, (Vector2 Min, Vector2 Max)?> Sought = new();

    /// <summary>Starts reading a page's settings (the search's unseen pass).</summary>
    internal static void BeginCollect()
    {
        Collecting = true;
        Marks.Clear();
        Revealing.Clear();
        beforeCollect = OpenNow;
    }

    /// <summary>
    /// The page's settings in the order it drew them. Whatever a page left open (it threw half-way through) is closed
    /// first, so the window carries on as it was.
    /// </summary>
    internal static IReadOnlyList<SettingMark> EndCollect()
    {
        Unwind(beforeCollect);
        Collecting = false;
        Revealing.Clear();
        return Marks.ToArray();
    }

    /// <summary>How many cards are open: what <see cref="UnwindCards"/> goes back to.</summary>
    internal static int CardDepth => Cards.Count;

    /// <summary>
    /// Closes the cards a page left open when it threw half-way through one, back to <paramref name="depth"/>, so the
    /// next frame and the next page start with the card stack as it was.
    /// </summary>
    internal static void UnwindCards(int depth)
    {
        while (Cards.Count > depth)
        {
            Cards.Pop();
            ImGui.PopTextWrapPos();
            ImGui.EndGroup();
            ImGui.GetWindowDrawList().ChannelsMerge();
        }
    }

    /// <summary>What is open where a page starts drawing, read in the page's own child window: what <see cref="Unwind"/> goes back to.</summary>
    internal static (int Windows, int Cards) OpenNow => (ImGui.GetCurrentContext().CurrentWindowStack.Size, Cards.Count);

    /// <summary>
    /// Closes everything a page left open when it threw: the popup or child window it was in, its cards, then the styles,
    /// colours, groups, ids and disabled parts it pushed itself. ImGui keeps most of those for all windows, so left open
    /// they would change what draws after the page, other plugins' windows too. Does nothing when nothing was left open.
    /// </summary>
    internal static void Unwind((int Windows, int Cards) open)
    {
        // The windows first, as the cards belong to the page's own.
        // shortcut: no popup or child window inside a page draws cards; one that does needs its cards closed before it ends.
        while (ImGui.GetCurrentContext().CurrentWindowStack.Size > open.Windows)
        {
            ImGuiP.ErrorCheckEndWindowRecover(null);
            if ((ImGuiP.GetCurrentWindow().Flags & ImGuiWindowFlags.ChildWindow) != 0) ImGui.EndChild();
            else ImGui.End();
        }
        // Then the cards, before ImGui's own clean-up: that closes their groups too, and they would be closed twice.
        UnwindCards(open.Cards);
        ImGuiP.ErrorCheckEndWindowRecover(null);
    }

    /// <summary>
    /// <c>ImGui.BeginGroup</c> to the end of the <c>using</c>: the group is closed even when the page throws inside it.
    /// </summary>
    public static GroupScope Group()
    {
        ImGui.BeginGroup();
        return default;
    }

    /// <summary>The end of a <see cref="Group"/>.</summary>
    public readonly struct GroupScope : IDisposable
    {
        public void Dispose() => ImGui.EndGroup();
    }

    /// <summary>Looks for these on the page while it draws this frame; <see cref="FoundAt"/> says where they were.</summary>
    internal static void Seek(params string?[] names)
    {
        Sought.Clear();
        foreach (var n in names)
            if (n != null) Sought[n] = null;
    }

    /// <summary>Where something <see cref="Seek"/> asked for was drawn this frame, in screen space; null when it wasn't.</summary>
    internal static (Vector2 Min, Vector2 Max)? FoundAt(string name) => Sought.GetValueOrDefault(name);

    internal static void StopSeeking() => Sought.Clear();

    /// <summary>The item just drawn is the setting <paramref name="name"/>, explained by <paramref name="text"/>.</summary>
    public static void Found(string name, string? text = null) => Mark(name, text, ImGui.GetItemRectMin(), ImGui.GetItemRectMax());

    private static void Mark(string name, string? text, Vector2 min, Vector2 max, bool toggle = false, bool indexed = true)
    {
        Last = new SettingRef(name);
        if (Collecting)
        {
            var (parent, hidden, note) = Revealing.Count > 0 ? Revealing.Peek() : (null, false, null);
            Marks.Add(new SettingMark(name, text ?? "", parent, hidden, toggle, note, indexed));
            return;
        }
        if (Sought.TryGetValue(name, out var at) && at == null) Sought[name] = (min, max);
    }

    /// <summary>
    /// A setting made of several items (a label, a field, a line under it), from here to the end of the
    /// <c>using</c>: its name and explanation for the search, and the whole of it lights up when picked there.
    /// </summary>
    /// <param name="label">Draws the name first, as the field's label on the same line.</param>
    public static SettingScope Setting(string name, string? text = null, bool label = false)
    {
        ImGui.BeginGroup();
        if (label)
        {
            Text(name);
            ImGui.SameLine(0, 10 * S);
        }
        return new SettingScope(name, text, true);
    }

    /// <summary>
    /// A card's titled part as one setting: draws the title and its explanation under it (muted, small when
    /// <paramref name="small"/>), then what follows up to the end of the <c>using</c>.
    /// </summary>
    public static SettingScope Section(string title, string? text = null, bool small = false)
    {
        ImGui.BeginGroup();
        using (F.Strong.Push()) Text(title);
        if (text != null)
            using (small ? F.Small.Push() : F.Body.Push())
                Wrapped(text);
        return new SettingScope(title, text, true);
    }

    /// <summary>
    /// A part of a page that isn't a setting but stands in for some while they can't show (the page's "not read yet"
    /// card): picking one of them lights this up instead.
    /// </summary>
    public static SettingScope Anchor(SettingRef anchor)
    {
        ImGui.BeginGroup();
        return new SettingScope(anchor.Name, null, false);
    }

    /// <summary>The end of a <see cref="Setting"/>, <see cref="Section"/> or <see cref="Anchor"/>.</summary>
    public readonly struct SettingScope(string name, string? text, bool indexed) : IDisposable
    {
        /// <summary>This setting, for what shows under it.</summary>
        public SettingRef Ref => new(name);

        public void Dispose()
        {
            ImGui.EndGroup();
            Mark(name, text, ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), indexed: indexed);
        }
    }

    /// <summary>
    /// What only shows while <paramref name="under"/> allows it: <c>using (var on = Ui.Reveal(shown, tick)) if (on) { … }</c>.
    /// While the search reads the pages it shows anyway, so what's inside can be found, remembered as hidden under it.
    /// </summary>
    /// <param name="note">Why it's hidden, for the note under <paramref name="under"/> when it's picked; null works it out.</param>
    public static Revealed Reveal(bool shown, SettingRef under, string? note = null)
    {
        if (!Collecting) return new Revealed(shown, false);
        var hidden = !shown || (Revealing.Count > 0 && Revealing.Peek().Hidden);
        Revealing.Push((under.Name, hidden, note));
        return new Revealed(true, true);
    }

    /// <summary>Whether to draw what <see cref="Reveal"/> guards; the end of it.</summary>
    public readonly struct Revealed(bool shown, bool pushed) : IDisposable
    {
        public static implicit operator bool(Revealed r) => r.Shown;

        public bool Shown => shown;

        public void Dispose()
        {
            if (pushed && Revealing.Count > 0) Revealing.Pop();
        }
    }

    /// <summary>
    /// A slider as one setting: its name before it (in a column <paramref name="labelWidth"/> wide, or just ahead of
    /// it), and its explanation under it unless <paramref name="showText"/> is off (then only the search reads it).
    /// </summary>
    /// <param name="tag">The tour's "Recommended" tag after the slider; null on the settings pages.</param>
    public static bool SliderSetting(string label, string id, ref int value, int min, int max, string format, string? text,
        float labelWidth = 0, float width = 160, bool showText = true, Recommend? tag = null)
    {
        var s = S;
        using var setting = Setting(label, text);
        Text(label);
        if (labelWidth > 0) ImGui.SameLine(labelWidth * s);
        else ImGui.SameLine(0, 10 * s);
        ImGui.SetNextItemWidth(width * s);
        var changed = ImGui.SliderInt(id, ref value, min, max, format);
        Tag(tag);
        if (showText && text != null) Wrapped(text, Theme.Palette.TextMuted);
        return changed;
    }
}
