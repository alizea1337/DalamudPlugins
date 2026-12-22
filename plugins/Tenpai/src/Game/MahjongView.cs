using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using TableUI;
using Tenpai.Logic;
using static TableUI.Panel;

namespace Tenpai.Game;

internal sealed partial class Mahjong
{
    public override void Options(Panel ui)
    {
        ui.Card("dora", () =>
        {
            ui.Heading(ui.L("Dora display", "Dora-Anzeige"));
            Text(ui.L("Match your in-game setting to favour bonus tiles. Leave this off if unsure.",
                "Wähle die Anzeige aus dem Spiel, um Bonussteine zu bevorzugen. Im Zweifel ausgeschaltet lassen."), ui.Muted);
            Gap(2);
            var mode = Settings.DoraMode;
            if (ui.Segmented("dora", [ui.L("Off", "Aus"), ui.L("Doman", "Domanisch"), ui.L("Traditional", "Traditionell")], ref mode))
            { Settings.DoraMode = mode; ui.Save(); }
        });
        ui.Card("think", () =>
        {
            ui.Heading(ui.L("Look-ahead", "Vorausschau"));
            Text(ui.L("Plays each choice to the end of the hand many times and keeps the best. It always leaves about five seconds of the game's turn clock, or more.",
                "Spielt jede Wahl viele Male bis zum Ende der Hand durch und nimmt die beste. Von der Zugzeit im Spiel bleiben immer etwa fünf Sekunden oder mehr."), ui.Muted);
            Gap(2);
            int[] seconds = [0, 2, 5, 10];
            int index = Array.IndexOf(seconds, Settings.ThinkSeconds);
            if (index < 0) index = 3;
            if (ui.Segmented("think", [ui.L("Off", "Aus"), "2 s", "5 s", "10 s"], ref index))
            { Settings.ThinkSeconds = seconds[index]; ui.Save(); }
        });
    }

    public override Dalamud.Interface.FontAwesomeIcon[] PageIcons =>
        [Dalamud.Interface.FontAwesomeIcon.ThLarge, Dalamud.Interface.FontAwesomeIcon.BookOpen, Dalamud.Interface.FontAwesomeIcon.ChartLine];

    public override string[] Pages(Panel ui) =>
        [ui.L("Table", "Tisch"), ui.L("Reading a hand", "Hand verstehen"), ui.L("Statistics", "Statistik")];

    public override void Draw(Panel ui, int page)
    {
        if (page == 1) { Guide(ui); return; }
        if (page == 2) { Statistics(ui); return; }
        if (plan == null || turn == null)
        {
            var home = !Active && !ui.Compact;
            if (home && SaucerView.Replaces(Saucer)) SaucerView.Draw(ui, Saucer, Settings, Act);
            else ui.Card("table", () =>
            {
                ui.Heading(!Active ? ui.L("Waiting for a table", "Warte auf einen Tisch")
                    : Manual ? ui.L("Play this turn yourself", "Spiele diesen Zug selbst")
                    : plan?.Action == Call.Next ? ui.L("Hand complete", "Hand beendet")
                    : turn != null ? ui.L("Comparing discards", "Prüfe Abwürfe")
                    : ui.L("Waiting for your turn", "Warte auf deinen Zug"));
                Text(!Active ? ui.L("Join a Doman Mahjong table. Your suggested tile will have a blue outline.",
                        "Starte eine Partie Domanisches Mahjong. Der empfohlene Stein wird blau umrandet.")
                    : Manual || why != Reason.None ? Explain(ui, Shown)
                    : ui.L("Advice follows the tiles on the table.", "Hinweise folgen den Steinen am Tisch."), ui.Muted);
                Code(ui);
            });
            if (home)
            {
                if (!SaucerView.Replaces(Saucer)) SaucerView.Draw(ui, Saucer, Settings, Act);
                ui.Card("scope", () =>
                {
                    ui.Heading(ui.L("All tables", "Alle Tische"));
                    Text(ui.L("Autoplay also plays ranked matches and stays on for the next game. Stop with /tenpai stop.",
                        "Die Automatik spielt auch Ranglistenpartien und bleibt für die nächste Partie an. Stopp mit /tenpai stop."), ui.Muted);
                });
            }
            return;
        }
        Advice(ui, turn.Slots, plan);
    }

    private void Advice(Panel ui, Slot[] slots, Decision decision)
    {
        var best = decision.Moves.FirstOrDefault();
        ui.Card("move", () =>
        {
            string action = decision.Action switch
            {
                Call.Ron => "Ron",
                Call.Tsumo => "Tsumo",
                Call.Pon => ui.L("Pon", "Pong"),
                Call.Chi => "Chi",
                Call.Kan => ui.L("Kan", "Kang"),
                Call.Riichi => "Riichi",
                Call.Pass => ui.L("Pass", "Passen"),
                Call.Abort => ui.L("Redeal", "Neu geben"),
                Call.Discard => ui.L("Discard", "Abwerfen"),
                _ => ui.L("Play this turn yourself", "Spiele diesen Zug selbst")
            };
            bool show = best != null && decision.Action is Call.Discard or Call.Riichi;
            if (show)
            {
                var slot = slots[best!.Index];
                Face(slot.Icon, 46);
                ImGui.SameLine();
                ImGui.BeginGroup();
                ui.Heading($"{action}  ·  {NameOf(ui, slot.Tile)}");
                Text(ui.L($"Tile {best.Index + 1} from the left", $"Stein {best.Index + 1} von links"), ui.Accent);
                ImGui.EndGroup();
                Text(Summary(ui, best), ui.Muted);
                RiskLine(ui, slots, decision);
                if (best.Defensive)
                    Text(ui.L("An opponent is likely ready. This choice favours safety.", "Ein Gegner ist wahrscheinlich bereit. Sicherheit geht vor."), ui.Accent);
                if (best.Furiten)
                    Text(ui.L("Furiten. Win by drawing the tile yourself.", "Furiten. Du musst den Stein selbst ziehen."), ui.Warning);
            }
            else
            {
                ui.Heading(action);
                Text(decision.Action switch
                {
                    Call.Ron or Call.Tsumo => ui.L("The game offers a win.", "Du kannst gewinnen."),
                    Call.Pon => ui.L("The triplet brings the hand closer and keeps a yaku.", "Der Drilling bringt die Hand näher und behält ein Yaku."),
                    Call.Chi => ui.L("Take the sequence ", "Nimm die Folge ") + string.Join(" · ",
                        Enumerable.Range(decision.Low, 3).Select(k => NameOf(ui, new Tile(k)))) +
                        ui.L(". It brings the hand closer and keeps a yaku.", ". Sie bringt die Hand näher und behält ein Yaku."),
                    Call.Kan => ui.L("The quad costs no progress and adds a replacement tile.", "Das Quartett kostet keinen Fortschritt und bringt einen Ersatzstein."),
                    Call.Abort => ui.L("Nine different terminals and honours: take the redeal.", "Neun verschiedene Rand- und Bildsteine: lass neu geben."),
                    Call.Pass => ui.L("Keep your hand as it is.", "Behalte deine Hand bei."),
                    _ => Explain(ui, decision.Why)
                }, ui.Muted);
                if (decision.Action == Call.Manual) Code(ui);
            }
            if (ui.Compact && look is { Tallies.Length: > 1, Rounds: > 0 } seen && seen.Tallies.FirstOrDefault(t => t.Move == seen.Pick) is { } pick)
                Text(ui.L($"Look-ahead: {pick.Win:P0} win  ·  {pick.DealIn:P0} deal-in  ·  {pick.Points:+#,0;-#,0;0} points",
                    $"Vorausschau: {pick.Win:P0} Sieg  ·  {pick.DealIn:P0} Ron-Abgabe  ·  {pick.Points:+#,0;-#,0;0} Punkte"), ui.Muted);
            if (Manual && Settings.Autoplay && decision.Action != Call.Manual)
            {
                Text(ui.L("Autoplay waits for the next turn: ", "Die Automatik wartet auf den nächsten Zug: ") + Explain(ui, Shown), ui.Muted);
                Code(ui);
            }
        });
        Foresight(ui);
        if (best == null) return;
        if (ui.Compact)
        {
            if (decision.Action is Call.Discard or Call.Riichi) RiskLine(ui, slots, decision);
            if (best.Improving.Length > 0)
                Text(ui.L("Useful draws: ", "Hilfreiche Steine: ") +
                    string.Join(" · ", best.Improving.Select(i => NameOf(ui, new Tile(i)))), ui.Muted);
            if (decision.Moves.Length > 1)
                Text(ui.L("Other discards   ", "Andere Abwürfe   ") + string.Join("  ·  ",
                    decision.Moves.Skip(1).Take(2).Select(m => NameOf(ui, slots[m.Index].Tile))), ui.Muted);
            return;
        }
        ui.Card("hand", () =>
        {
            ui.Heading(ui.L("Your hand", "Deine Hand"));
            for (int i = 0; i < slots.Length; i++)
            {
                if (i > 0) ImGui.SameLine(0, (slots[i].Number == 13 ? 12 : 4) * S);
                Face(slots[i].Icon, 38);
                int risk = Risk.Of(risks, slots[i].Number);
                if (risk > 0)
                {
                    // The game's gem, repeated over the tile; the tooltip says it in words.
                    var min = ImGui.GetItemRectMin();
                    var max = ImGui.GetItemRectMax();
                    var dl = ImGui.GetWindowDrawList();
                    var at = new Vector2((min.X + max.X) / 2, min.Y + 5 * S);
                    dl.AddCircleFilled(at, 4 * S, ImGui.GetColorU32(RiskColour(risk)));
                    dl.AddCircle(at, 4 * S, ImGui.GetColorU32(new Vector4(0, 0, 0, 0.6f)), 12, 1 * S);
                }
                if (i == best.Index)
                    ImGui.GetWindowDrawList().AddRect(ImGui.GetItemRectMin() - new Vector2(2 * S),
                        ImGui.GetItemRectMax() + new Vector2(2 * S), ImGui.GetColorU32(ui.Accent), 5, ImDrawFlags.None, 3 * S);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(NameOf(ui, slots[i].Tile) + (risk > 0 ? "\n" + ui.L("Game: ", "Spiel: ") + RiskName(ui, risk) : ""));
            }
            if (best.Improving.Length > 0)
                Text(ui.L("Useful draws: ", "Hilfreiche Steine: ") +
                    string.Join(" · ", best.Improving.Select(i => NameOf(ui, new Tile(i)))), ui.Muted);
        });
        if (decision.Moves.Length > 1)
            ui.Card("more", () =>
            {
                ui.Heading(ui.L("Other discards", "Andere Abwürfe"));
                foreach (var move in decision.Moves.Skip(1).Take(3))
                {
                    var tile = slots[move.Index];
                    Face(tile.Icon, 22);
                    ImGui.SameLine();
                    int risk = Risk.Of(risks, tile.Number);
                    Text($"{NameOf(ui, tile.Tile)}    {Summary(ui, move)}" + (risk > 0 ? "    " + RiskName(ui, risk) : ""), ui.Muted);
                }
            });
    }

    // The game's own danger marker for the advised tile, and a ranked discard it marks lower. Colour plus words.
    private void RiskLine(Panel ui, Slot[] slots, Decision decision)
    {
        var best = decision.Moves.FirstOrDefault();
        if (best == null) return;
        int risk = Risk.Of(risks, slots[best.Index].Number);
        if (risk == 0) return;
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        float line = ImGui.GetTextLineHeight();
        dl.AddCircleFilled(start + new Vector2(5 * S, line / 2), 4 * S, ImGui.GetColorU32(RiskColour(risk)));
        ImGui.SetCursorScreenPos(start + new Vector2(14 * S, 0));
        Text(ui.L($"The game marks this tile: {RiskName(ui, risk)}.", $"Das Spiel markiert diesen Stein: {RiskName(ui, risk)}."),
            risk == 3 ? ui.Warning : ui.Muted);
        if (Risk.Lower(slots, decision.Moves, risks) is { } lower)
        {
            int other = Risk.Of(risks, slots[lower.Index].Number);
            Text(ui.L($"Lower risk by the game's marks: {NameOf(ui, slots[lower.Index].Tile)} (tile {lower.Index + 1}, {(other == 0 ? "unmarked" : RiskName(ui, other))}).",
                $"Laut Spiel weniger riskant: {NameOf(ui, slots[lower.Index].Tile)} (Stein {lower.Index + 1}, {(other == 0 ? "ohne Markierung" : RiskName(ui, other))})."), ui.Muted);
        }
    }

    private static string RiskName(Panel ui, int risk) => risk switch
    {
        3 => ui.L("high risk", "hohes Risiko"),
        2 => ui.L("medium risk", "mittleres Risiko"),
        _ => ui.L("low risk", "geringes Risiko"),
    };

    // The game's gem colours: red, orange, yellow-green.
    private static Vector4 RiskColour(int risk) => risk switch
    {
        3 => new(0.93f, 0.27f, 0.27f, 1),
        2 => new(0.98f, 0.62f, 0.16f, 1),
        _ => new(0.70f, 0.86f, 0.30f, 1),
    };

    // The look-ahead's top three by points, the advised one marked, so colour is not the only sign.
    private void Foresight(Panel ui)
    {
        if (ui.Compact || look is not { Tallies.Length: > 1, Rounds: > 0 } seen) return;
        ui.Card("look", () =>
        {
            ui.Heading(ui.L("Look-ahead", "Vorausschau"));
            double secs = seen.Elapsed / 1000.0;
            Text(seen.Done
                ? ui.L($"{seen.Rounds} hands played to the end in {secs:0.0} s.", $"{seen.Rounds} Hände in {secs:0.0} s zu Ende gespielt.")
                : ui.L($"Thinking. {seen.Rounds} hands played to the end so far.", $"Denkt nach. Bisher {seen.Rounds} Hände zu Ende gespielt."), ui.Muted);
            Gap(2);
            float x = ImGui.GetCursorPosX();
            void Columns(string a, string b, string c, string d, Vector4 first, Vector4 rest, bool small)
            {
                void Cell(string text, Vector4 colour) { if (small) ui.Small(text, colour); else Text(text, colour); }
                Cell(a, first);
                ImGui.SameLine(x + 190 * S); Cell(b, rest);
                ImGui.SameLine(x + 250 * S); Cell(c, rest);
                ImGui.SameLine(x + 330 * S); Cell(d, rest);
            }
            Columns("", ui.L("Win", "Sieg"), ui.L("Deal-in", "Ron-Abgabe"), ui.L("Points", "Punkte"), ui.Muted, ui.Muted, true);
            // The marked row is the choice being advised: the engine's own unless another is clearly ahead.
            var shown = seen.Tallies.Take(3).ToList();
            if (seen.Tallies.FirstOrDefault(t => t.Move == seen.Pick) is { } picked && !shown.Contains(picked)) shown[^1] = picked;
            foreach (var t in shown)
            {
                bool top = t.Move == seen.Pick;
                Columns((top ? "> " : "  ") + Label(ui, t.Move), $"{t.Win:P0}", $"{t.DealIn:P0}", $"{t.Points:+#,0;-#,0;0}",
                    top ? ui.Accent : ui.Ink, top ? ui.Ink : ui.Muted, false);
            }
        });
    }

    private static string Label(Panel ui, Candidate move) => move.Action switch
    {
        Call.Discard => NameOf(ui, new Tile(move.Kind)),
        Call.Riichi => "Riichi · " + NameOf(ui, new Tile(move.Kind)),
        Call.Pon => ui.L("Pon", "Pong"),
        Call.Kan => ui.L("Kan", "Kang"),
        Call.Chi => "Chi " + string.Join("-", Enumerable.Range(move.Low, 3).Select(k => k % 9 + 1)) + " " + NameOf(ui, new Tile(move.Low)).Split(' ')[^1],
        Call.Pass => ui.L("Pass", "Passen"),
        _ => move.Action.ToString(),
    };

    // A hand-over by the turn guard itself carries no reason of its own.
    private Reason Shown => why == Reason.None && Manual ? Reason.Stalled : why;

    private string Explain(Panel ui, Reason reason) => reason switch
    {
        Reason.Picker => ui.L("A choice of tiles is open in the game.", "Im Spiel ist eine Steinauswahl offen."),
        Reason.NoHand => ui.L("Your hand is not on screen.", "Deine Hand ist nicht zu sehen."),
        Reason.HandTile => ui.L($"Tile {detail + 1} of your hand could not be read.", $"Stein {detail + 1} deiner Hand ist nicht lesbar."),
        Reason.HandCount => ui.L($"{detail} tiles read, which does not fit your called sets.", $"{detail} Steine gelesen, das passt nicht zu deinen Meldungen."),
        Reason.HandCopies => ui.L("Your hand shows more than four copies of a tile.", "Deine Hand zeigt mehr als vier gleiche Steine."),
        Reason.OwnMeld => ui.L("One of your called sets could not be read.", "Eine deiner Meldungen ist nicht lesbar."),
        Reason.NoOptions => ui.L("The call buttons could not be read.", "Die Ruf-Schaltflächen sind nicht lesbar."),
        Reason.UnknownOption => ui.L("A call button has a name Tenpai does not know.", "Eine Ruf-Schaltfläche hat einen unbekannten Namen."),
        Reason.OddOptions => ui.L("The call buttons do not fit this turn.", "Die Ruf-Schaltflächen passen nicht zu diesem Zug."),
        Reason.Complete => ui.L("Your hand is complete, but the game offers no win.", "Deine Hand ist fertig, aber das Spiel bietet keinen Sieg an."),
        Reason.NoMove => ui.L("No tile can be discarded.", "Kein Stein kann abgeworfen werden."),
        Reason.Slow => ui.L("The calculation took too long.", "Die Berechnung hat zu lange gedauert."),
        Reason.LostTile => ui.L("The suggested tile is not on screen.", "Der empfohlene Stein ist nicht zu sehen."),
        Reason.Raised => ui.L("Another tile is already raised.", "Ein anderer Stein ist schon angehoben."),
        Reason.Declared => ui.L("Your hand changed after riichi.", "Deine Hand hat sich nach Riichi geändert."),
        Reason.NotReady => ui.L("The game's buttons did not match the plan.", "Die Schaltflächen im Spiel passten nicht zum Plan."),
        Reason.Refused => ui.L("The game did not take the input.", "Das Spiel hat die Eingabe nicht angenommen."),
        Reason.Stalled => ui.L("The game did not move on in time.", "Das Spiel ging nicht rechtzeitig weiter."),
        Reason.GameData => ui.L("Since the last game patch, Tenpai can't read the names of the call buttons, so advice and autoplay stay off until Tenpai is updated.",
            "Seit dem letzten Patch kann Tenpai die Namen der Ruf-Schaltflächen nicht lesen, daher bleiben Hinweise und Automatik aus, bis Tenpai aktualisiert ist."),
        Reason.OwnSeat => ui.L("Your score panel isn't where Tenpai expects it, so it can't tell your tiles from the others'. Until it is, your turns are left to you.",
            "Deine Punkteanzeige ist nicht dort, wo Tenpai sie erwartet, daher kann es deine Steine nicht von denen der anderen unterscheiden. Bis dahin überlässt es dir deine Züge."),
        _ => ui.L("No reliable move available.", "Kein sicherer Zug erkennbar.")
    };

    // The short code lets a screenshot say exactly which check failed.
    private void Code(Panel ui)
    {
        var reason = Shown;
        if (reason != Reason.None) ui.Small($"{reason} {detail}", ui.Muted);
    }

    private static string Summary(Panel ui, Discard choice)
    {
        string distance = choice.Distance == 0 ? ui.L("Ready", "Bereit") :
            ui.L($"{choice.Distance} from ready", $"Noch {choice.Distance} bis Tenpai");
        return distance + ui.L(choice.Copies == 1 ? "  ·  1 useful tile unseen" : $"  ·  {choice.Copies} useful tiles unseen",
            choice.Copies == 1 ? "  ·  1 hilfreicher Stein ungesehen" : $"  ·  {choice.Copies} hilfreiche Steine ungesehen");
    }

    private static string NameOf(Panel ui, Tile tile)
    {
        string[] names = [ui.L("Characters", "Zeichen"), ui.L("Circles", "Kreise"), ui.L("Bamboo", "Bambus"),
            ui.L("East", "Ost"), ui.L("South", "Süd"), ui.L("West", "West"), ui.L("North", "Nord"),
            ui.L("White dragon", "Weißer Drache"), ui.L("Green dragon", "Grüner Drache"), ui.L("Red dragon", "Roter Drache")];
        if (tile.Kind >= 27) return names[tile.Kind - 24];
        return $"{tile.Kind % 9 + 1} {names[tile.Kind / 9]}" + (tile.Red ? ui.L(" (red)", " (rot)") : "");
    }

    private void Face(int icon, float width)
    {
        if (textures.TryGetFromGameIcon(new GameIconLookup((uint)icon), out var image) && image.GetWrapOrDefault() is { } wrap)
            ImGui.Image(wrap.Handle, new Vector2(width, width * 1.3f) * S);
        else ImGui.TextUnformatted(Tile.Decode(icon).ToString());
    }

    private void Guide(Panel ui)
    {
        ui.Card("example", () =>
        {
            ui.Heading(ui.L("Example hand", "Beispielhand"));
            int[] hand = [0,1,2,3,4,5,15,16,17,21,22,28,28,33];
            for (int i = 0; i < hand.Length; i++)
            {
                if (i > 0) ImGui.SameLine(0, 4 * S);
                Face(76041 + hand[i], 38);
            }
            Text(ui.L("Discard the red dragon on the right. Either 3 or 6 of Bamboo then completes the hand.",
                "Wirf den roten Drachen rechts ab. Danach vervollständigt Bambus 3 oder 6 die Hand."), ui.Accent);
        });
        ui.Card("terms", () =>
        {
            ui.Heading(ui.L("Useful draws", "Hilfreiche Steine"));
            Text(ui.L("A useful draw brings you closer to a complete hand. Unseen copies can be in another hand or the dead wall. You still need a yaku to win.",
                "Diese Steine bringen dich einer vollständigen Hand näher. Ungesehene Steine können bei Gegnern oder in der toten Mauer liegen. Für einen Sieg brauchst du ein Yaku."), ui.Muted);
        });
    }
}
