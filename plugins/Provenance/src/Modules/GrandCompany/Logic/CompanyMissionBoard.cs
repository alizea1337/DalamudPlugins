using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.GrandCompany.Logic;

internal readonly record struct CompanyMissionRow(int Position, uint ItemId, int Quantity, bool Available,
    bool Bonus, int Seals, int Experience, bool JobUnlocked)
{
    /// <summary>The officer's detail record gives the base payout before the gold star.</summary>
    public int? NormalQualitySeals(uint detailItem, int detailQuantity, int baseSeals)
    {
        if (detailItem != ItemId || detailQuantity != Quantity || baseSeals <= 0) return null;
        var payout = (long)baseSeals * (Bonus ? 2 : 1);
        return payout <= int.MaxValue && (Seals == baseSeals || Seals == payout) ? (int)payout : null;
    }
}

internal enum OfficerBoard { Foreign, Waiting, Ready }

/// <summary>The eight supply and three provisioning slots on the personnel officer's board.</summary>
internal sealed class CompanyMissionBoard
{
    public const int Slots = 11;
    private DateTimeOffset? windowReset;

    private (ulong Character, ushort Window, byte Company) owner;
    private CompanyDay? candidate;
    private ulong sampledFrame;
    private long stableSince;

    public void Closed() { windowReset = null; candidate = null; }

    public CompanyDay? Unreadable() { candidate = null; return null; }

    internal static bool WithOfficer(ulong officer, ulong target, ulong scene)
        => officer != 0 && (scene is 0 or 0xE0000000 ? target == officer : scene == officer);

    public static OfficerBoard Inspect(bool withOfficer, ushort expectedWindow, ushort window, byte company, CompanyDay? rows)
    {
        if (!withOfficer || window == 0 || expectedWindow != 0 && window != expectedWindow) return OfficerBoard.Foreign;
        return rows?.Company == company ? OfficerBoard.Ready : OfficerBoard.Waiting;
    }

    public CompanyDay? ReadStable(byte company, DateTimeOffset now, ReadOnlySpan<CompanyMissionRow> rows,
        ulong character, ushort window, ulong frame, long milliseconds)
    {
        if (owner != (character, window, company)) Closed();
        owner = (character, window, company);
        var day = Read(company, now, rows);
        if (day == null || candidate == null || !candidate.Requests.SequenceEqual(day.Requests))
        {
            sampledFrame = frame;
            stableSince = milliseconds;
            candidate = day;
            return null;
        }
        return sampledFrame != frame && milliseconds - stableSince >= 400 ? day : null;
    }

    public CompanyDay? Read(byte company, DateTimeOffset now, ReadOnlySpan<CompanyMissionRow> rows)
    {
        if (company is < 1 or > 3 || rows.Length != Slots) return null;
        var reset = new DateTimeOffset(now.UtcDateTime.Date.AddHours(20), TimeSpan.Zero);
        if (now >= reset) reset = reset.AddDays(1);
        windowReset ??= reset;
        if (windowReset != reset) return null;

        var requests = new List<CompanyRequest>(Slots);
        var seen = 0;
        foreach (var row in rows)
        {
            if (row.ItemId == 0) continue; // Empty slots carry no job or completion information.
            if ((uint)row.Position >= Slots) return null;
            var bit = 1 << row.Position;
            if ((seen & bit) != 0) return null;
            seen |= bit;
            if (!row.JobUnlocked || !row.Available) continue;
            if (row.Quantity is <= 0 or > byte.MaxValue || row.Seals < 0 || row.Experience < 0) return null;
            requests.Add(new CompanyRequest((uint)(row.Position + 8), row.ItemId, row.Quantity, row.Bonus, row.Seals, row.Experience));
        }
        return new CompanyDay(company, reset, requests);
    }
}
