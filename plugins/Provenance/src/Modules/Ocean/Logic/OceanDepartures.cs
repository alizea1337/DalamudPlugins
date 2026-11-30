using System;

namespace Provenance.Modules.Ocean.Logic;

/// <summary>The Endeavor registers for fifteen minutes every two hours, on the even UTC hours.</summary>
// https://na.finalfantasyxiv.com/lodestone/topics/detail/b0151eaed1faecb46061b947cf9c08bed75d230d
public static class OceanDepartures
{
    public static DateTimeOffset NextRegistration(DateTimeOffset now)
    {
        var utc = now.UtcDateTime;
        var opens = new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour / 2 * 2, 0, 0, TimeSpan.Zero);
        return now < opens.AddMinutes(15) ? opens : opens.AddHours(2);
    }

    /// <summary>Zero-based IKDRouteTable row for the start of this registration window.</summary>
    public static int TableIndex(DateTimeOffset opens, int tableSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tableSize);
        // The schedule's row zero falls on Unix second 748800, then repeats after all rows.
        // https://github.com/Ottermandias/GatherBuddy/blob/main/GatherBuddy/Plugin/OceanUptime.cs
        // Also checked all 144 current slots against https://oceanfishing.boats/scripts/indigooceancalculator.js
        var slot = (opens.ToUnixTimeSeconds() - 748800) / 7200;
        return (int)((slot % tableSize + tableSize) % tableSize);
    }
}
