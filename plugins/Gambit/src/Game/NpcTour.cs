using System.Collections.Concurrent;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Gambit.Logic;
using TableUI;
using TableUI.Logic;
using Journal = TableUI.Journal;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Gambit.Game;

/// <summary>Whether Provenance can carry the tour: loaded with its navigation calls, loaded without them (too old), or not there.</summary>
internal enum Navigator { Missing, TooOld, Ready }

/// <summary>One NPC as the NPC page shows it.</summary>
internal sealed record NpcLine(TriadNpc Npc, NpcState State, uint[] Missing, int CardsLeft);

/// <summary>What the player asked for on the NPC page; carried out on the next framework tick.</summary>
internal abstract record TourIntent
{
    public sealed record Beat : TourIntent;
    public sealed record Farm(uint Npc) : TourIntent;
    public sealed record Stop : TourIntent;
}

/// <summary>
/// The NPC tour on the framework thread: reads the NPCs' progress, and while a tour runs reads the game for
/// <see cref="Tour"/> each tick and carries out what it asks. Travel is Provenance's navigation (docs/ipc.md in Provenance);
/// talking is the game's own interaction; windows are answered by their buttons, or the callback a list entry sends,
/// only while the game's scene is clear and only from the game's own texts (Addon sheet). Logs carry NPC row ids, never names.
/// </summary>
internal sealed unsafe class NpcTour
{
    private const string Me = "Gambit";
    private readonly IDalamudPluginInterface plugin;
    private readonly NpcBook book;
    private readonly IClientState client;
    private readonly ICondition condition;
    private readonly IObjectTable objects;
    private readonly IGameGui gui;
    private readonly Journal log;
    private int? outcome;
    private readonly ICallGateSubscriber<bool> ready;
    private readonly ICallGateSubscriber<uint, Vector3, string, bool> travel;
    private readonly ICallGateSubscriber<string> state;
    private readonly ICallGateSubscriber<object> stopTrip;
    private readonly ConcurrentQueue<TourIntent> intents = new();
    private readonly Tour tour = new();
    // The autoplay setting the tour switched on, and the settings it lives in, until the tour ends and gives it back.
    private readonly AutoplayLoan loan = new();
    private Preferences? lent;
    // The game's own words (Addon sheet, game language): the menu entries, the challenge's Yes, and the buttons.
    private readonly string[] menuEntries, yesEntries;
    private readonly string challenge, quit, rematch, leave, declined;
    private readonly Dictionary<string, uint> prompts = new();
    private long probeRead;
    private string question = "";
    private long nextLines, nextReady, nextState;
    private Trip trip = Trip.Missing;
    private string? ipcFault;
    private (TourStep Step, uint Id, TourEnd TourEnd) logged;
    private string probed = "";
    // The index of the entry to pick in the open list (menu or challenge), from this tick's reading.
    private int pick = -1;

    public NpcLine[] Lines { get; private set; } = [];
    public int Beaten { get; private set; }
    public int Open { get; private set; }
    public int Locked { get; private set; }
    public bool Loaded { get; private set; }
    public Navigator Provenance { get; private set; }
    public Tour Run => tour;
    public Tier[] Team => book.Team;
    public Tier[] Decker => book.Decker;
    /// <summary>Cards (TripleTriadCard rows) some NPC gives; any other card comes from a duty, a FATE, a pack or the like.</summary>
    public HashSet<int> NpcCards => book.NpcCards;
    public (string En, string De) Zone(uint territory) => book.Zones.GetValueOrDefault(territory, ($"#{territory}", $"#{territory}"));
    public (string En, string De) Quest(uint quest) => book.Quests.GetValueOrDefault(quest, ($"#{quest}", $"#{quest}"));
    public (string En, string De) Rule(uint row) => book.Rules.GetValueOrDefault(row, ($"#{row}", $"#{row}"));
    public uint Trial => NpcBook.Trial;

    public NpcTour(IDalamudPluginInterface plugin, IDataManager data, IClientState client, ICondition condition, IObjectTable objects,
        IGameGui gui, Journal log)
    {
        book = new NpcBook(data);
        this.plugin = plugin;
        this.client = client;
        this.condition = condition;
        this.objects = objects;
        this.gui = gui;
        this.log = log;
        ready = plugin.GetIpcSubscriber<bool>("Provenance.Ready");
        travel = plugin.GetIpcSubscriber<uint, Vector3, string, bool>("Provenance.Nav.TravelTo");
        state = plugin.GetIpcSubscriber<string>("Provenance.Nav.State");
        stopTrip = plugin.GetIpcSubscriber<object>("Provenance.Nav.Stop");
        var addon = data.GetExcelSheet<Addon>();
        string Word(uint row) => Plain(addon.GetRowOrDefault(row)?.Text.ExtractText());
        // 9184 "Triple Triad Challenge", 9529 "Triple Triad": the NPC's menu entry. 3 "Yes." and 9185 "Challenge to
        // Normal Match": the Triple Triad agent's own question. 9182/9183: the request's Challenge and Quit; 9194/9195:
        // the result's Rematch and Quit; 9196: "Your opponent does not seek a rematch."
        menuEntries = [Word(9184), Word(9529)];
        yesEntries = [Word(3), Word(9185)];
        (challenge, quit, rematch, leave, declined) = (Word(9182), Word(9183), Word(9194), Word(9195), Word(9196));
        // Yes/No prompts the Triple Triad agent may own, only to name them in the log by row: none is answered by Gambit.
        foreach (var row in new uint[] { 9189, 9201 }) prompts[Word(row)] = row;
        log.Information("Gambit tour: {Count} of {Opponents} opponent rows placed, {Team} Triple Team and {Decker} Triple-decker steps",
            book.Npcs.Length, book.Opponents, book.Team.Length, book.Decker.Length);
        // Rows without a place or a name can't be visited and are left off the NPC page: their row ids, for a bug report.
        if (book.Unplaced.Length > 0) log.Information("Gambit tour: opponent rows without a place: {Rows}", string.Join(",", book.Unplaced));
    }

    /// <summary>From the window (any thread).</summary>
    public void Request(TourIntent intent) => intents.Enqueue(intent);

    /// <summary>Stops the tour and the trip it started (the plugin's stop command, a fault, unloading). Framework thread.</summary>
    public void Stop(TourEnd why)
    {
        try
        {
            intents.Clear();
            if (tour.Stop(why)) EndTrip();
            Note();
        }
        // Also on the fault path, where ending the trip may throw: autoplay is given back regardless.
        finally { GiveBack(); }
    }

    /// <summary>Framework thread. <paramref name="lastOutcome"/>: the result of the match that ended last (1, 0, -1), null when unread.</summary>
    public void Tick(long now, Preferences settings, int? lastOutcome)
    {
        outcome = lastOutcome;
        if (!client.IsLoggedIn)
        {
            if (tour.Running) Stop(TourEnd.LoggedOut);
            Loaded = false;
            Lines = [];
            intents.Clear();
            return;
        }
        PollProvenance(now);
        while (intents.TryDequeue(out var intent)) Handle(intent, settings);
        if (now >= nextLines) Read(now);
        if (!tour.Running) return;
        // Autoplay plays the matches; the player turning it off (or Gambit after an input went wrong) ends the tour.
        if (!settings.Autoplay) { Stop(TourEnd.AutoplayOff); return; }
        var view = Look(settings, out var npc);
        var act = tour.Tick(now, view, Next);
        if (act != TourAct.None) Do(act, npc, now);
        Note(act);
        GiveBack();
    }

    /// <summary>Once the tour has ended, however it ended: autoplay as the player had it before the tour (see <see cref="AutoplayLoan"/>).</summary>
    private void GiveBack()
    {
        if (tour.Running || !loan.Lent || lent == null) return;
        var after = loan.GiveBack(lent.Autoplay);
        if (after == lent.Autoplay) return;
        lent.Autoplay = after;
        plugin.SavePluginConfig(lent);
        log.Information("Gambit tour gave autoplay back: {State}", after ? "on" : "off");
    }

    private void Handle(TourIntent intent, Preferences settings)
    {
        switch (intent)
        {
            case TourIntent.Stop:
                Stop(TourEnd.Player);
                break;
            case TourIntent.Beat or TourIntent.Farm when !tour.Running && Provenance == Navigator.Ready:
                farm = intent is TourIntent.Farm f ? f.Npc : 0;
                tour.Start(farm == 0 ? TourKind.Beat : TourKind.Farm);
                loan.Take(settings.Autoplay);
                lent = settings;
                settings.Autoplay = true;
                plugin.SavePluginConfig(settings);
                log.Information("Gambit tour started: {Kind} {Npc}", tour.Kind, farm);
                break;
        }
    }

    private uint farm;

    private TriadNpc? Next(IReadOnlySet<uint> been)
    {
        var zone = client.TerritoryType;
        if (tour.Kind == TourKind.Farm)
        {
            var line = Lines.FirstOrDefault(l => l.Npc.Id == farm);
            return line == null || been.Contains(farm) || line.State == NpcState.Locked ? null : book.Place(line.Npc, zone);
        }
        var me = objects.LocalPlayer?.Position ?? default;
        var open = Lines.Where(l => l.State == NpcState.Open && !been.Contains(l.Npc.Id)).Select(l => book.Place(l.Npc, zone));
        return TourOrder.Order(open, zone, me.X, me.Z).FirstOrDefault();
    }

    // ------------------------------------------------------------------ progress

    private void Read(long now)
    {
        // Faster during a tour: the beaten flag and a dropped card decide the next step.
        nextLines = now + (tour.Running ? 1000 : 2500);
        var ui = UIState.Instance();
        if (ui == null) return;
        bool trial = QuestManager.IsQuestComplete(NpcBook.Trial);
        var lines = new NpcLine[book.Npcs.Length];
        int beaten = 0, open = 0, locked = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            var npc = book.Npcs[i];
            var status = NpcStatus.Of(npc, Beat(npc.Id), trial, q => QuestManager.IsQuestComplete(q));
            lines[i] = new(npc, status, status == NpcState.Locked ? NpcStatus.Missing(npc, q => QuestManager.IsQuestComplete(q)) : [],
                CardsLeft(npc).Length);
            if (status == NpcState.Beaten) beaten++;
            else if (status == NpcState.Open) open++;
            else locked++;
        }
        Lines = lines;
        (Beaten, Open, Locked, Loaded) = (beaten, open, locked, true);
    }

    /// <summary>UIState.IsTripleTriadNpcBeaten takes the TripleTriadResident row; the first two rows are no opponents.</summary>
    private static bool Beat(uint id) => id >= 0x230002 && UIState.Instance() is var ui && ui != null && ui->IsTripleTriadNpcBeaten(id);

    private static int[] CardsLeft(TriadNpc npc)
    {
        var ui = UIState.Instance();
        var inventory = InventoryManager.Instance();
        return NpcStatus.CardsLeft(npc, c => ui != null && ui->IsTripleTriadCardUnlocked((ushort)c),
            item => inventory != null && inventory->GetInventoryItemCount(item) > 0);
    }

    private static uint Mgp()
    {
        var inventory = InventoryManager.Instance();
        return inventory == null ? 0 : inventory->GetGoldSaucerCoin();
    }

    // ------------------------------------------------------------------ Provenance

    private void PollProvenance(long now)
    {
        if (now >= nextReady)
        {
            nextReady = now + 2000;
            if (!Ipc(() => ready.InvokeFunc(), false)) Provenance = Navigator.Missing;
            // Loaded but without the navigation calls: a Provenance from before them.
            else Provenance = Ipc<string?>(() => state.InvokeFunc(), null) == null ? Navigator.TooOld : Navigator.Ready;
        }
        if (now < nextState) return;
        nextState = now + 250;
        trip = Provenance == Navigator.Ready ? TourView.ParseTrip(Ipc<string?>(() => state.InvokeFunc(), null)) : Trip.Missing;
    }

    private void EndTrip() => Ipc(() => { stopTrip.InvokeAction(); return true; }, false);

    /// <summary>Another plugin's failure must never stop this one: any exception means "not there".</summary>
    private T Ipc<T>(Func<T> call, T fallback)
    {
        try { return call(); }
        catch (Exception e)
        {
            if (e is not Dalamud.Plugin.Ipc.Exceptions.IpcNotReadyError && ipcFault != e.GetType().Name)
            {
                ipcFault = e.GetType().Name;
                log.Warning("Gambit tour: Provenance IPC failed with {Type}", ipcFault);
            }
            return fallback;
        }
    }

    // ------------------------------------------------------------------ reading the game

    private TourView Look(Preferences settings, out IGameObject? npc)
    {
        npc = null;
        pick = -1;
        var target = tour.Target;
        float? distance = null;
        var me = objects.LocalPlayer;
        if (target != null && me != null && client.TerritoryType == target.Territory)
        {
            float best = float.MaxValue;
            foreach (var o in objects)
            {
                if (o.ObjectKind != ObjectKind.EventNpc || o.BaseId != target.Npc || !o.IsTargetable) continue;
                var d = Vector3.Distance(o.Position, me.Position);
                if (d < best) (best, npc) = (d, o);
            }
            if (npc != null) distance = best;
        }
        var window = Window(out bool entry, out bool declinedRematch, out bool buttons, out bool blocked);
        var cardsDone = target != null && CardsLeft(target).Length == 0;
        // In a cutscene or a duty the tour neither travels, talks nor clicks on dialogue; in combat it sends nothing at all.
        var interrupted = condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.OccupiedInCutSceneEvent]
                          || condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78];
        // A window another one blocks, or one ignoring input, counts as a busy scene: the tour waits within its bound.
        return new(Table.SceneClear() && !blocked, trip, distance, window, entry, window == Shown.Result ? outcome : null,
            target != null && Beat(target.Id), cardsDone, target != null && (long)Mgp() - target.Fee < settings.KeepMgp, declinedRematch,
            condition[ConditionFlag.InFlight], interrupted, buttons, condition[ConditionFlag.InCombat]);
    }

    private Shown Window(out bool entry, out bool declinedRematch, out bool buttons, out bool blocked)
    {
        entry = declinedRematch = blocked = false;
        buttons = true;
        // A Yes/No on top of any other window comes first: nothing under it is answered while it shows.
        if (Ready("SelectYesno") is var yesno && yesno != null)
        {
            // No Yes/No prompt is on the whitelist yet: whichever asks, the player answers. The log names the asker and,
            // where it is one of the Triple Triad rows, which one, so the challenge's own prompt can be added once seen.
            var prompt = ((AddonSelectYesno*)yesno)->PromptText;
            var said = prompt == null ? "" : Plain(new ReadOnlySeStringSpan(prompt->NodeText.AsSpan()).ExtractText());
            var seen = $"{OwnedByTriad(yesno)}:{prompts.GetValueOrDefault(said)}";
            if (seen != question)
            {
                question = seen;
                log.Information("Gambit tour: Yes/No left to the player (Triple Triad's own: {Owned}, Addon row {Row})",
                    OwnedByTriad(yesno), prompts.GetValueOrDefault(said));
            }
            return Shown.Question;
        }
        if (Ready("TripleTriadResult") is var result && result != null)
        {
            // No Rematch button to press counts as declined as well: the tour leaves and challenges again.
            declinedRematch = result->AtkValuesCount > 3 && Value(result->AtkValues[3]) is var said && said.Length > 0 && said == declined
                              || Labelled(result, rematch) == null;
            buttons = Labelled(result, leave) != null;
            blocked = Blocked(result);
            return Shown.Result;
        }
        if (Ready("TripleTriad") != null) return Shown.Board;
        if (Ready("TripleTriadSelDeck") is var deck && deck != null)
        {
            if (Environment.TickCount64 - probeRead >= 1000) { probeRead = Environment.TickCount64; Probe(deck); }
            return Shown.Deck;
        }
        if (Ready("TripleTriadRequest") is var request && request != null)
        {
            buttons = Labelled(request, challenge) != null && Labelled(request, quit) != null;
            blocked = Blocked(request);
            return Shown.Request;
        }
        if (Ready("SelectString") is var list && list != null)
        {
            var menu = &((AddonSelectString*)list)->PopupMenu;
            blocked = Blocked(list);
            if (OwnedByTriad(list))
            {
                pick = Find(menu->EntryNames, menu->EntryCount, yesEntries);
                entry = pick >= 0;
                return Shown.Challenge;
            }
            pick = Find(menu->EntryNames, menu->EntryCount, menuEntries);
            entry = pick >= 0;
            return Shown.Menu;
        }
        if (Ready("SelectIconString") is var icons && icons != null)
        {
            var menu = &((AddonSelectIconString*)icons)->PopupMenu;
            blocked = Blocked(icons);
            pick = Find(menu->EntryNames, menu->EntryCount, menuEntries);
            entry = pick >= 0;
            return Shown.Menu;
        }
        return Ready("Talk") != null ? Shown.Talk : Shown.None;
    }

    /// <summary>The addon was opened by the Triple Triad agent: the game maps each addon to the agent that receives its callbacks.</summary>
    private static bool OwnedByTriad(AtkUnitBase* addon)
    {
        var module = RaptureAtkModule.Instance();
        var agents = AgentModule.Instance();
        if (module == null || agents == null) return false;
        uint id = addon->Id;
        if (!module->AddonCallbackMapping.TryGetValue(id, out var entry, false)) return false;
        var agent = agents->GetAgentByInternalId(AgentId.TripleTriad);
        return agent != null && entry.AgentInterface == agent;
    }

    private static int Find(InteropGenerator.Runtime.CStringPointer* names, int count, string[] wanted)
    {
        if (names == null) return -1;
        for (int i = 0; i < Math.Min(count, 32); i++)
        {
            var text = Plain(names[i].HasValue ? new ReadOnlySeStringSpan(names[i].AsSpan()).ExtractText() : "");
            if (text.Length > 0 && wanted.Contains(text)) return i;
        }
        return -1;
    }

    private static string Value(AtkValue value) =>
        value.Type is AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString && value.String.Value != null
            ? Plain(new ReadOnlySeStringSpan(value.String.AsSpan()).ExtractText()) : "";

    /// <summary>Compared without case, surrounding space or a closing full stop ("Yes." and "Yes").</summary>
    private static string Plain(string? text) => (text ?? "").Trim().TrimEnd('.').Trim().ToLowerInvariant();

    private static bool Blocked(AtkUnitBase* addon) => addon->NumBlockingAddons != 0 || addon->ShouldIgnoreInputs();

    private AtkUnitBase* Ready(string name)
    {
        var addon = (AtkUnitBase*)gui.GetAddonByName(name).Address;
        return addon != null && addon->IsVisible && addon->IsReady && addon->RootNode != null ? addon : null;
    }

    // ------------------------------------------------------------------ acting

    private void Do(TourAct act, IGameObject? npc, long now)
    {
        // Everything but ending our trip waits for a clear scene; the tour asks only then, and this checks again.
        if (act != TourAct.StopTrip && !Table.SceneClear()) return;
        switch (act)
        {
            case TourAct.Travel when tour.Target is { } t:
                if (!Ipc(() => travel.InvokeFunc(t.Territory, new Vector3(t.X, t.Y, t.Z), Me), false))
                {
                    log.Information("Gambit tour: Provenance refused the trip to NPC {Id}", t.Id);
                    tour.TravelRefused();
                }
                nextState = now + 300;
                break;
            case TourAct.StopTrip:
                EndTrip();
                break;
            case TourAct.Interact when npc != null:
                var system = TargetSystem.Instance();
                if (system == null) break;
                system->Target = (GameObjectStruct*)npc.Address;
                system->InteractWithObject((GameObjectStruct*)npc.Address, true);
                break;
            case TourAct.Advance:
                if (Ready("Talk") is var talk && talk != null) ClickThrough(talk);
                break;
            case TourAct.PickEntry or TourAct.AnswerYes:
                Answer(act == TourAct.AnswerYes);
                break;
            case TourAct.Challenge:
                Press("TripleTriadRequest", challenge);
                break;
            case TourAct.Quit:
                Press("TripleTriadRequest", quit);
                break;
            case TourAct.Rematch:
                Press("TripleTriadResult", rematch);
                break;
            case TourAct.Leave:
                Press("TripleTriadResult", leave);
                break;
        }
    }

    /// <summary>
    /// A mouse click on the dialogue window, as the player's own click (down, click, up on the window, the stage as
    /// target): the game shows the next line or closes the window.
    /// </summary>
    private static void ClickThrough(AtkUnitBase* window)
    {
        var stage = AtkStage.Instance();
        if (stage == null) return;
        AtkEvent click = default;
        click.Listener = &window->AtkEventListener;
        click.Target = &stage->AtkEventTarget;
        click.State.StateFlags = (AtkEventStateFlags)132;
        AtkEventData data = default;
        window->ReceiveEvent(AtkEventType.MouseDown, 0, &click, &data);
        window->ReceiveEvent(AtkEventType.MouseClick, 0, &click, &data);
        window->ReceiveEvent(AtkEventType.MouseUp, 0, &click, &data);
    }

    private void Answer(bool challengeYes)
    {
        var list = Ready("SelectString");
        // The challenge's Yes goes only to the Triple Triad agent's own list.
        if (challengeYes && (list == null || !OwnedByTriad(list))) return;
        if (list == null) list = Ready("SelectIconString");
        // As every other click: not while another window blocks this one or it ignores input.
        if (list == null || pick < 0) return;
        if (Blocked(list)) { log.Information("Gambit tour: the list is blocked; entry not picked"); return; }
        // A list entry has no button: the callback with its index is what a click on it sends.
        list->FireCallbackInt(pick);
    }

    /// <summary>
    /// Clicks the window's button that carries the game's own label. The tour asks only when this tick found the
    /// buttons; when the click still finds none, the tour stops and the window is left to the player.
    /// </summary>
    private void Press(string window, string label)
    {
        var addon = Ready(window);
        // Blocked by another window or ignoring input: no click this tick, and the tour's bound decides.
        if (addon != null && Blocked(addon))
        {
            log.Information("Gambit tour: {Window} is blocked; button not pressed", window);
            return;
        }
        var button = addon == null ? null : Labelled(addon, label);
        if (button != null && GoldSaucer.Click(addon, button)) return;
        log.Information("Gambit tour: no button with the game's label in {Window}", window);
        Stop(TourEnd.NoButton);
    }

    private static AtkComponentButton* Labelled(AtkUnitBase* addon, string label)
    {
        if (label.Length == 0) return null;
        var list = addon->UldManager.NodeList;
        for (int i = 0; list != null && i < Math.Min((int)addon->UldManager.NodeListCount, 2000); i++)
        {
            var node = list[i];
            if (node == null || (int)node->Type < 1000 || Target.Visibility(node) != true) continue;
            var component = ((AtkComponentNode*)node)->Component;
            if (component == null || component->GetComponentType() != ComponentType.Button) continue;
            var button = (AtkComponentButton*)component;
            var text = button->ButtonTextNode;
            if (text == null) continue;
            if (Plain(new ReadOnlySeStringSpan(text->NodeText.AsSpan()).ExtractText()) == label && GoldSaucer.ButtonReady(button)) return button;
        }
        return null;
    }

    // ------------------------------------------------------------------ the debug log (ids, steps and reasons only)

    private void Note(TourAct act = TourAct.None)
    {
        var now = (tour.Step, tour.Target?.Id ?? 0, tour.Stopped);
        if (act != TourAct.None) log.Information("Gambit tour: NPC {Id} {Step}: {Act}", now.Item2, now.Step, act);
        if (now == logged) return;
        if (now.Stopped != logged.TourEnd && now.Stopped != TourEnd.None)
            log.Information("Gambit tour stopped: {Why} (beaten {Won}, matches {Matches}, skipped {Skipped})", now.Stopped, tour.Won, tour.Matches,
                string.Join(",", tour.Skipped.Select(s => $"{s.Id}:{s.Why}")));
        else if (now.Item2 != logged.Id && logged.Id != 0 && tour.Skipped.LastOrDefault() is { } skip && skip.Id == logged.Id)
            log.Information("Gambit tour skipped NPC {Id}: {Why}", skip.Id, skip.Why);
        logged = now;
    }

    /// <summary>
    /// The deck window's layout is not known yet: its number values by index and how many strings it holds, logged once
    /// per change. No text: the strings include the deck names the player typed.
    /// </summary>
    private void Probe(AtkUnitBase* addon)
    {
        var seen = new System.Text.StringBuilder();
        int strings = 0;
        for (int i = 0; addon->AtkValues != null && i < Math.Min(96, (int)addon->AtkValuesCount); i++)
        {
            var value = addon->AtkValues[i];
            switch (value.Type)
            {
                case AtkValueType.Int: seen.Append($"{i}:{value.Int} "); break;
                case AtkValueType.UInt: seen.Append($"{i}:{value.UInt}u "); break;
                case AtkValueType.Bool: seen.Append($"{i}:{(value.Byte != 0 ? "true" : "false")} "); break;
                case AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString: strings++; break;
            }
        }
        var text = $"{seen}| {strings} strings";
        if (text == probed) return;
        probed = text;
        log.Information("Gambit tour deck probe: {Seen}", text);
    }
}
