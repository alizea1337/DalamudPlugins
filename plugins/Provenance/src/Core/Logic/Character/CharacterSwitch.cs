using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace Provenance.Core.Logic.Character;

/// <summary>
/// Settings that differ per character, kept per character in the settings file and switched into the live settings (the
/// ones the rest of the plugin reads) when a character logs in. While one is logged in, every save keeps the live values
/// with it; at logout they are kept once more and the live values stay as they were until the next login. A character
/// seen for the first time starts with <see cref="NewCharacters"/>: the values from before they were kept per character,
/// taken on the first load and never changed after. Framework thread.
/// </summary>
/// <typeparam name="T">The per-character values; <c>read</c> makes a fresh copy, <c>write</c> copies one into the live settings.</typeparam>
public sealed class CharacterSwitch<T> where T : class
{
    /// <summary>The entry a character not seen yet starts from (no character key is empty).</summary>
    public const string NewCharacters = "";

    private readonly IDictionary<string, T> saved;
    private readonly Func<T> read;
    private readonly Action<T> write;

    /// <summary>The character whose values the live settings hold (null: nobody's, before the first login and after a logout).</summary>
    public string? Active { get; private set; }

    /// <param name="saved">The values per character key, from the settings file.</param>
    /// <param name="read">A fresh copy of the live values (sets copied too, so no two entries share one).</param>
    /// <param name="write">Copies the values into the live settings (sets copied too).</param>
    public CharacterSwitch(IDictionary<string, T> saved, Func<T> read, Action<T> write)
    {
        this.saved = saved;
        this.read = read;
        this.write = write;
        // A file from before per-character values: what it holds becomes every character's start.
        if (!saved.ContainsKey(NewCharacters)) saved[NewCharacters] = read();
    }

    /// <summary>
    /// Every frame, with the logged-in character's key (null while nobody is). On a change the live values are kept with
    /// the character they belong to, then the new character's are switched in. True when it switched (save then).
    /// </summary>
    public bool Observe(string? key)
    {
        if (key == Active) return false;
        Capture();
        Active = key;
        if (key != null) write(saved.TryGetValue(key, out var mine) ? mine : saved[NewCharacters]);
        return true;
    }

    /// <summary>Before every save: the live values are kept with the logged-in character (nothing while nobody is).</summary>
    public void Capture()
    {
        if (Active is { } key) saved[key] = read();
    }
}

/// <summary>
/// The key per-character settings are kept under: a hash of the character's content id and a random salt made once per
/// settings file, so a key seen without that file (in a log or a bug report) can't be turned back into the content id.
/// </summary>
public static class CharacterKey
{
    public static string For(ulong contentId, string salt)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{salt}:{contentId}")), 0, 8);

    public static string NewSalt() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
}
