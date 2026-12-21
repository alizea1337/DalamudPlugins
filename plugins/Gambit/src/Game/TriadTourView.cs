using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Gambit.Logic;
using TableUI;
using static TableUI.Panel;

namespace Gambit.Game;

// The NPCs page: who is beaten, open or locked (and by which quest), the tour that beats the open ones or farms one
// NPC's cards, and the cards no NPC gives. The Statistics page's achievement card is here too.
internal sealed partial class Triad
{
    private const int NpcRows = 8;
    private int npcFilter;
    private int npcPage;
    private int elsewherePage;

    private static string NpcName(Panel ui, TriadNpc npc) => ui.L(npc.En, npc.De);
    private string Place(Panel ui, uint zone) => npcs.Zone(zone) is var (en, de) ? ui.L(en, de) : "";
    private string RuleName(Panel ui, uint row) => npcs.Rule(row) is var (en, de) ? ui.L(en, de) : "";
    private string QuestName(Panel ui, uint quest) => npcs.Quest(quest) is var (en, de) ? ui.L($"\"{en}\"", $"\"{de}\"") : "";

    private void NpcsPage(Panel ui)
    {
        if (!npcs.Loaded) { Text(ui.L("Log in to see the NPCs.", "Melde dich an, um die NPCs zu sehen."), ui.Muted); return; }
        TourCard(ui);
        NpcList(ui);
        Elsewhere(ui);
    }

    private void TourCard(Panel ui)
    {
        var run = npcs.Run;
        ui.Card("tour", () =>
        {
            var start = ImGui.GetCursorScreenPos();
            ui.Heading(ui.L("NPC tour", "NPC-Tour"));
            var end = ImGui.GetCursorScreenPos();
            var chip = run.Running ? ui.L("Running", "Läuft") : ui.L("Stopped", "Gestoppt");
            ImGui.SetCursorScreenPos(start + new Vector2(ui.Remaining() - ui.ChipWidth(chip), 3 * S));
            ui.Chip(chip, run.Running ? ui.Accent : ui.Muted);
            ImGui.SetCursorScreenPos(end);
            Gap(2);
            Text(ui.L("Provenance walks you to each open NPC, nearest first. Gambit challenges them and autoplay plays; after a win it moves on, after three matches in a row without a win it skips the NPC. You choose the deck in the game's window.",
                "Provenance bringt dich zu jedem offenen NPC, den nächsten zuerst. Gambit fordert ihn heraus und die Automatik spielt; nach einem Sieg geht es weiter, nach drei Partien in Folge ohne Sieg wird der NPC übersprungen. Das Deck wählst du im Fenster des Spiels."), ui.Muted);
            Gap(6);
            var (line, tone) = Status(ui, run);
            // After a fault the reason it stays off (below) replaces the stop line.
            if (line.Length > 0 && !tourFault) { Text(line, tone); Gap(4); }
            if (run.Running)
            {
                if (ui.Button(ui.L("Stop tour", "Tour stoppen"), Kind.Danger, tooltip: ui.L("Ends the trip and the tour. Autoplay goes back to how you had it before the tour.",
                        "Beendet die Reise und die Tour. Die Automatik ist danach wieder so wie vor der Tour.")))
                    npcs.Request(new TourIntent.Stop());
                return;
            }
            var blocked = Blocked(ui);
            if (blocked != null) { Text(blocked, ui.Warning); Gap(4); }
            if (ui.Button(ui.L("Start tour", "Tour starten"), Kind.Primary, enabled: blocked == null && npcs.Open > 0,
                    tooltip: ui.L("Turns autoplay on for the tour and visits every open NPC you haven't beaten. When the tour ends, autoplay goes back to how you had it.",
                        "Schaltet die Automatik für die Tour ein und besucht jeden offenen NPC, den du noch nicht besiegt hast. Nach der Tour ist die Automatik wieder so wie vorher.")))
                npcs.Request(new TourIntent.Beat());
        });
    }

    /// <summary>Why the tour can't start, or null.</summary>
    private string? Blocked(Panel ui) => tourFault
        ? ui.L("The tour stopped after an error and stays off until Gambit is reloaded. A bug report (/gambit bugreport) helps fix it.",
            "Die Tour wurde nach einem Fehler beendet und bleibt aus, bis Gambit neu geladen wird. Ein Fehlerbericht (/gambit bugreport) hilft, ihn zu beheben.")
        : npcs.Provenance switch
    {
        Navigator.Missing => ui.L("The tour needs Provenance: it walks you to each NPC. Load Provenance to use it.",
            "Die Tour braucht Provenance: Es bringt dich zu jedem NPC. Lade Provenance, um sie zu nutzen."),
        Navigator.TooOld => ui.L("Your Provenance is too old for the tour. Update it to 0.55 or later.",
            "Dein Provenance ist zu alt für die Tour. Aktualisiere es auf 0.55 oder neuer."),
        _ when npcs.Open == 0 && npcs.Beaten == 0 => ui.L($"Finish {QuestName(ui, npcs.Trial)} first: every NPC waits for it.",
            $"Schließe zuerst {QuestName(ui, npcs.Trial)} ab: Jeder NPC wartet darauf."),
        _ when npcs.Open == 0 => ui.L("No open NPC left to beat. Locked ones open with their quests.",
            "Kein offener NPC mehr übrig. Gesperrte öffnen sich mit ihren Quests."),
        _ => null,
    };

    private (string, Vector4) Status(Panel ui, Tour run)
    {
        if (run.Running && run.Target is { } t)
        {
            var who = NpcName(ui, t);
            return run.Step switch
            {
                TourStep.Travel => (ui.L($"Travelling to {who} in {Place(ui, t.Territory)}.", $"Unterwegs zu {who} in {Place(ui, t.Territory)}."), ui.Accent),
                TourStep.Talk => (ui.L($"Talking to {who}.", $"Spricht {who} an."), ui.Accent),
                TourStep.Deck => (ui.L("Choose your deck in the game's window.", "Wähle dein Deck im Fenster des Spiels."), ui.Warning),
                TourStep.Match => (ui.L($"Playing {who}.", $"Spielt gegen {who}."), ui.Accent),
                TourStep.Rematching => (ui.L($"Asking {who} for a rematch.", $"Bittet {who} um eine neue Partie."), ui.Accent),
                TourStep.Result or TourStep.Leaving => (ui.L($"Match against {who} over.", $"Partie gegen {who} beendet."), ui.Accent),
                _ => (ui.L($"Challenging {who}.", $"Fordert {who} heraus."), ui.Accent),
            };
        }
        if (run.Running) return (ui.L("Choosing the next NPC.", "Wählt den nächsten NPC."), ui.Accent);
        string done = run.Matches == 1 ? ui.L("1 match", "1 Partie") : ui.L($"{run.Matches} matches", $"{run.Matches} Partien");
        return run.Stopped switch
        {
            TourEnd.None => ("", ui.Muted),
            TourEnd.Finished when run.Kind == TourKind.Farm && run.Skipped.Count == 0 =>
                (ui.L($"Farming done after {done}: you have its cards.", $"Farmen nach {done} fertig: Du hast seine Karten."), ui.Accent),
            TourEnd.Finished when run.Kind == TourKind.Farm =>
                (ui.L($"Farming stopped after {done} without all its cards.", $"Farmen nach {done} ohne alle Karten beendet."), ui.Warning),
            TourEnd.Finished => (ui.L($"Tour finished: {run.Won} beaten, {run.Skipped.Count} skipped.",
                $"Tour beendet: {run.Won} besiegt, {run.Skipped.Count} übersprungen."), ui.Accent),
            TourEnd.Player => (ui.L("Tour stopped.", "Tour gestoppt."), ui.Muted),
            TourEnd.LoggedOut => (ui.L("The tour stopped when you logged out.", "Die Tour wurde beim Abmelden beendet."), ui.Muted),
            TourEnd.AutoplayOff => (ui.L("The tour stopped because autoplay was turned off. It needs autoplay for the matches.",
                "Die Tour wurde beendet, weil die Automatik ausgeschaltet wurde. Sie braucht die Automatik für die Partien."), ui.Warning),
            TourEnd.TripsFailed => (ui.L("The tour stopped: two trips in a row didn't arrive. Check where you are, then start again.",
                "Die Tour wurde beendet: Zwei Reisen nacheinander kamen nicht an. Sieh nach, wo du bist, und starte erneut."), ui.Warning),
            TourEnd.ProvenanceMissing => (ui.L("The tour stopped: Provenance isn't loaded.", "Die Tour wurde beendet: Provenance ist nicht geladen."), ui.Warning),
            TourEnd.ProvenanceBusy => (ui.L("The tour stopped: Provenance is busy with something else. Try again once it has finished.",
                "Die Tour wurde beendet: Provenance ist mit etwas anderem beschäftigt. Versuche es danach noch einmal."), ui.Warning),
            TourEnd.NotEnoughMgp => (ui.L($"The tour stopped: the match fee would leave you less than the {ui.Number(Settings.KeepMgp)} MGP you keep (Settings).",
                $"Die Tour wurde beendet: Nach der Gebühr blieben dir weniger als die {ui.Number(Settings.KeepMgp)} MGP, die du behältst (Einstellungen)."), ui.Warning),
            TourEnd.Interrupted => (ui.L("The tour stopped: you were in combat, a cutscene or a duty for over two minutes.",
                "Die Tour wurde beendet: Du warst über zwei Minuten im Kampf, in einer Zwischensequenz oder in einem Inhalt."), ui.Warning),
            TourEnd.NoButton => (ui.L("The tour stopped: no button in the game's window carried the game's own label, so Gambit pressed none. It is left open for you.",
                "Die Tour wurde beendet: Keine Schaltfläche im Fenster des Spiels trug die Beschriftung des Spiels, also hat Gambit keine gedrückt. Es bleibt für dich offen."), ui.Warning),
            TourEnd.Question => (ui.L("The tour stopped: the game asked something Gambit doesn't answer. Answer it yourself.",
                "Die Tour wurde beendet: Das Spiel hat etwas gefragt, das Gambit nicht beantwortet. Antworte selbst."), ui.Warning),
            TourEnd.NoEntry => (ui.L("The tour stopped: the window had no Triple Triad choice. It is left open for you.",
                "Die Tour wurde beendet: Das Fenster hatte keine Triple-Triad-Auswahl. Es bleibt für dich offen."), ui.Warning),
            TourEnd.GameBusy => (ui.L("The tour stopped: the game stayed busy, so the window wasn't answered. It is left open for you.",
                "Die Tour wurde beendet: Das Spiel blieb beschäftigt, das Fenster wurde nicht beantwortet. Es bleibt für dich offen."), ui.Warning),
            TourEnd.DeckNotChosen => (ui.L("The tour stopped: no deck was chosen within 90 seconds.",
                "Die Tour wurde beendet: Innerhalb von 90 Sekunden wurde kein Deck gewählt."), ui.Warning),
            TourEnd.MatchTooLong => (ui.L("The tour stopped: the match took longer than six minutes.",
                "Die Tour wurde beendet: Die Partie dauerte länger als sechs Minuten."), ui.Warning),
            _ => (ui.L("The tour stopped: a game window didn't react. It is left open for you.",
                "Die Tour wurde beendet: Ein Fenster des Spiels hat nicht reagiert. Es bleibt für dich offen."), ui.Warning),
        };
    }

    private static string SkipText(Panel ui, Skip why) => why switch
    {
        Skip.TravelFailed => ui.L("Skipped: the trip didn't arrive", "Übersprungen: Die Reise kam nicht an"),
        Skip.NpcNotFound => ui.L("Skipped: not found where it stands", "Übersprungen: Nicht an seinem Platz gefunden"),
        Skip.NoAnswer => ui.L("Skipped: didn't answer", "Übersprungen: Keine Antwort"),
        Skip.LostTooOften => ui.L("Skipped: didn't win three times in a row", "Übersprungen: Dreimal in Folge nicht gewonnen"),
        Skip.DeckClosed => ui.L("Skipped: you closed the deck window", "Übersprungen: Du hast die Deckauswahl geschlossen"),
        Skip.FarmLimit => ui.L($"Stopped after {Tour.FarmLimit} matches", $"Nach {Tour.FarmLimit} Partien beendet"),
        _ => ui.L("Skipped: the match ended without a result", "Übersprungen: Die Partie endete ohne Ergebnis"),
    };

    private void NpcList(Panel ui)
    {
        var state = npcFilter switch { 1 => NpcState.Beaten, 2 => NpcState.Locked, _ => NpcState.Open };
        var shown = npcs.Lines.Where(l => l.State == state).OrderBy(l => l.Npc.Territory).ThenBy(l => l.Npc.En).ToArray();
        int last = Math.Max(0, (shown.Length - 1) / NpcRows);
        npcPage = Math.Clamp(npcPage, 0, last);
        var run = npcs.Run;
        ui.Card("npcs", () =>
        {
            ui.Heading(ui.L("Opponents", "Gegner"));
            Gap(2);
            if (ui.Segmented("npc-filter", [ui.L($"Open {npcs.Open}", $"Offen {npcs.Open}"), ui.L($"Beaten {npcs.Beaten}", $"Besiegt {npcs.Beaten}"),
                    ui.L($"Locked {npcs.Locked}", $"Gesperrt {npcs.Locked}")], ref npcFilter)) npcPage = 0;
            Gap(6);
            if (shown.Length == 0)
            {
                Text(state == NpcState.Open ? ui.L("No open NPC.", "Kein offener NPC.") : state == NpcState.Beaten
                    ? ui.L("No NPC beaten yet.", "Noch kein NPC besiegt.") : ui.L("No locked NPC.", "Kein gesperrter NPC."), ui.Muted);
                return;
            }
            foreach (var line in shown.Skip(npcPage * NpcRows).Take(NpcRows)) NpcRow(ui, line, run);
            if (last == 0) return;
            Gap(4);
            Pager(ui, "npc", ref npcPage, last);
        });
    }

    /// <summary>Settings: the MGP the tour never spends, so a run of losses can't empty the purse.</summary>
    public override void Options(Panel ui)
    {
        ui.Card("keep-mgp", () =>
        {
            ui.Heading(ui.L("MGP to keep", "MGP-Reserve"));
            Text(ui.L("The NPC tour challenges, and asks for a rematch, only while the match fee leaves you at least this much MGP.",
                "Die NPC-Tour fordert nur heraus und bittet nur um eine neue Partie, solange dir nach der Gebühr mindestens so viel MGP bleiben."), ui.Muted);
            Gap(2);
            uint[] amounts = [0, 10_000, 50_000, 100_000];
            int index = Array.IndexOf(amounts, Settings.KeepMgp);
            if (index < 0) index = 1;
            if (ui.Segmented("keep-mgp", [ui.L("Nothing", "Nichts"), ui.Number(10_000), ui.Number(50_000), ui.Number(100_000)], ref index))
            { Settings.KeepMgp = amounts[index]; ui.Save(); }
        });
    }

    private void NpcRow(Panel ui, NpcLine line, Tour run)
    {
        var npc = line.Npc;
        var origin = ImGui.GetCursorScreenPos();
        var farmable = line.State != NpcState.Locked && line.CardsLeft > 0 && !run.Running && !tourFault && npcs.Provenance == Navigator.Ready;
        var chip = npc.Cards.Length == 0 ? ui.L("No cards", "Keine Karten")
            : line.CardsLeft == 0 ? ui.L("All cards", "Alle Karten")
            : line.CardsLeft == 1 ? ui.L("1 card to get", "1 Karte fehlt") : ui.L($"{line.CardsLeft} cards to get", $"{line.CardsLeft} Karten fehlen");
        float button = farmable ? 34 * S : 0;
        // The name keeps clear of the chip and, where it applies, the farm button at the right.
        ui.Strong(ui.Fit(NpcName(ui, npc), ui.Remaining() - ui.ChipWidth(chip) - button - 12 * S));
        string detail = Place(ui, npc.Territory);
        if (line.State == NpcState.Locked && line.Missing.Length > 0)
            detail += "   ·   " + (npc.AnyQuest && line.Missing.Length > 1
                ? ui.L($"Needs one of {string.Join(", ", line.Missing.Select(q => QuestName(ui, q)))}", $"Braucht eine von {string.Join(", ", line.Missing.Select(q => QuestName(ui, q)))}")
                : ui.L($"Needs {string.Join(", ", line.Missing.Select(q => QuestName(ui, q)))}", $"Braucht {string.Join(", ", line.Missing.Select(q => QuestName(ui, q)))}"));
        else if (line.State == NpcState.Locked)
            detail += "   ·   " + ui.L($"Needs {QuestName(ui, npcs.Trial)}", $"Braucht {QuestName(ui, npcs.Trial)}");
        else if (npc.Deck is { RuleRows.Length: > 0 } deck)
            detail += "   ·   " + string.Join(", ", deck.RuleRows.Select(r => RuleName(ui, r)));
        if (run.Skipped.LastOrDefault(s => s.Id == npc.Id) is { Id: > 0 } skip) detail += "   ·   " + SkipText(ui, skip.Why);
        ui.Small(detail, ui.Muted);
        var end = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(origin + new Vector2(ui.Remaining() - ui.ChipWidth(chip) - button, 4 * S));
        ui.Chip(chip, line.CardsLeft > 0 && line.State != NpcState.Locked ? ui.Accent : ui.Muted);
        if (farmable)
        {
            ImGui.SetCursorScreenPos(origin + new Vector2(ui.Remaining() - 28 * S, 0));
            if (ui.IconButton($"##farm{npc.Id}", FontAwesomeIcon.Redo,
                    ui.L($"Farm its cards: rematches until you have them, at most {Tour.FarmLimit} matches. Fee {npc.Fee} MGP a match.",
                        $"Seine Karten farmen: neue Partien, bis du sie hast, höchstens {Tour.FarmLimit}. Gebühr {npc.Fee} MGP pro Partie."), 28))
                npcs.Request(new TourIntent.Farm(npc.Id));
        }
        ImGui.SetCursorScreenPos(end + new Vector2(0, 6 * S));
    }

    private void Elsewhere(Panel ui)
    {
        var missing = catalog.Rows.Where(r => !r.Owned && !npcs.NpcCards.Contains(r.Id)).ToArray();
        if (missing.Length == 0) return;
        int last = (missing.Length - 1) / NpcRows;
        elsewherePage = Math.Clamp(elsewherePage, 0, last);
        ui.Card("elsewhere", () =>
        {
            ui.Heading(ui.L("Cards no NPC gives", "Karten, die kein NPC gibt"));
            Text(ui.L($"{missing.Length} of your missing cards come from duties, FATEs, card packs, tournaments or other places. The tour can't get them; they are listed here only.",
                $"{missing.Length} deiner fehlenden Karten gibt es in Inhalten, FATEs, Kartenpacks, Turnieren oder anderswo. Die Tour kann sie nicht holen; sie stehen nur hier."), ui.Muted);
            Gap(4);
            foreach (var card in missing.Skip(elsewherePage * NpcRows).Take(NpcRows)) Row(ui, card, "", false);
            if (last == 0) return;
            Gap(4);
            Pager(ui, "elsewhere", ref elsewherePage, last);
        });
    }

    /// <summary>Previous and Next with the page number; two pagers on one page each keep their own ids.</summary>
    private static void Pager(Panel ui, string id, ref int page, int last)
    {
        ImGui.PushID(id);
        try
        {
            if (ui.Button(ui.L("Previous", "Zurück"), enabled: page > 0)) page--;
            ImGui.SameLine(0, 8 * S);
            if (ui.Button(ui.L("Next", "Weiter"), enabled: page < last)) page++;
            ImGui.SameLine(0, 12 * S);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 7 * S);
            Text(ui.L($"Page {page + 1} of {last + 1}", $"Seite {page + 1} von {last + 1}"), ui.Muted);
        }
        finally { ImGui.PopID(); }
    }

    /// <summary>The Statistics page's card: Triple Team and Triple-decker against the steps the Achievement sheet names.</summary>
    private void AchievementCard(Panel ui)
    {
        if (!npcs.Loaded || !catalog.Loaded) return;
        ui.Card("stats-achievements", () =>
        {
            ui.Heading(ui.L("Achievements", "Erfolge"));
            Gap(2);
            ui.Stats(Step(ui, ui.L("NPCs beaten", "Besiegte NPCs"), Tiers.Progress(npcs.Beaten, npcs.Team)),
                Step(ui, ui.L("Cards registered", "Registrierte Karten"), Tiers.Progress(catalog.Owned, npcs.Decker)));
            Gap(2);
            ui.Small(ui.L("Read from your character on this PC. The game leaves a few NPCs out of its own count, so it can be a little lower.",
                "Von deinem Charakter auf diesem PC gelesen. Das Spiel zählt ein paar NPCs nicht mit, seine Zahl kann also etwas niedriger sein."));
        });
    }

    private static Stat Step(Panel ui, string label, TierProgress p) => new(label, ui.Number(p.Count),
        p.Next is { } next ? ui.L($"{p.Left} more for {next.En}", $"Noch {p.Left} für {next.De}")
            : p.Total > 0 ? ui.L("Every step done", "Alle Stufen erreicht") : null);
}
