using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Provenance.Core.Logic.Character;

/// <summary>
/// Settings that differ per character, kept per character in the settings file and switched into the live settings (the
/// ones the rest of the plugin reads) when a character logs in. The live values always belong to one character, the
/// <see cref="Owner"/>: the logged-in one, and after a logout still the last one, so changes made on the title screen are
/// theirs. Every save keeps the live values with the owner. A character seen for the first time starts with
/// <see cref="NewCharacters"/>: the values from before they were kept per character, taken on the first load. Framework thread.
/// </summary>
/// <typeparam name="T">The per-character values; <c>read</c> makes a fresh copy, <c>write</c> copies one into the live settings.</typeparam>
public sealed class CharacterSwitch<T> where T : class
{
    /// <summary>The entry a character not seen yet starts from (no character key is empty).</summary>
    public const string NewCharacters = "";

    private readonly IDictionary<string, T> saved;
    private readonly Func<T> read;
    private readonly Action<T> write;

    /// <summary>The character logged in now (null while nobody is).</summary>
    public string? Active { get; private set; }

    /// <summary>
    /// Whose values the live settings hold, kept in the settings file so it survives a restart: the logged-in character, or
    /// after a logout the last one. <see cref="NewCharacters"/> before the first login on a new settings file (changes then
    /// are what characters start with). Null when it can't be told (a file from before it was kept, where two characters
    /// hold the live values): changes before the next login are kept with nobody then.
    /// </summary>
    public string? Owner { get; private set; }

    /// <param name="saved">The values per character key, from the settings file.</param>
    /// <param name="owner">The owner saved in the settings file; null in files from before it was kept.</param>
    /// <param name="read">A fresh copy of the live values (sets copied too, so no two entries share one).</param>
    /// <param name="write">Copies the values into the live settings (sets copied too).</param>
    /// <param name="same">Whether two entries hold the same values (to find the owner in files from before it was kept).</param>
    public CharacterSwitch(IDictionary<string, T> saved, string? owner, Func<T> read, Action<T> write, Func<T, T, bool> same)
    {
        this.saved = saved;
        this.read = read;
        this.write = write;
        // A file from before per-character values: what it holds becomes every character's start.
        if (!saved.ContainsKey(NewCharacters)) saved[NewCharacters] = read();
        Owner = owner ?? FindOwner(same);
    }

    /// <summary>
    /// With no owner in the file: every save kept the live values with the owner, so it's the one character whose entry
    /// matches them. With no character yet, the start for new characters.
    /// </summary>
    private string? FindOwner(Func<T, T, bool> same)
    {
        var characters = saved.Where(e => e.Key != NewCharacters).ToList();
        if (characters.Count == 0) return NewCharacters;
        var live = read();
        var matches = characters.Where(e => same(e.Value, live)).Take(2).ToList();
        return matches.Count == 1 ? matches[0].Key : null;
    }

    /// <summary>
    /// Every frame, with the logged-in character's key (null while nobody is). On a login the live values are kept with
    /// their owner, then the new character's are switched in. True when it switched or logged out (save then).
    /// </summary>
    public bool Observe(string? key)
    {
        if (key == Active) return false;
        Capture();
        Active = key;
        if (key != null)
        {
            write(saved.TryGetValue(key, out var mine) ? mine : saved[NewCharacters]);
            Owner = key;
        }
        return true;
    }

    /// <summary>Before every save: the live values are kept with their owner (nothing while that's unknown).</summary>
    public void Capture()
    {
        if (Owner is { } key) saved[key] = read();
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
