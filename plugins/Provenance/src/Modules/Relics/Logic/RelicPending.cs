using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Relics.Logic;

public enum RelicDecision { Accept, Convert, Deliver, UpdateGearset, OpenCoffer, BuyBase, Barter, BuySupply }
internal enum Receipt { Wait, Pause, Confirmed }

/// <summary>Saved *before* a click. Even an unchanged inventory on restart does not prove a click was lost.</summary>
public sealed class RelicPending
{
    internal const string GearsetYes = "gearsetYes";
    public RelicDecision Decision { get; set; }
    public bool GearsetAnswered { get; set; }
    public uint Outgoing { get; set; }
    public uint Incoming { get; set; }
    public int Gearset { get; set; } = -1;
    public int Before { get; set; }
    public int BeforeIncoming { get; set; }
    public int Price { get; set; }
    public Dictionary<int, int> Ratings { get; set; } = new();
    public Dictionary<uint, int> Components { get; set; } = new();
    public string Button { get; set; } = "";

    // A window id only identifies the live prompt. A restart can only reconcile the saved decision.
    internal ushort AnsweredWindow { get; set; }
    internal bool WaitingForClose(ushort window, string button)
        => window != 0 && window == AnsweredWindow && button == Button;

    // The absence of this quest was checked immediately before accepting.
    internal static RelicPending Accept(RelicStage stage) => new() { Decision = RelicDecision.Accept, Incoming = stage.Quest };

    internal static RelicPending Delivery(RelicStage stage, RelicStock stock) => new()
    {
        Decision = RelicDecision.Deliver, Outgoing = stage.Previous, Incoming = stage.Tool,
        Before = stock.Count(stage.Previous) ?? -1, BeforeIncoming = stock.Count(stage.Tool) ?? -1,
        Components = stage.Components.ToDictionary(c => c.Item, stock.PaymentCount),
    };

    internal static RelicPending Barter(RelicStock stock, RelicBatch trade) => new()
    {
        Decision = RelicDecision.Barter, Outgoing = trade.Cost.Item, Incoming = trade.Output,
        Components = trade.Cost.Extra is { } extra ? new() { [extra.Item] = stock.BagCount(extra.Item) } : new(),
        Before = stock.BagCount(trade.Cost.Item), BeforeIncoming = stock.BagCount(trade.Output), Quantity = trade.Count,
    };

    public int Quantity { get; set; }
    public RelicSupplyOrder? Supply { get; set; }

    internal static RelicPending Conversion(RelicStock stock, uint item, uint component) => new()
    {
        Decision = RelicDecision.Convert, Outgoing = item, Incoming = component,
        Ratings = Counts(stock, item), BeforeIncoming = stock.BagCount(component),
    };

    private static Dictionary<int, int> Counts(RelicStock stock, uint item)
        => stock.Slots.Where(s => s.Place == RelicPlace.Bag && s.Item == item && s.Rating.HasValue)
            .GroupBy(s => s.Rating!.Value).ToDictionary(g => g.Key, g => g.Sum(s => s.Count));

    internal Receipt Check(RelicStage stage, RelicStock stock, uint job, uint? acceptedAs, bool resume = false, uint coffer = 0)
    {
        if (acceptedAs != null && acceptedAs != job) return Receipt.Pause;
        var confirmed = stock.Loaded && Decision switch
        {
            RelicDecision.OpenCoffer => stage.Number == 1 && coffer != 0 && Outgoing == coffer && Incoming == stage.Previous
                && Before == 1 && BeforeIncoming == 0 && stock.Count(Outgoing) == 0
                && stock.Unique(Incoming) is { Count: 1, Hq: false, Rating: null } tool && tool.Job == job,
            RelicDecision.Accept => Incoming == stage.Quest && acceptedAs == job,
            RelicDecision.Barter => (stage.Quest == 0 || acceptedAs == job) && Quantity > 0 && stage.Components.Any(c =>
                c.Item == Incoming && c.Barter is { } price && price.Item == Outgoing
                && Quantity <= c.Quantity && Before >= Quantity * price.PerComponent
                && stock.BagCount(Outgoing) == Before - Quantity * price.PerComponent
                && (price.Extra is not { } extra || Components.TryGetValue(extra.Item, out var before)
                        && before >= (long)Quantity * extra.Count && stock.BagCount(extra.Item) == before - (long)Quantity * extra.Count)
                    && stock.BagCount(Incoming) == BeforeIncoming + Quantity),
            RelicDecision.Convert => (stage.Quest == 0 || acceptedAs == job) && Converted(stage, stock),
            RelicDecision.Deliver => Outgoing == stage.Previous && Incoming == stage.Tool && BeforeIncoming == 0
                && (Outgoing == 0 ? stage.Series == RelicSeries.Resplendent && Before == 0 : Before == 1 && stock.Count(Outgoing) == 0)
                && stock.Count(Incoming) == 1
                && stage.Components.All(c => Components.TryGetValue(c.Item, out var before)
                    && before >= c.Quantity && stock.PaymentCount(c) == before - c.Quantity),
            _ => false,
        };
        return confirmed ? Receipt.Confirmed : resume ? Receipt.Pause : Receipt.Wait;
    }

    private bool Converted(RelicStage stage, RelicStock stock)
    {
        var source = stage.Conversions.FirstOrDefault(c => c.Item == Incoming)?.Sources.FirstOrDefault(s => s.Item == Outgoing);
        if (source == null) return false;
        // The player can change the selected copy. Verify exactly one missing rating and its actual payment.
        var after = Counts(stock, Outgoing);
        if (after.Keys.Except(Ratings.Keys).Any()) return false;
        var payment = 0;
        foreach (var (rating, count) in Ratings)
        {
            var difference = count - after.GetValueOrDefault(rating);
            if (difference == 0) continue;
            if (difference != 1 || payment != 0) return false;
            payment = source.Rating.Payout(rating);
            if (payment <= 0) return false;
        }
        return payment > 0 && stock.BagCount(Incoming) == BeforeIncoming + payment;
    }
}
