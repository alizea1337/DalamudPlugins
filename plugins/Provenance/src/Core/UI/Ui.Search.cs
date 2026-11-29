using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Provenance.Core.UI;

/// <summary>A setting as a page drew it during the search's unseen pass (<see cref="Ui.Collecting"/>).</summary>
/// <param name="Parent">The setting it shows under (it's hidden until that one is on or set to it); null for none.</param>
/// <param name="Hidden">It wasn't showing when it was read: another setting hides it right now.</param>
/// <param name="Toggle">A tick: "on" says what it does to the settings under it.</param>
internal sealed record SettingMark(string Name, string Text, string? Parent, bool Hidden, bool Toggle);

/// <summary>
/// The search's side of the widget kit. A setting's name and explanation are written once, where the page draws it:
/// <see cref="Checkbox"/> says them itself, anything else says them through <see cref="Found"/>, <see cref="Setting"/>
/// or <see cref="Section"/>. The settings search runs every page's drawing once without showing it to read them
/// (<see cref="Collecting"/>), and later asks the page it opens where one of them was drawn (<see cref="Seek"/>).
/// </summary>
internal static partial class Ui
{
    /// <summary>
    /// The pages are being drawn unseen so the search can read their settings: nothing shows and nothing can be
    /// clicked. A page leaves out what changes anything while this is on (a "page was opened" flag), and
    /// <see cref="Reveal"/> draws what's hidden behind another setting too.
    /// </summary>
    public static bool Collecting { get; private set; }

    private static readonly List<SettingMark> Marks = new();
    private static readonly Stack<(string? Parent, bool Hidden)> Revealing = new();
    private static string? lastMark;
    private static string? pageText;

    // Looking for settings on the page being drawn: by name, where each was drawn this frame.
    private static readonly Dictionary<string, (Vector2 Min, Vector2 Max)?> Sought = new();

    /// <summary>Starts reading a page's settings (the search's unseen pass).</summary>
    internal static void BeginCollect()
    {
        Collecting = true;
        Marks.Clear();
        Revealing.Clear();
        lastMark = null;
        pageText = null;
    }

    /// <summary>The page's settings in the order it drew them, and the explanation under its heading.</summary>
    internal static (IReadOnlyList<SettingMark> Marks, string? Heading) EndCollect()
    {
        Collecting = false;
        Revealing.Clear();
        return (Marks.ToArray(), pageText);
    }

    /// <summary>Looks for these settings while the page draws this frame; <see cref="FoundAt"/> says where they were.</summary>
    internal static void Seek(params string?[] names)
    {
        Sought.Clear();
        foreach (var n in names)
            if (n != null) Sought[n] = null;
    }

    /// <summary>Where a setting <see cref="Seek"/> asked for was drawn this frame, in screen space; null when it wasn't.</summary>
    internal static (Vector2 Min, Vector2 Max)? FoundAt(string name) => Sought.GetValueOrDefault(name);

    internal static void StopSeeking() => Sought.Clear();

    /// <summary>The item just drawn is the setting <paramref name="name"/>, explained by <paramref name="text"/>.</summary>
    public static void Found(string name, string? text = null) => Mark(name, text, ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), false);

    private static void Mark(string name, string? text, Vector2 min, Vector2 max, bool toggle)
    {
        if (Collecting)
        {
            var (parent, hidden) = Revealing.Count > 0 ? Revealing.Peek() : (null, false);
            Marks.Add(new SettingMark(name, text ?? "", parent, hidden, toggle));
            lastMark = name;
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
        return new SettingScope(name, text);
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
        return new SettingScope(title, text);
    }

    /// <summary>The end of a <see cref="Setting"/> or <see cref="Section"/>.</summary>
    public readonly struct SettingScope(string name, string? text) : IDisposable
    {
        public void Dispose()
        {
            ImGui.EndGroup();
            Found(name, text);
        }
    }

    /// <summary>
    /// What only shows while another setting allows it: <c>using (var on = Ui.Reveal(shown)) if (on) { … }</c>. While
    /// the search reads the pages it shows anyway, so what's inside can be found, remembered as hidden under
    /// <paramref name="under"/> (else the setting drawn just before).
    /// </summary>
    public static Revealed Reveal(bool shown, string? under = null)
    {
        if (!Collecting) return new Revealed(shown, false);
        var hidden = !shown || (Revealing.Count > 0 && Revealing.Peek().Hidden);
        Revealing.Push((under ?? lastMark, hidden));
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
}
