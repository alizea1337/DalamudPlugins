using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

internal enum BookStep
{
    /// <summary>Still at it: ask again next tick.</summary>
    Reading,
    /// <summary>The game counts the book as learned.</summary>
    Learned,
    /// <summary>Given up: <see cref="BookTick.Why"/> says why.</summary>
    Failed,
}

/// <param name="Why">Why the book wasn't read, in plain words, lower case and without a full stop (for "Couldn't read X: …").</param>
/// <param name="ByHand">Using it from the bags by hand may still work (it doesn't for a book that isn't there or is already used).</param>
internal readonly record struct BookTick(BookStep Step, string? Why = null, bool ByHand = false);

/// <summary>
/// Reads one book or tome from the bags at a time, for every activity that learns books: uses it only once the
/// character is free, tries again when the game drops or turns down the use, and gives up with the game's own reason
/// when it gave one (<see cref="BookReading"/> decides; this side talks to the game and writes the debug log). The
/// caller says whether the book counts as learned (master books and folklore tomes are checked differently).
/// </summary>
internal sealed unsafe class BookReader
{
    private readonly BookReading pacing = new();
    private uint item;
    /// <summary>How long each thing kept the character from using the book, for the "stayed busy" reason.</summary>
    private readonly Dictionary<ItemBusy, TimeSpan> held = new();
    private DateTime lastTick;

    /// <summary>Forget the book under way: the next tick starts afresh.</summary>
    public void Reset() => item = 0;

    public BookTick Tick(uint itemId, bool learned)
    {
        var now = DateTime.UtcNow;
        var busy = GameState.ItemUseBlocker();
        var bags = GameState.BagCount(itemId);
        var yesNo = Interact.Ready("SelectYesno") != null;
        if (itemId != item)
        {
            item = itemId;
            held.Clear();
            lastTick = default;
            pacing.Start(now, bags);
            Trace($"book {itemId}: reading starts, learned {learned}, blocked by {busy}, in bags {bags}");
        }
        // The time since the last tick goes to what holds the character now (a held run's gap counts for nothing).
        var span = lastTick != default && now - lastTick <= BookReading.HeldFor ? now - lastTick : TimeSpan.Zero;
        lastTick = now;
        if (busy != ItemBusy.None) held[busy] = held.GetValueOrDefault(busy) + span;
        var d = pacing.Next(now, learned, busy == ItemBusy.None, yesNo, bags);
        switch (d.Move)
        {
            case ReadMove.Learned:
                Trace($"book {itemId}: learned after {pacing.Tries} use(s)");
                item = 0;
                return new BookTick(BookStep.Learned);
            case ReadMove.Use:
                var status = GameState.ActionStatus(ActionType.Item, itemId);
                var accepted = GameState.UseItem(itemId, false);
                Trace($"book {itemId}: use {d.Attempt} of {BookReading.MaxTries}, {(accepted ? "taken" : "turned down")}, action status {status}, in bags {bags}");
                pacing.Used(now, accepted, accepted ? 0 : status);
                return new BookTick(BookStep.Reading);
            case ReadMove.GiveUp:
                Trace($"book {itemId}: given up ({d.Failure}) after {d.Attempt} use(s), learned {learned}, blocked by {busy} (longest {Longest}), "
                      + $"Yes/No up {yesNo}, in bags {bags}, status {d.Status}");
                return Failed(d);
            default:
                return new BookTick(BookStep.Reading);
        }
    }

    private BookTick Failed(ReadDecision d)
    {
        var said = d.Failure == ReadFailure.Refused ? GameState.LogMessageText(d.Status)?.TrimEnd('.', '!') : null;
        return d.Failure switch
        {
            ReadFailure.OthersQuestion => new BookTick(BookStep.Failed, Questions.NotOursReason),
            ReadFailure.NotInBags => new BookTick(BookStep.Failed, L("it isn't in your bags")),
            ReadFailure.UsedNotLearned => new BookTick(BookStep.Failed, L("it left your bags, but the game doesn't count it as learned")),
            ReadFailure.Busy when Longest != ItemBusy.None => new BookTick(BookStep.Failed, L($"your character stayed busy ({BusyWords(Longest)})"), true),
            ReadFailure.Busy => new BookTick(BookStep.Failed, L("your character was never free long enough to use it"), true),
            ReadFailure.Refused when said != null => new BookTick(BookStep.Failed, L($"the game said \"{said}\""), true),
            ReadFailure.Refused => new BookTick(BookStep.Failed, L("the game turned it down"), true),
            _ => new BookTick(BookStep.Failed, L("using it from the bags did nothing"), true),
        };
    }

    /// <summary>What kept the character from using the book the longest; <see cref="ItemBusy.None"/> when nothing did.</summary>
    private ItemBusy Longest => held.Count == 0 ? ItemBusy.None : held.MaxBy(h => h.Value).Key;

    private static string BusyWords(ItemBusy busy) => busy switch
    {
        ItemBusy.Casting or ItemBusy.ActionLock => L("casting"),
        ItemBusy.Loading => L("on a loading screen"),
        ItemBusy.Crafting => L("crafting"),
        ItemBusy.Gathering => L("gathering"),
        _ => L("in an event or a scene"),
    };

    private static void Trace(string line) => DebugLog.Write("books", line);
}
