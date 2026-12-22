using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core;
using Provenance.Core.Logic.Production;
using Provenance.Core.Workers;
using Provenance.Modules.Levequests.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Levequests.Run;

/// <summary>
/// One production pass for a leve's shortfall: the core's production worker (<see cref="Preparation"/>) with the leve's
/// wordings and its log. It never crafts with the copies the hand-in takes; after the pass the run checks the bags with
/// the start gate before it goes on (<see cref="DeliveryPlan.AfterPass"/>). Framework thread.
/// </summary>
internal sealed class LevePreparation
{
    private readonly Preparation work;

    public LevePreparation(CoreContext core) => work = new Preparation(core, "levequests", Texts);

    public bool Active => work.Active;
    public bool Finished => work.Finished;
    public string? Failure => work.Failure;
    public bool NeedsReview => work.NeedsReview;
    public bool MidCraft => work.MidCraft;
    public bool CanEndNow => work.CanEndNow;
    public string Status => work.Status;

    /// <summary>The production plan for these short items from the bags now, with every reason it can't be produced; null while the game data loads.</summary>
    public static ProductionPreview? Preview(CoreContext core, IReadOnlyList<ShortItem> shortItems) => Preparation.Preview(core, Items(shortItems), Texts());

    /// <param name="shortItems">What the leve is still short of (<see cref="DeliveryPlan.Missing"/>).</param>
    /// <param name="handInCopies">The copies of each leve item, by quality, the hand-in takes: production never uses them.</param>
    /// <param name="highQualityForNormal">The player lets high quality fill normal slots.</param>
    /// <param name="gilLeft">What the run may still spend, read afresh each time (<see cref="LeveRunState.GilLeft"/>): null for no limit.</param>
    public void Begin(IReadOnlyList<ShortItem> shortItems, IReadOnlyDictionary<(uint Item, bool Hq), int> handInCopies, bool highQualityForNormal,
        Func<long?> gilLeft)
        => work.Begin(Items(shortItems), handInCopies, highQualityForNormal, gilLeft);

    /// <summary>A run starts: vendors that turned the last one away get their chance again.</summary>
    public void ForgetTurnedAway() => work.ForgetTurnedAway();

    public void Tick() => work.Tick();

    /// <summary>A craft or a catch under way ends first, and a vendor's windows are left; walking and travelling stop at once.</summary>
    public void RequestStop(string? reason) => work.RequestStop(reason);

    /// <summary>Stops at once (unloading): nothing is waited for.</summary>
    public void Cancel() => work.Cancel();

    private static List<ProductionItem> Items(IReadOnlyList<ShortItem> shortItems)
        => shortItems.Select(s => new ProductionItem(s.ItemId, s.Hq, s.Count)).ToList();

    private static PreparationTexts Texts() => new(
        Checking: L("Checking what the leve still needs"),
        TimedOut: status => L($"Timed out while making the leve's items ({status})."),
        Fishing: L("Fishing for the leve"),
        BagsUnreadable: L("Couldn't read the bags for the leve's items."),
        FieldWorkLeft: L("Couldn't gather or catch everything the leve needs."),
        Crafting: L("Crafting the leve's items"),
        Released: L("the leve's production ended"),
        Done: L("The leve's items are made"),
        GetYourself: name => L($"{name}: get it yourself first (a leve run only crafts, gathers, fishes and buys from vendors)."));
}
