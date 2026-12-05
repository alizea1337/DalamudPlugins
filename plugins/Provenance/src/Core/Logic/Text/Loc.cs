using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace Provenance.Core.Logic.Text;

/// <summary>The languages Provenance's own text comes in. Item, place and quest names always come from the game.</summary>
public enum UiLanguage
{
    /// <summary>The game's language when Provenance has it (German), otherwise English.</summary>
    Automatic,
    English,
    German,
}

/// <summary>
/// Provenance's own text in the language picked on Settings, Interface. Code writes the English text and wraps it:
/// <c>L("Start")</c>, or with values <c>L($"Craft {n} of {total}")</c>. The English text is the key; values become
/// numbered places ("Craft {0} of {1}"), so the German table can put them where German wants them, and numbers and dates
/// are written the language's way. A text the table lacks shows in English.
/// </summary>
public static class Loc
{
    private static readonly CultureInfo EnglishCulture = CultureInfo.GetCultureInfo("en-GB");
    private static readonly CultureInfo GermanCulture = CultureInfo.GetCultureInfo("de-DE");
    private static IReadOnlyDictionary<string, string>? table;

    /// <summary>The language in use now (never <see cref="UiLanguage.Automatic"/>).</summary>
    public static UiLanguage Current { get; private set; } = UiLanguage.English;

    /// <summary>How numbers and dates are written in the language in use.</summary>
    public static CultureInfo Culture => Current == UiLanguage.German ? GermanCulture : EnglishCulture;

    /// <summary>The language a setting means: Automatic follows the game when Provenance has its language.</summary>
    public static UiLanguage Resolve(UiLanguage setting, bool gameIsGerman)
        => setting == UiLanguage.Automatic ? gameIsGerman ? UiLanguage.German : UiLanguage.English : setting;

    /// <summary>Switches to <paramref name="language"/>, with its table (English text to the language's text; null for English).</summary>
    public static void Use(UiLanguage language, IReadOnlyDictionary<string, string>? german)
    {
        Current = language == UiLanguage.German ? UiLanguage.German : UiLanguage.English;
        table = Current == UiLanguage.German ? german : null;
    }

    /// <summary>A text without values, in the language in use.</summary>
    public static string L(string english) => table != null && table.TryGetValue(english, out var t) ? t : english;

    /// <summary>A text with values (<c>L($"Craft {n} of {total}")</c>), in the language in use.</summary>
    public static string L(ref LocText text) => text.Finish();

    /// <summary>The key a text with values is filed under: its literal parts with numbered places for the values.</summary>
    public static string Lookup(string template) => table != null && table.TryGetValue(template, out var t) ? t : template;
}

/// <summary>
/// Turns <c>$"Craft {n} of {total:N0}"</c> into the key "Craft {0} of {1:N0}" and the values, then writes the text in
/// the language in use (<see cref="Loc.L(ref LocText)"/>).
/// </summary>
[InterpolatedStringHandler]
public ref struct LocText
{
    private readonly StringBuilder template;
    private readonly List<object?> values;

    public LocText(int literalLength, int formattedCount)
    {
        template = new StringBuilder(literalLength + formattedCount * 4);
        values = new List<object?>(formattedCount);
    }

    public void AppendLiteral(string s) => template.Append(s.Replace("{", "{{").Replace("}", "}}"));

    public void AppendFormatted<T>(T value) => Place(value, 0, null);
    public void AppendFormatted<T>(T value, string? format) => Place(value, 0, format);
    public void AppendFormatted<T>(T value, int alignment) => Place(value, alignment, null);
    public void AppendFormatted<T>(T value, int alignment, string? format) => Place(value, alignment, format);
    public void AppendFormatted(string? value) => Place(value, 0, null);

    private void Place(object? value, int alignment, string? format)
    {
        template.Append('{').Append(values.Count);
        if (alignment != 0) template.Append(',').Append(alignment);
        if (format != null) template.Append(':').Append(format);
        template.Append('}');
        values.Add(value);
    }

    /// <summary>The key, as the German table files it.</summary>
    public readonly string Template => template.ToString();

    internal readonly string Finish()
    {
        var key = template.ToString();
        var text = Loc.Lookup(key);
        try { return string.Format(Loc.Culture, text, values.ToArray()); }
        // A translation with a broken place falls back to the English text rather than failing a page.
        catch (FormatException) { return string.Format(Loc.Culture, key, values.ToArray()); }
    }
}
