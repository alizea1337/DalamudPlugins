using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Text;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Logic;

internal enum RelicPlace { Bag, Chest, Equipped }

internal readonly record struct RelicGearset(int Index, uint Job, uint Tool, bool Missing = false);

internal sealed record RelicSlot(uint Item, int Count, RelicPlace Place, int Container, int Slot,
    uint Job = 0, bool Usable = true, bool Protected = false, bool Hq = false, int? Rating = null, bool Registered = false);

/// <summary>One frame. Only main hands can come from outside the four bags.</summary>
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

    public int BagCount(uint item) => Slots.Where(s => s.Place == RelicPlace.Bag && s.Item == item && !s.Hq && s.Rating == null)
        .Sum(s => s.Count);

    public int FreeInBags(uint item) => ItemReservations.Free(BagCount(item), Reservations.Held(item, false, RelicExchange.Owner));

    public RelicSlot? Unique(uint item)
    {
        if (!Loaded) return null;
        RelicSlot? found = null;
        foreach (var slot in Slots)
        {
            if (slot.Item != item) continue;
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
    public RelicSlot? Source(uint item, int quantity)
    {
        var slot = Unique(item);
        if (slot is not { Hq: false, Rating: null } || Protected(slot) || slot.Place == RelicPlace.Equipped
            || slot.Place == RelicPlace.Chest && slot.Job == 0
            || !ItemReservations.CanSpend(slot.Count, Reservations.Held(item, false, RelicExchange.Owner), quantity))
            return null;
        return slot;
    }

    public bool CanDeliver(uint job, RelicStage stage, uint spare)
        => spare != 0 && spare != stage.Previous && spare != stage.Tool
            && Unique(spare) is { Place: RelicPlace.Equipped, Usable: true } worn && worn.Job == job
            && Source(stage.Previous, 1) is { Count: 1 } tool && tool.Job == job && Count(stage.Tool) == 0
            && stage.Components.All(c => Source(c.Item, c.Quantity) is { Place: RelicPlace.Bag });
}

internal enum RelicPromptLanguage { English, German, French, Japanese }

internal sealed record RelicDeliveryPrompt(QuestionShape Text, RelicPromptLanguage Language)
{
    public bool PluralOutgoing => Language == RelicPromptLanguage.English;
}

internal static class RelicExchange
{
    public const string Owner = "relics";

    public static bool CanUpdate(int set, int current, uint original, uint incoming, ReadOnlySpan<uint> saved, ReadOnlySpan<uint> worn)
        => set >= 0 && current == set && saved.Length == 14 && worn.Length == 14 && saved[0] == original
            && worn[0] == incoming && saved[1..].SequenceEqual(worn[1..]);

    public static string Consent(string outgoing, string incoming)
        => L($"Give up {outgoing} and your components for {incoming}? You can’t undo this exchange.");

    public static string GearsetNotice(string job) => L($"Your {job} gearset will be updated to the new tool.");
    public static string ManualUpdate(string job) => L($"Update your {job} gearset to the new tool.");

    public static string? GearsetWarning(string? prompt, IReadOnlyList<QuestionShape> warnings)
        => QuestionShape.AnyFits(prompt, warnings) ? L("Take the tool out of your gearsets first.") : null;

    public static bool GearsetWindow(string name) => name.Contains("GearSet", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Character", StringComparison.Ordinal) || name is "BannerEditor" or "BannerList" or "BannerPreview";

    public static bool Named(string? text, string expected) => expected.Length > 0
        && StepRules.Normal(text ?? "").Equals(StepRules.Normal(expected), StringComparison.CurrentCultureIgnoreCase);

    public static int MenuEntry(IReadOnlyList<string> entries, string label)
    {
        var matches = Enumerable.Range(0, entries.Count).Where(i => Named(entries[i], label)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : -1;
    }

    // Lumina Addon 11194 names only one item. Verify the pair, but only 11195 can bind both tools.
    // Check the macro arguments too: lnum1/2 are the incoming item/count, lnum3/4 the outgoing pair.
    public static RelicDeliveryPrompt? DeliveryQuestion(string? brief, string? detailed)
    {
        // Compare before QuestionShape merges adjacent macros and drops their sheet and argument names.
        return (brief, detailed) switch
        {
            (@"Exchange <kilo(lnum2,\,)> <ennoun(Item,3,lnum1,lnum2,1)> for the following item?",
             @"Exchange <kilo(lnum4,\,)> <ennoun(Item,3,lnum3,2,1)> for the following item?<br><br><headall(<sheet(Item,lnum1,0)>)> x <kilo(lnum2,\,)>")
                => new(QuestionShape.FromMacro(detailed), RelicPromptLanguage.English),
            ("Den folgenden Gegenstand gegen <kilo(lnum2,.)> <denoun(Item,5,lnum1,lnum2,4,1)> tauschen?",
             @"Den folgenden Gegenstand gegen <kilo(lnum4,\,)> <denoun(Item,5,lnum3,lnum4,4,1)> tauschen?<br><br><head(<kilo(lnum2,\,)> <denoun(Item,5,lnum1,lnum2,4,1)>)>")
                => new(QuestionShape.FromMacro(detailed), RelicPromptLanguage.German),
            ("Échanger l'objet ci-dessous<br>contre <kilo(lnum2,<nbsp>)> <frnoun(Item,12,lnum1,lnum2,1)><nbsp>?",
             "Échanger<br><br><kilo(lnum4,<nbsp>)> <frnoun(Item,12,lnum3,lnum4,1)><br><br>contre<br><br><kilo(lnum2,<nbsp>)> <frnoun(Item,12,lnum1,lnum2,1)><nbsp>?")
                => new(QuestionShape.FromMacro(detailed), RelicPromptLanguage.French),
            (@"以下のアイテムを<br><sheet(Item,lnum1,0)>×<kilo(lnum2,\,)>と交換します。",
             @"以下のアイテムを<br><sheet(Item,lnum3,0)>×<kilo(lnum4,\,)>と交換します。<br><br><sheet(Item,lnum1,0)>×<kilo(lnum2,\,)>")
                => new(QuestionShape.FromMacro(detailed), RelicPromptLanguage.Japanese),
            _ => null,
        };
    }

    // A name can be a suffix of the other name. Leave no gaps in the question passed to Questions.Answer.
    public static QuestionShape? BindDelivery(RelicDeliveryPrompt question, string outgoing, string incoming)
    {
        if (string.IsNullOrWhiteSpace(outgoing) || string.IsNullOrWhiteSpace(incoming) || outgoing == incoming) return null;
        var p = question.Text.Parts;
        // Parameter order in Addon 11195 is 4,3,1,2 (EN), 4,3,2,1 (DE/FR), or 3,4,1,2 (JA).
        // Adjacent number and noun macros are a single gap. Both quantities must be exactly one.
        return question.Language switch
        {
            RelicPromptLanguage.English => QuestionShape.Of(p[0], "1", outgoing, p[1], incoming, p[2], "1", p[3]),
            RelicPromptLanguage.German or RelicPromptLanguage.French => QuestionShape.Of(p[0], "1", outgoing, p[1], "1", incoming, p[2]),
            RelicPromptLanguage.Japanese => QuestionShape.Of(p[0], outgoing, p[1], "1", p[2], incoming, p[3], "1", p[4]),
            _ => null,
        };
    }
}
