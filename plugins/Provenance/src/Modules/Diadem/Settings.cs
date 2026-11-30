using System;
using System.Collections.Generic;
using Provenance.Modules.Diadem.Logic;

namespace Provenance.Modules.Diadem;

public enum DiademGoal { Gather, Shopping, Fortune }
public enum FortuneStamp { ChooseInGame, Left, Right }

[Serializable]
public sealed class RestorationWish
{
    public uint ItemId { get; set; }
    public int Count { get; set; } = 1;
}

[Serializable]
public sealed class DiademSettings
{
    public DiademGoal Goal { get; set; }
    public uint GatherItem { get; set; }
    public int GatherCount { get; set; } = 50;
    public bool InspectAfterGathering { get; set; } = true;
    public bool UseAuger { get; set; }
    public FortuneStamp Stamp { get; set; }
    public uint FortuneRecipe { get; set; }
    public List<RestorationWish> Shopping { get; set; } = [];
    // A client or plugin restart can happen between the click and the receipt.
    public RestorationReceipt? PendingPurchase { get; set; }
    public ulong PurchaseOwner { get; set; }
}
