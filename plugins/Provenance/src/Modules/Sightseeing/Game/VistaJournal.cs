using System;
using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Modules.Sightseeing.Data;
using Provenance.Modules.Sightseeing.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Sightseeing.Game;

/// <param name="Unlocks">The quests that unlock vistas still locked, each with its vistas and whether it can be done now.</param>
internal sealed record VistaSnapshot(DateTimeOffset Now, IReadOnlyList<VistaEntry> Entries, int Recorded, int Unavailable,
    (string Name, string Place)? Guide, IReadOnlyList<UnlockOffer> Unlocks);

/// <summary>Only the open page requests a snapshot. All game reads, including a fresh check on Go, run on the framework thread.</summary>
internal sealed class VistaJournal(CoreContext core) : IFrameObserver, ISelfCheckPart
{
    private VistaData? data;
    private DateTime nextRead;
    private ulong character;
    private bool requested;
    public VistaSnapshot? Snapshot { get; private set; }

    public void Request() => requested = true;

    public void Observe()
    {
        if (!requested)
        {
            Snapshot = null;
            nextRead = default;
            return;
        }
        requested = false;
        var who = Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
        if (who != character)
        {
            character = who;
            Snapshot = null;
            nextRead = default;
        }
        if (who == 0 || DateTime.UtcNow < nextRead) return;
        nextRead = DateTime.UtcNow.AddSeconds(1);
        Snapshot = Read();
    }

    private VistaSnapshot? Read()
    {
        if (core.Plans.Catalog is not { } catalog || GameState.AreaLoads.Loading) return null;
        data ??= VistaData.Read();
        var adventures = Services.Data.GetExcelSheet<Adventure>();
        var quests = Services.Data.GetExcelSheet<Quest>();
        var recorded = new HashSet<uint>();
        var unlocked = new Dictionary<uint, bool>();
        var routes = new Dictionary<uint, bool>();
        foreach (var v in data.Spots)
        {
            // Dalamud IUnlockState takes the sheet row, not the log number or a bit offset.
            if (Services.Unlocks.IsAdventureComplete(adventures.GetRow(v.Id))) recorded.Add(v.Id);
            if (!unlocked.ContainsKey(v.QuestId)) unlocked[v.QuestId] = Services.Unlocks.IsQuestCompleted(quests.GetRow(v.QuestId));
            if (!routes.ContainsKey(v.Territory)) routes[v.Territory] = Teleporter.CanReach(v.Territory);
        }

        var first = data.Spots.Count(v => v.QuestId == VistaData.FirstQuest && !v.NeedsFirst && recorded.Contains(v.Id)) == 20;
        var now = DateTimeOffset.FromUnixTimeSeconds(GameState.ServerTime());
        var entries = data.Spots.Select(v => VistaEntry.Check(v, recorded.Contains(v.Id), unlocked[v.QuestId],
            first, routes[v.Territory], catalog.Gather.WeatherTable(v.Territory), now)).ToArray();
        return new(now, entries, recorded.Count, data.Unavailable, data.Guide, Offers(data, entries, quests));
    }

    /// <summary>The locked vistas by quest, with what the character has for each quest (its earlier quests, a class high enough).</summary>
    private List<UnlockOffer> Offers(VistaData data, IReadOnlyList<VistaEntry> entries, Lumina.Excel.ExcelSheet<Quest> quests)
    {
        var offers = new List<UnlockOffer>();
        var groups = VistaUnlock.Group(entries);
        if (groups.Count == 0) return offers;
        bool Done(uint id) => quests.GetRowOrDefault(id) is { } q && Services.Unlocks.IsQuestCompleted(q);
        var done = groups.Where(g => data.Unlocks.ContainsKey(g.QuestId)).SelectMany(g => data.Unlocks[g.QuestId].Previous.Select(p => p.Id))
            .Distinct().Where(Done).ToHashSet();
        var job = GameState.CurrentJob;
        foreach (var g in groups)
        {
            if (!data.Unlocks.TryGetValue(g.QuestId, out var unlock)) continue;
            var facts = new UnlockFacts(Done(g.QuestId), QuestSteps.Accepted(g.QuestId), done, job, GameState.JobLevel, j => GameState.BestGearset(j) >= 0,
                WearsGearset: GameState.CurrentGearset >= 0, PreferredJob: core.Config.Combat.ClassJob);
            offers.Add(new UnlockOffer(g, unlock, VistaUnlock.Judge(unlock, facts)));
        }
        return offers;
    }

    /// <summary>The unlock quest read again now, for a start: null for another character or when it's no longer locked.</summary>
    public UnlockOffer? ForUnlock(uint questId)
        => Fresh() is { } book ? book.Unlocks.FirstOrDefault(o => o.Quest.QuestId == questId) : null;

    public VistaEntry? ForTravel(Vista spot)
    {
        if (character == 0 || character != Services.PlayerState.ContentId) return null;
        Snapshot = Read();
        return Snapshot is { } book ? book.Entries.FirstOrDefault(e => e.Spot.Id == spot.Id &&
            e.CanTravel(book.Now, core.Config.Security.MaxRunMinutes)) : null;
    }

    /// <summary>The log read again now, for the tour's next pick; null for another character or before the page first read it.</summary>
    public VistaSnapshot? Fresh()
    {
        if (character == 0 || character != Services.PlayerState.ContentId) return null;
        Snapshot = Read();
        return Snapshot;
    }

    public string Feature => "Sightseeing Log";

    public IEnumerable<CheckItem> Check()
    {
        var book = VistaData.Read();
        const string what = "vista locations, unlock quests, emotes and weather";
        yield return book.Unavailable == 0 && book.Spots.Count > 0
            ? CheckItem.Ok(Feature, CheckKind.Data, what)
            : CheckItem.Broken(Feature, CheckKind.Data, what, "some Adventure rows could not be matched",
                "those vistas are unavailable", "check Adventure, AdventureExPhase, Level and WeatherCategory");
        var volumes = VistaData.ShippedVolumes();
        var without = book.Spots.Count(v => !volumes.ContainsKey(v.Id));
        const string spots = "vista trigger volumes (vista-spots.json)";
        yield return without == 0
            ? CheckItem.Ok(Feature, CheckKind.Data, spots)
            : CheckItem.Broken(Feature, CheckKind.Data, spots, $"{without} vistas have no shipped volume",
                "those vistas use a small circle round the Level point, which the game may not credit", "cd tools/NavLab; dotnet run -c Release -- vistatable build");
    }
}
