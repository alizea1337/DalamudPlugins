using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Gambit.Logic;
using TableUI;
using static TableUI.Panel;

namespace Gambit.Game;

internal sealed partial class Triad
{
    private string query = "";
    private int filter;
    private int pageIndex;
    private int collectionRevision = -1;
    private Entry[] filtered = [];
    private Rules mode;
    private int deckRevision = -1;
    private Entry[] deck = [];

    public override Dalamud.Interface.FontAwesomeIcon[] PageIcons =>
        [Dalamud.Interface.FontAwesomeIcon.ThLarge, Dalamud.Interface.FontAwesomeIcon.LayerGroup, Dalamud.Interface.FontAwesomeIcon.Book,
            Dalamud.Interface.FontAwesomeIcon.Users, Dalamud.Interface.FontAwesomeIcon.ChartLine];

    public override string[] Pages(Panel ui) =>
        [ui.L("Match", "Partie"), ui.L("Deck advice", "Deckvorschlag"), ui.L("Collection", "Sammlung"), ui.L("NPCs", "NPCs"), ui.L("Statistics", "Statistik")];

    public override void Draw(Panel ui, int page)
    {
        if (page == 0) Match(ui);
        else if (page == 3) NpcsPage(ui);
        else if (page == 4) Statistics(ui);
        else if (!catalog.Loaded) Text(ui.L("Log in to see your cards.", "Melde dich an, um deine Karten zu sehen."), ui.Muted);
        else if (page == 1) DeckPage(ui);
        else CollectionPage(ui);
    }

    private void Match(Panel ui)
    {
        if (position == null || move == null)
        {
            var home = !Active && !ui.Compact;
            if (home && SaucerView.Replaces(Saucer)) SaucerView.Draw(ui, Saucer, Settings, Act);
            else ui.Card("match", () =>
            {
                ui.Heading(!Active ? ui.L("Waiting for a match", "Warte auf eine Partie")
                    : Manual ? ui.L("Play this turn yourself", "Spiele diesen Zug selbst")
                    : position == null ? ui.L("Waiting for your turn", "Warte auf deinen Zug")
                    : ui.L("Comparing moves", "Prüfe Spielzüge"));
                Text(!Active ? ui.L("Choose an opponent and a deck. Gambit will mark your card and the square to play it on.",
                    "Wähle einen Gegner und ein Deck. Gambit markiert deine Karte und das passende Feld.")
                    : Manual ? ui.L("The board or rules could not be confirmed.", "Spielfeld oder Regeln sind unklar.")
                    : ui.L("The next suggestion appears here.", "Hier erscheint der nächste Vorschlag."), ui.Muted);
            });
            if (home)
            {
                if (!SaucerView.Replaces(Saucer)) SaucerView.Draw(ui, Saucer, Settings, Act);
                ui.Card("summary", () =>
                {
                    ui.Heading(ui.L("Your cards", "Deine Karten"));
                    Progress(ui);
                    Gap();
                    Text(ui.L("Autoplay covers NPC and player matches. Use /gambit stop to turn it off.",
                        "Die Automatik gilt für Partien gegen NPCs und Spieler. Stopp mit /gambit stop."), ui.Muted);
                });
            }
            return;
        }

        string[] cells = [ui.L("Top left", "Oben links"), ui.L("Top centre", "Oben Mitte"), ui.L("Top right", "Oben rechts"),
            ui.L("Middle left", "Mitte links"), ui.L("Centre", "Mitte"), ui.L("Middle right", "Mitte rechts"),
            ui.L("Bottom left", "Unten links"), ui.L("Bottom centre", "Unten Mitte"), ui.L("Bottom right", "Unten rechts")];
        var face = position.Hand[move.Slot];
        var card = catalog.Unique(face);
        ui.Card("choice", () =>
        {
            if (card != null)
            {
                Art(card.Id, ui.Compact ? 62 : 92);
                ImGui.SameLine();
            }
            ImGui.BeginGroup();
            ui.Heading(card != null ? ui.L(card.Name, card.German) : ui.L($"Card {move.Slot + 1}", $"Karte {move.Slot + 1}"));
            Text($"{cells[move.Cell]}   ·   {Numbers(face)}", ui.Accent);
            Text(ui.L($"Immediate captures   {move.Flips}", $"Direkt eroberte Karten   {move.Flips}"), ui.Muted);
            ImGui.EndGroup();
        });
        if (ui.Compact)
        {
            var a = ImGui.GetCursorScreenPos();
            var list = ImGui.GetWindowDrawList();
            for (int i = 0; i < 9; i++)
            {
                var min = a + new Vector2(i % 3 * 20, i / 3 * 18) * S;
                var max = min + new Vector2(16, 14) * S;
                list.AddRectFilled(min, max, ImGui.GetColorU32(i == move.Cell ? ui.Accent : ui.Selected), 3 * S);
                if (i == move.Cell) list.AddRect(min - new Vector2(2 * S), max + new Vector2(2 * S), ImGui.GetColorU32(ui.Accent), 4 * S);
            }
            ImGui.Dummy(new Vector2(60, 54) * S);
            ImGui.SameLine();
            ImGui.BeginGroup();
            Text(cells[move.Cell], ui.Accent);
            Text(ui.L($"Card slot {move.Slot + 1}", $"Kartenplatz {move.Slot + 1}"), ui.Muted);
            ImGui.EndGroup();
            return;
        }
        ui.Card("layout", () =>
        {
            ui.Heading(ui.L("Suggested square", "Empfohlenes Feld"));
            for (int i = 0; i < 9; i++)
            {
                if (i % 3 != 0) ImGui.SameLine();
                var square = position.Board[i];
                var text = i == move.Cell ? ui.L("Play here", "Hier spielen")
                    : square.Card.Empty ? $"{i + 1}" : square.Blue ? ui.L("Yours", "Deine") : ui.L("Opponent", "Gegner");
                var top = ImGui.GetCursorScreenPos();
                var size = new Vector2((ImGui.GetWindowWidth() - 52 * S) / 3, 44 * S);
                var dl = ImGui.GetWindowDrawList();
                dl.AddRectFilled(top, top + size, ImGui.GetColorU32(i == move.Cell ? ui.Selected : ImGui.GetStyle().Colors[(int)ImGuiCol.WindowBg]), 8 * S);
                dl.AddText(top + (size - ImGui.CalcTextSize(text)) * .5f, ImGui.GetColorU32(i == move.Cell ? ui.Accent : ui.Muted), text);
                ImGui.Dummy(size);
            }
            if (position.Opponent.Any(c => c.Empty))
                Text(ui.L("Face-down cards are estimates.", "Verdeckte Karten werden geschätzt."), ui.Muted);
        });
    }

    private void Progress(Panel ui)
    {
        if (!catalog.Loaded) { Text(ui.L("Log in to see your cards.", "Melde dich an, um deine Karten zu sehen."), ui.Muted); return; }
        Text(ui.L($"{catalog.Owned} of {catalog.Rows.Length} registered", $"{catalog.Owned} von {catalog.Rows.Length} registriert"), ui.Accent);
        var a = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImGui.GetContentRegionAvail().X - 16 * S, 6 * S);
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(a, a + size, ImGui.GetColorU32(ui.Selected), 3 * S);
        if (catalog.Owned > 0) dl.AddRectFilled(a, a + new Vector2(size.X * catalog.Owned / catalog.Rows.Length, size.Y),
            ImGui.GetColorU32(ui.Accent), 3 * S);
        ImGui.Dummy(size);
    }

    private void DeckPage(Panel ui)
    {
        ui.Card("rules", () =>
        {
            Text(ui.L("Choose the rules you expect to play.", "Wähle die erwarteten Regeln."), ui.Muted);
            // The rules that change which cards are best, named as the game names them (TripleTriadRule rows).
            void Toggle(uint row)
            {
                var rule = (Rules)(1 << (int)row);
                var (en, de) = npcs.Rule(row);
                if (!ui.Choice(ui.L(en, de), (mode & rule) != 0)) return;
                mode ^= rule;
                if (rule == Rules.Ascension) mode &= ~Rules.Descension;
                if (rule == Rules.Descension) mode &= ~Rules.Ascension;
                deckRevision = -1;
            }
            Gap(2);
            uint[] rows = [10, 12, 13, 11, 9];
            for (int i = 0; i < rows.Length; i++)
            {
                if (i > 0) ImGui.SameLine(0, 8 * S);
                Toggle(rows[i]);
            }
        });
        if (deckRevision != catalog.Revision)
        {
            deck = Deck.Suggest(catalog.Rows, mode);
            deckRevision = catalog.Revision;
        }
        ui.Card("deck", () =>
        {
            if (deck.Length != 5)
            {
                Text(ui.L("Register enough cards for a legal five-card deck.", "Registriere genügend Karten für ein gültiges Deck aus fünf Karten."), ui.Muted);
                return;
            }
            ui.Heading(ui.L("Your five cards", "Deine fünf Karten"));
            Text(ui.L("Four corner choices and a flexible fifth card. Your saved decks stay unchanged.",
                "Vier Karten für die Ecken und eine flexible fünfte Karte. Deine gespeicherten Decks bleiben unverändert."), ui.Muted);
            string[] roles = [ui.L("Bottom left", "Unten links"), ui.L("Top left", "Oben links"),
                ui.L("Top right", "Oben rechts"), ui.L("Bottom right", "Unten rechts"), ui.L("Flexible", "Flexibel")];
            for (int i = 0; i < deck.Length; i++) Row(ui, deck[i], roles[i], true);
        });
    }

    private void CollectionPage(Panel ui)
    {
        const int rows = 10;
        ui.Card("find", () =>
        {
            Progress(ui);
            Gap();
            if (ui.Field("##find", ui.L("Card name or ID", "Kartenname oder ID"), ref query, 240))
            { pageIndex = 0; collectionRevision = -1; }
            string[] filters = [ui.L("All", "Alle"), ui.L("Owned", "Im Besitz"), ui.L("Missing", "Fehlend")];
            for (int i = 0; i < filters.Length; i++)
            {
                ImGui.SameLine(0, 8 * S);
                if (ui.Choice(filters[i], filter == i)) { filter = i; pageIndex = 0; collectionRevision = -1; }
            }
        });
        if (collectionRevision != catalog.Revision)
        {
            filtered = Collection.Filter(catalog.Rows, query, filter);
            collectionRevision = catalog.Revision;
        }
        if (filtered.Length == 0) { Text(ui.L("No matching cards.", "Keine passenden Karten."), ui.Muted); return; }
        int last = (filtered.Length - 1) / rows;
        pageIndex = Math.Min(last, pageIndex);
        if (ui.Button(ui.L("Previous", "Zurück"), enabled: pageIndex > 0)) pageIndex--;
        ImGui.SameLine(0, 8 * S);
        if (ui.Button(ui.L("Next", "Weiter"), enabled: pageIndex < last)) pageIndex++;
        ImGui.SameLine(0, 12 * S);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 7 * S);
        Text(ui.L($"Page {pageIndex + 1} of {last + 1}    ·    {filtered.Length} cards",
            $"Seite {pageIndex + 1} von {last + 1}    ·    {filtered.Length} Karten"), ui.Muted);
        ui.Card("list", () =>
        {
            foreach (var item in filtered.Skip(pageIndex * rows).Take(rows))
                Row(ui, item, item.Owned ? ui.L("Owned", "Im Besitz") : ui.L("Missing", "Fehlend"), item.Owned);
        });
    }

    private void Row(Panel ui, Entry card, string detail, bool accent)
    {
        var origin = ImGui.GetCursorScreenPos();
        Art(card.Id, 40);
        ImGui.SameLine();
        ImGui.BeginGroup();
        ui.Strong(ui.L(card.Name, card.German));
        Text($"#{card.Id}   ·   " + (card.Stars == 1 ? ui.L("1 star", "1 Stern") : ui.L($"{card.Stars} stars", $"{card.Stars} Sterne")) + $"   ·   {Numbers(card.Face)}", ui.Muted);
        ImGui.EndGroup();
        var end = ImGui.GetCursorScreenPos();
        // At the row's end, by the card's own width (not the window's).
        // No chip when there is nothing to say beside the card (a list that is all one kind).
        if (detail.Length > 0)
        {
            ImGui.SetCursorScreenPos(origin + new Vector2(0, 10 * S));
            ImGui.SetCursorScreenPos(origin + new Vector2(ui.Remaining() - ui.ChipWidth(detail), 10 * S));
            ui.Chip(detail, accent ? ui.Accent : ui.Muted);
        }
        ImGui.SetCursorScreenPos(end);
    }

    private static string Numbers(Card face)
    {
        static string Number(int n) => n == 10 ? "A" : n.ToString();
        return $"{Number(face.Top)} / {Number(face.Right)} / {Number(face.Bottom)} / {Number(face.Left)}";
    }

    private void Art(int id, float width)
    {
        var size = new Vector2(width, width * 128 / 104) * S;
        if (textures.TryGetFromGameIcon(new GameIconLookup((uint)(87000 + id)), out var image) && image.GetWrapOrDefault() is { } wrap)
            ImGui.Image(wrap.Handle, size);
        else ImGui.Dummy(size);
    }
}
