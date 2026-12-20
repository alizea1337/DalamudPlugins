using System;
using System.Collections.Generic;

namespace Provenance.Modules.Deliveries;

/// <summary>Custom deliveries (Expeditions): what the week's deliveries aim for, which clients, and how.</summary>
[Serializable]
public sealed class DeliverySettings
{
    /// <summary>
    /// The goal picked; null: "Rank up" while any client is below the top level, otherwise "Scrips". Per character, with
    /// <see cref="LeftOut"/>: the logged-in character's, from <see cref="Configuration.PerCharacter"/>; saved here as the
    /// last one's, and the source of every character's start in files from before.
    /// </summary>
    public Logic.DeliveryGoal? Goal { get; set; }
    public Logic.DeliveryTitleHistory TitleHistory { get; set; } = new();
    /// <summary>Clients left out (SatisfactionNpc rows); every other client takes part.</summary>
    public HashSet<uint> LeftOut { get; set; } = new();
    /// <summary>Fish only when neither the crafted nor the gathered request can be done.</summary>
    public bool PreferCraftGather { get; set; } = true;
    /// <summary>Allow scrips above the cap to be lost on any custom delivery.</summary>
    public bool HandInLosingScrips { get; set; }
    /// <summary>Under "Rank up", deliver to clients below the top level even when the scrips would go over the cap.</summary>
    public bool DeliverAnywayWhileRanking { get; set; }
    /// <summary>Pause the run for a client's rank-up cutscene, so it can be watched; otherwise the run carries on after it.</summary>
    public bool PauseForCutscenes { get; set; }
    /// <summary>Food and medicine may be used to reach a higher collectability tier (not when ranking up: any tier does).</summary>
    public bool UseConsumables { get; set; } = true;
}
