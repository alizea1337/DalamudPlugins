using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Gambit.Logic;
using TableUI;
using TableUI.Logic;

namespace Gambit.Game;

internal sealed partial class Triad(IGameGui gui, Catalog catalog, ITextureProvider textures, Journal log,
    RecordFile<TriadMatch> records, IPlayerState player, IDutyState duty, NpcTour npcs)
    : Table(gui, "TripleTriad")
{
    private sealed record Answer(Move? Move);
    private readonly Analysis<Answer> solver = new();
    private MatchProgress progress = new();
    private Position? position;
    private Move? move;
    private long revision;
    private long heldAt = long.MinValue / 2;
    private Target source;
    private Target destination;
    private bool tourFault;
    // The card Gambit placed, until it is seen in its cell.
    private readonly PlacementCheck placed = new();
    public override string Name => "Gambit";
    public override Mode Mode => Modes.Gambit;
    public override Dalamud.Game.Text.SeIconChar Mark => Dalamud.Game.Text.SeIconChar.BoxedLetterG;
    public override string? Busy(Panel ui) => !npcs.Run.Running ? null
        : npcs.Run.Kind == TourKind.Farm ? ui.L("Farming cards", "Farmt Karten") : ui.L("NPC tour running", "NPC-Tour läuft");

    protected override void Refresh(long now)
    {
        catalog.Refresh(now);
        Follow(now);
        // The match window went away last tick: a placement not judged by then is not judged later.
        if (!Active) placed.Cancel();
        if (tourFault) return;
        // The tour is apart from the table: a failure in it ends the tour, never advice or autoplay.
        try { npcs.Tick(now, Settings, lastOutcome); }
        catch (Exception e)
        {
            tourFault = true;
            log.Error("Gambit tour stopped after {Type}\n{Stack}", e.GetType().Name, e.StackTrace ?? "");
            try { npcs.Stop(Logic.TourEnd.Stuck); } catch (Exception) { /* already failing: the log above says why */ }
        }
    }

    public override void Stop() => npcs.Stop(Logic.TourEnd.Player);

    protected override void EndMatch()
    {
        progress = new();
        placed.Cancel();
    }

    protected override void Clear()
    {
        position = null;
        source = destination = default;
        move = null;
        solver.Invalidate();
    }

    protected override unsafe void Observe(AtkUnitBase* addon, long now, bool auto)
    {
        var game = (AddonTripleTriad*)addon;
        int played = 0;
        foreach (var piece in game->Board) if (piece.HasCard) played++;
        int mine = 0, theirs = 0;
        foreach (var card in game->BlueDeck) if (card.HasCard) mine++;
        foreach (var card in game->RedDeck) if (card.HasCard) theirs++;
        Track(game, played, mine, theirs, now);
        // Right after the card lands it is the opponent's turn, so this looks before any turn check.
        if (placed.Pending) Land(game->Board[placed.Cell], played, now);
        var id = progress.Observe(played, mine, theirs, MatchReader.OurTurn(game), now);
        if (id == null || !BeginTurn(id.Value) || progress.Manual)
        {
            Clear();
            if (progress.Manual) { Note($"turn count does not add up ({played} on the board, {mine} in hand, {theirs} opposite)"); HandOver(); }
            return;
        }
        var fresh = MatchReader.Read(game, catalog);
        if (fresh == null)
        {
            Note($"could not read the match ({played} on the board, {mine} in hand, {theirs} opposite, turn state {game->TurnState})");
            Clear();
            HandOver();
            return;
        }
        if (!fresh.SameAs(position))
        {
            Clear();
            position = fresh;
            revision++;
        }
        var pool = catalog.Pool;
        var answer = solver.Get(revision, now, () => new Answer(Search.Best(fresh, pool)));
        if (answer == null)
        {
            if (solver.Expired) { Note("found no move in time"); HandOver(); }
            return;
        }
        move = answer.Move;
        if (move == null || MatchInput.Placement(move.Slot, move.Cell) is not uint argument)
        { Note("found no move"); HandOver(); return; }
        source = MatchReader.Bounds(game->BlueDeck[move.Slot]);
        destination = MatchReader.Bounds(game->Board[move.Cell]);
        if (!source.Valid || !destination.Valid)
        {
            source = destination = default;
            Note("lost the card or the cell on screen");
            HandOver();
            return;
        }

        // Repainting card faces can change the analysis, never the number of moves permitted.
        // A card the player is holding means they are playing this turn themselves; after the drop,
        // wait for the board to show their card instead of placing one of ours in the same turn.
        if (AtkStage.Instance()->DragDropManager.IsDragging) heldAt = now;
        if (now - heldAt < 1500) return;
        if (placed.Pending || !MayAct(0, now, auto, revision)) return;
        Note($"input slot {move.Slot} to cell {move.Cell}");
        AtkValue* args = stackalloc AtkValue[2];
        args[0] = args[1] = default;
        args[0].SetInt(14);
        args[1].SetUInt(argument);
        if (addon->NumBlockingAddons != 0 || !MatchReader.OurTurn(game) || !SceneClear() || !addon->FireCallback(2, args, true))
        {
            Note($"input slot {move.Slot} to cell {move.Cell} refused");
            HandOver();
        }
        else placed.Sent(move.Cell, fresh.Hand[move.Slot], played, now);
    }

    // Checks that the card Gambit placed is the one in the planned cell. Another card, or none, switches autoplay off:
    // the slot and cell numbers the input uses no longer match what is read.
    private unsafe void Land(AddonTripleTriad.TripleTriadCard square, int played, long now)
    {
        int cell = placed.Cell;
        var result = placed.Observe(square.HasCard ? MatchReader.Face(square) : default, played, now);
        if (result is not (Placed.Wrong or Placed.Missing)) return;
        log.Warning("Gambit placed {Seen} in cell {Cell} where it planned another card; autoplay is off",
            result == Placed.Missing ? "no card" : Face(placed.LastSeen), cell);
        // Autoplay switched off meanwhile: nothing to turn off, and the chat line would say otherwise.
        if (Settings.Autoplay) Halt("Gambit turned autoplay off: the card it played didn't land on the square it chose. Play on yourself; a bug report (/gambit bugreport) helps fix it.",
            "Gambit hat die Automatik ausgeschaltet: Die gespielte Karte landete nicht auf dem gewählten Feld. Spiel selbst weiter; ein Fehlerbericht (/gambit bugreport) hilft, es zu beheben.");
        HandOver();
    }

    private readonly TableUI.Logic.Spotlight sourceSpot = new(), destinationSpot = new();

    public override void Highlight()
    {
        source.Outline(sourceSpot, Settings.Animate);
        destination.Outline(destinationSpot, Settings.Animate, true);
    }
}
