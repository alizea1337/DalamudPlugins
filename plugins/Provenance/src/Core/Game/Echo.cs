using System;
using Dalamud.Game.Text.SeStringHandling;

namespace Provenance.Core.Game;

/// <summary>
/// Provenance's own updates in the chat ("Run started for …", "Stopped.", "Arrived."), which the player can turn off on
/// Settings, General. Errors and answers to /prov commands don't come through here: they always show.
/// </summary>
internal static class Echo
{
    /// <summary>Whether updates show in the chat (Settings, General: "Updates in the chat").</summary>
    public static Func<bool> Enabled { get; set; } = () => true;

    /// <summary>An update with Provenance's prefix, when updates are on.</summary>
    public static void Print(string text)
    {
        if (Enabled()) Services.Chat.Print("[Provenance] " + text);
    }

    /// <summary>An update already built with its prefix (coloured), when updates are on.</summary>
    public static void Print(SeString text)
    {
        if (Enabled()) Services.Chat.Print(text);
    }
}
