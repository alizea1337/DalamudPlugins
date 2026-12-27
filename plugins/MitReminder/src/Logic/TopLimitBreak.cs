namespace MitReminder.Logic;

// LPDU TOP P6, sheet rows 2, 9 and 10. The priority tank takes the first two calls.
// Project generated labels from the current jobs. Imported text stays intact for editing and sharing.
internal sealed record TopLimitBreak(string Slot, string Job, string Action, int Priority)
{
    public static bool Applies(Plan plan) => plan.Fight == "TOP" &&
        plan.TimelineVersion?.EndsWith(" / LPDU TOP · Tank timings v1", StringComparison.Ordinal) == true;

    private static TopLimitBreak? Tank(Plan plan, string slot) => plan.Jobs?.GetValueOrDefault(slot) switch
    {
        "WAR" => new(slot, "WAR", "Land Waker", 1),
        "DRK" => new(slot, "DRK", "Dark Force", 2),
        "PLD" => new(slot, "PLD", "Last Bastion", 3),
        "GNB" => new(slot, "GNB", "Gunmetal Soul", 4),
        _ => null
    };

    public static TopLimitBreak? Owner(Plan plan, bool last)
    {
        var mt = Tank(plan, "MT");
        var ot = Tank(plan, "OT");
        if (mt == null || ot == null || mt.Job == ot.Job)
            return null;
        return (mt.Priority < ot.Priority) != last ? mt : ot;
    }

    public static string EventName(string? id) => id switch
    {
        "p6-7ba1-1" or "p6-7ba1-1-cast" or "p6-lb3-1" => "Cosmo Memory",
        "p6-7bb6-1" or "p6-7bb6-1-cast" or "p6-lb3-2" => "Magic Number 1",
        "p6-7bb6-2" or "p6-7bb6-2-cast" or "p6-lb3-3" => "Magic Number 2",
        _ => ""
    };

    public static string Label(Plan plan, Mechanic hit)
    {
        if (hit.Phase != "P6" || !Applies(plan))
            return hit.Name;
        static bool TankJob(string job) => job is "WAR" or "DRK" or "PLD" or "GNB";
        if (hit.Id == "p6-lb-order" && hit.Name.Split(" · ") is ["LB3 order", var jobs] &&
            jobs.Split(" / ") is [var a, var b, var c] && a == b && TankJob(a) && TankJob(c))
            return Owner(plan, false) is { } first && Owner(plan, true) is { } last
                ? $"LB3 order · {first.Job} / {first.Job} / {last.Job}" : "LB3 order · Confirm tank jobs";

        string name = EventName(hit.Id);
        if (name == "")
            return hit.Name;
        var tank = Owner(plan, hit.Id is "p6-7bb6-2" or "p6-7bb6-2-cast" or "p6-lb3-3");
        string who = tank == null ? "Confirm tank" : $"{tank.Slot} {tank.Job}";
        var parts = hit.Name.Split(" · ");
        if (parts is [var marker, var ability] && ability == name &&
            marker.Split(' ') is ["LB3", "MT" or "OT", var job] && TankJob(job))
            return $"LB3 {who} · {name}";
        if ((parts.Length == 2 || parts is [_, "Cast", _]) && parts[0] == name &&
            parts[^1].Split(' ') is ["MT" or "OT", var owner, "LB3"] && TankJob(owner))
            return $"{name}{(parts.Length == 3 ? " · Cast" : "")} · {who} LB3";
        return hit.Name;
    }
}
