using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Text;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Logic;

internal enum RelicPlace { Bag, Chest, Equipped }

// Only pages read for this character since login count. Owner zero stands for the saddlebags.
internal sealed class RelicStorage
{
    private readonly Dictionary<(ulong Owner, int Page), HashSet<uint>> pages = new();
    private readonly DateTime session = DateTime.UtcNow;
    private readonly Dictionary<ulong, DateTime> checkedAt = new();
    private readonly Dictionary<ulong, HashSet<uint>> deposits = new();
    private readonly HashSet<ulong> incomplete = [];

    internal void Observe(ulong owner, int page, HashSet<uint> bases) => pages[(owner, page)] = bases;
    internal HashSet<uint> Stored => pages.Values.Concat(deposits.Values).SelectMany(items => items).ToHashSet();

    // A transfer can empty the source before the destination is readable. Until all pages
    // agree, keep known tools and add only positive evidence from this observation.
    internal bool ObservePages(ulong owner, IReadOnlyList<HashSet<uint>?> current)
    {
        if (current.Count == 0 || current.Any(page => page == null) || pages.Keys.Any(key => key.Owner == owner && key.Page >= current.Count))
        {
            incomplete.Add(owner);
            for (var i = 0; i < current.Count; i++)
                if (current[i] is { } seen)
                {
                    if (!pages.TryGetValue((owner, i), out var known)) pages[(owner, i)] = known = [];
                    known.UnionWith(seen);
                }
            return false;
        }
        incomplete.Remove(owner);
        for (var i = 0; i < current.Count; i++) Observe(owner, i, current[i]!);
        return true;
    }

    // The bell can see a later deposit while Relics is closed. Its cache cannot certify every page.
    internal void ObserveCache(ulong owner, DateTime seen, IEnumerable<uint> bases)
    {
        if (seen <= checkedAt.GetValueOrDefault(owner, session)) return;
        if (!deposits.TryGetValue(owner, out var stored)) deposits[owner] = stored = [];
        stored.UnionWith(bases);
    }

    internal void ReadRetainer(ulong owner, DateTime now)
    {
        checkedAt[owner] = now;
        deposits.Remove(owner);
    }

    internal bool Complete(int bags, IReadOnlyList<ulong>? retainers, int perRetainer) =>
        retainers != null && Seen(0, bags) && retainers.All(id => id != 0 && Seen(id, perRetainer));

    private bool Seen(ulong id, int count) => !incomplete.Contains(id) && Enumerable.Range(0, count).All(page => pages.ContainsKey((id, page)));
}

internal readonly record struct RelicGearset(int Index, uint Job, uint Tool);

internal sealed record RelicSlot(uint Item, int Count, RelicPlace Place, int Container, int Slot,
    uint Job = 0, bool Usable = true, bool Protected = false, bool Hq = false, int? Rating = null, bool Registered = false);

/// <summary>One frame. Includes main hands and, for production, the crystal pouch.</summary>
internal sealed record RelicStock(bool Loaded, IReadOnlyList<RelicSlot> Slots, ItemReservations Reservations)
{
    public IReadOnlyList<RelicGearset> Gearsets { get; init; } = [];
    public bool GearsetUpdatesAvailable { get; init; }

    public bool OtherClass(uint job, uint item) => Gearsets.Any(set => set.Tool == item && set.Job != job);

    public List<int> GearsetsToUpdate(uint job, uint item) =>
        Gearsets.Where(set => set.Job == job && set.Tool == item).Select(set => set.Index).ToList();

    public bool Protected(RelicSlot slot) => slot.Protected || OtherClass(slot.Job, slot.Item)
        || slot.Registered && (slot.Job == 0 || !Gearsets.Any(set => set.Job == slot.Job && set.Tool == slot.Item));

    public int? Count(uint item) => Loaded ? Slots.Where(s => s.Item == item).Sum(s => s.Count) : null;

    public int BagCount(uint item, bool hq = false) => Slots.Where(s => s.Place == RelicPlace.Bag && s.Item == item && s.Hq == hq && s.Rating == null)
        .Sum(s => s.Count);

    public int FreeInBags(uint item, bool hq = false) =>
        ItemReservations.Free(BagCount(item, hq), Reservations.Held(item, hq, RelicExchange.Owner));

    public Dictionary<RelicQuality, int> LowCopies(RelicStage stage)
    {
        var counts = new Dictionary<RelicQuality, int>();
        foreach (var source in stage.Conversions.SelectMany(c => c.Sources))
        {
            if (Reservations.HeldCollectables(source.Item, RelicExchange.Owner) > 0) continue;
            foreach (var slot in Slots)
                if (slot.Place == RelicPlace.Bag && slot.Item == source.Item && slot.Rating is { } rating
                    && RelicQuality.Review(slot.Item, rating, source.Rating) is { } low)
                    counts[low] = counts.GetValueOrDefault(low) + slot.Count;
        }
        return counts;
    }

    public RelicSlot? Unique(uint item, bool hqOnly = false)
    {
        if (!Loaded) return null;
        RelicSlot? found = null;
        foreach (var slot in Slots)
        {
            if (slot.Item != item || hqOnly && !slot.Hq) continue;
            if (found != null) return null;
            found = slot;
        }
        return found;
    }

    public uint Spare(uint job, RelicStage stage) => !Loaded ? 0 :
        Slots.Where(s => s.Job == job && s.Usable && s.Item != stage.Previous && s.Item != stage.Tool
            && s.Count == 1 && s.Rating == null && Unique(s.Item) != null
            && Reservations.Held(s.Item, s.Hq, RelicExchange.Owner) == 0)
            .OrderByDescending(s => s.Place == RelicPlace.Equipped).Select(s => s.Item).FirstOrDefault();

    // A copied hand-in entry need not identify the source. Refuse even a second matching stack.
    public RelicSlot? Source(uint item, int quantity, bool hq = false)
    {
        if (!Loaded) return null;
        var slot = Unique(item, hqOnly: hq);
        if (slot is not { Rating: null } || slot.Hq != hq || Protected(slot) || slot.Place == RelicPlace.Equipped
            || slot.Place == RelicPlace.Chest && slot.Job == 0
            || !ItemReservations.CanSpend(slot.Count, Reservations.Held(item, hq, RelicExchange.Owner), quantity))
            return null;
        return slot;
    }

    internal RelicComponent Payment(RelicComponent component) =>
        component.EitherQuality && BagCount(component.Item) == 0 && BagCount(component.Item, hq: true) > 0
            ? component with { Hq = true } : component;

    internal int PaymentCount(RelicComponent component) => BagCount(component.Item, Payment(component).Hq);

    public bool CanDeliver(uint job, RelicStage stage, uint spare)
        => Loaded && Count(stage.Tool) == 0 && (stage.Previous == 0
            ? stage.Series == RelicSeries.Resplendent && Slots.Any(s => s.Place == RelicPlace.Equipped && s.Job == job)
            : spare != 0 && spare != stage.Previous && spare != stage.Tool
                && Unique(spare) is { Place: RelicPlace.Equipped, Usable: true } worn && worn.Job == job
                && Source(stage.Previous, 1) is { Count: 1 } tool && tool.Job == job)
            && stage.Components.Select(Payment).All(c => Source(c.Item, c.Quantity, c.Hq) is { Place: RelicPlace.Bag });
}

internal static class RelicExchange
{
    public const string Owner = "relics";

    // EquipGearset(index, 0) uses the linked plate. ClientStructs has no opt-out.
    // https://github.com/aers/FFXIVClientStructs/blob/main/FFXIVClientStructs/FFXIV/Client/UI/Misc/RaptureGearsetModule.cs#L52-L60
    public static string Consent(string outgoing, string incoming)
        => L($"Give up {outgoing} and your components for {incoming}? You can’t undo this exchange.")
            + "\n" + L("Equipping a gearset may apply its linked glamour plate.");

    public static string GearsetNotice(string job) => L($"Your {job} gearset will be updated to the new tool.");
    public static string ManualUpdate(string job) => L($"Update your {job} gearset to the new tool.");

    public static string? GearsetWarning(string? prompt, IReadOnlyList<QuestionShape> warnings)
        => QuestionShape.AnyFits(prompt, warnings) ? L("Take the tool out of your gearsets first.") : null;

    public static bool Named(string? text, string expected) => expected.Length > 0
        && StepRules.Normal(text ?? "").Equals(StepRules.Normal(expected), StringComparison.CurrentCultureIgnoreCase);

    public static int MenuEntry(IReadOnlyList<string> entries, string label)
    {
        var matches = Enumerable.Range(0, entries.Count).Where(i => Named(entries[i], label)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : -1;
    }

    // Lumina Addon 11194 names only one item. Verify the pair, but only 11195 can bind both tools.
    // Check the macro arguments too: lnum1/2 are the incoming item/count, lnum3/4 the outgoing pair.
    public static QuestionShape? DeliveryQuestion(string? brief, string? detailed)
    {
        // Compare before QuestionShape merges adjacent macros and drops their sheet and argument names.
        return (brief, detailed) switch
        {
            (@"Exchange <kilo(lnum2,\,)> <ennoun(Item,3,lnum1,lnum2,1)> for the following item?",
             @"Exchange <kilo(lnum4,\,)> <ennoun(Item,3,lnum3,2,1)> for the following item?<br><br><headall(<sheet(Item,lnum1,0)>)> x <kilo(lnum2,\,)>")
                or
            ("Den folgenden Gegenstand gegen <kilo(lnum2,.)> <denoun(Item,5,lnum1,lnum2,4,1)> tauschen?",
             @"Den folgenden Gegenstand gegen <kilo(lnum4,\,)> <denoun(Item,5,lnum3,lnum4,4,1)> tauschen?<br><br><head(<kilo(lnum2,\,)> <denoun(Item,5,lnum1,lnum2,4,1)>)>")
                or
            ("Échanger l'objet ci-dessous<br>contre <kilo(lnum2,<nbsp>)> <frnoun(Item,12,lnum1,lnum2,1)><nbsp>?",
             "Échanger<br><br><kilo(lnum4,<nbsp>)> <frnoun(Item,12,lnum3,lnum4,1)><br><br>contre<br><br><kilo(lnum2,<nbsp>)> <frnoun(Item,12,lnum1,lnum2,1)><nbsp>?")
                or
            (@"以下のアイテムを<br><sheet(Item,lnum1,0)>×<kilo(lnum2,\,)>と交換します。",
             @"以下のアイテムを<br><sheet(Item,lnum3,0)>×<kilo(lnum4,\,)>と交換します。<br><br><sheet(Item,lnum1,0)>×<kilo(lnum2,\,)>")
                => QuestionShape.FromMacro(detailed),
            _ => null,
        };
    }

    internal delegate string RenderDelivery(uint reward, uint rewardCount, uint cost, uint costCount);

    // Let the verified macro choose the case, article, number and position of both names.
    public static QuestionShape? BindDelivery(QuestionShape question, RelicStage stage, RenderDelivery render)
    {
        if (stage.Previous == 0 || stage.Tool == 0 || stage.Previous == stage.Tool) return null;
        var text = render(stage.Tool, 1, stage.Previous, 1);
        return question.Fits(text) ? QuestionShape.Exact(text) : null;
    }
}
