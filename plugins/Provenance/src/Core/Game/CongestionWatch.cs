using System;
using System.Threading;
using Dalamud.Game.Chat;

namespace Provenance.Core.Game;

/// <summary>
/// Hears the game refuse a teleport or zone change under heavy server load (LogMessage <see cref="LogMessageId"/>: "Due to extreme
/// server load, you were unable to leave this area. Please try again later."). It listens only while a trip waits for such a move
/// (<see cref="Start"/> / <see cref="Stop"/>, counted so nested trips don't end each other's), and remembers when it last heard it
/// (<see cref="SeenSince"/>).
/// </summary>
internal static class CongestionWatch
{
    /// <summary>LogMessage row 754.</summary>
    public const uint LogMessageId = 754;

    private static int watchers;
    private static long lastSeen = long.MinValue;

    public static void Start()
    {
        if (watchers++ == 0) Services.Chat.LogMessage += OnLogMessage;
    }

    public static void Stop()
    {
        if (watchers == 0) return;
        if (--watchers == 0) Services.Chat.LogMessage -= OnLogMessage;
    }

    /// <summary>Plugin.cs, on unload.</summary>
    public static void Forget()
    {
        if (watchers > 0) Services.Chat.LogMessage -= OnLogMessage;
        watchers = 0;
    }

    /// <summary>Whether the refusal was heard at or after <paramref name="since"/> (<see cref="Environment.TickCount64"/> milliseconds).</summary>
    public static bool SeenSince(long since) => Volatile.Read(ref lastSeen) >= since;

    private static void OnLogMessage(ILogMessage message)
    {
        if (message.LogMessageId == LogMessageId) Volatile.Write(ref lastSeen, Environment.TickCount64);
    }
}
