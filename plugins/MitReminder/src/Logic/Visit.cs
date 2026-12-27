namespace MitReminder.Logic;

internal sealed record Encounter(string Code, int Territory, int Duty, int Level)
{
    public static readonly Encounter[] All =
    [
        new("M9S", 1321, 1069, 100),
        new("M10S", 1323, 1071, 100),
        new("M11S", 1325, 1073, 100),
        new("M12S", 1327, 1075, 100),
        new("UCOB", 733, 280, 70),
        new("UWU", 777, 539, 70),
        new("TEA", 887, 694, 80),
        new("DSR", 968, 788, 90),
        new("TOP", 1122, 908, 90),
        new("FRU", 1238, 1006, 100),
        new("DMU", 1363, 1094, 100)
    ];

    public static Encounter? Find(string code) => Array.Find(All, fight => fight.Code == code);

    public static Encounter? Find(int territory, int duty)
    {
        foreach (var fight in All)
            if (fight.Territory == territory && fight.Duty == duty)
                return fight;
        return null;
    }
}

internal sealed class Visit
{
    public static readonly string[] Slots = ["MT", "OT", "H1", "H2", "M1", "M2", "R1", "R2"];
    public Encounter? Fight { get; private set; }
    public string? Slot { get; private set; }
    public bool FakeMelee { get; private set; }
    public bool AwaitingRole { get; private set; }

    public bool Enter(int territory, int duty)
    {
        var next = Encounter.Find(territory, duty);
        if (Fight == next)
            return false;

        Leave();
        Fight = next;
        AwaitingRole = Fight != null;
        return AwaitingRole;
    }

    public void Leave()
    {
        Fight = null;
        Skip();
    }

    public void Skip()
    {
        Slot = null;
        FakeMelee = false;
        AwaitingRole = false;
    }

    public void Confirm(string slot, bool fakeMelee = false)
    {
        if (Fight == null || !Slots.Contains(slot))
            throw new InvalidOperationException("Choose a supported duty and a valid position.");
        Slot = slot;
        FakeMelee = fakeMelee && slot is "M1" or "M2";
        AwaitingRole = false;
    }
}
