using TableUI;
using TableUI.Logic;
using Tenpai.Logic;
using static TableUI.Panel;

namespace Tenpai.Game;

// The Statistics page: this character's finished matches over the chosen period, from the statistics file.
internal sealed partial class Mahjong
{
    private int period = 1;
    private bool clearing;
    private (int Revision, ulong Character, int Period, long Minute) summed = (-1, 0, -1, 0);
    private MahjongSummary? summary;

    private MahjongSummary Summary()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var key = (records.Revision, records.Character, period, now / 60);
        if (summary == null || key != summed)
        {
            summed = key;
            summary = MahjongStats.Summarise(records.Mine, now, Records.PeriodDays[Math.Clamp(period, 0, 3)]);
        }
        return summary;
    }

    private void Statistics(Panel ui)
    {
        int saved = records.Mine.Count;
        bool show = StatsPage.Head(ui, ref period, records.Character, saved, Summary().Matches);
        if (show) StatisticsCards(ui, Summary());
        if (saved > 0) StatsPage.Clear(ui, ref clearing, saved, records.ClearMine);
    }

    private static string Signed(Panel ui, double value, string format = "#,0") =>
        value.ToString($"+{format};-{format};0", ui.Culture);

    private static void StatisticsCards(Panel ui, MahjongSummary sum)
    {
        string unread = ui.L("Not read yet", "Noch nicht gelesen");
        ui.Card("stats-matches", () =>
        {
            ui.Heading(ui.L("Matches", "Partien"));
            Gap(2);
            ui.Stats(
                new(ui.L("Played", "Gespielt"), ui.Number(sum.Matches),
                    ui.L($"{sum.Ranked} ranked · {sum.Unranked} not ranked", $"{sum.Ranked} Rangliste · {sum.Unranked} ohne Wertung")),
                new(ui.L("Average place", "Durchschnittlicher Platz"), sum.AveragePlace is { } place ? ui.Number(place, "0.00") : "–",
                    sum.AveragePlace != null ? ui.L("1st is best, 4th last", "Platz 1 ist der beste") : unread),
                new(ui.L("Average final points", "Durchschnittliche Endpunkte"), sum.AveragePoints is { } points ? ui.Number(points) : "–",
                    sum.AveragePoints != null ? ui.L("At the end of each match", "Am Ende jeder Partie") : unread),
                new(ui.L("Played by autoplay", "Von der Automatik"), ui.Number(sum.Autoplay),
                    ui.L($"You played {sum.Player} yourself", $"{sum.Player} selbst gespielt")));
        });
        if (sum.Places.Sum() > 0)
            ui.Card("stats-places", () =>
            {
                ui.Heading(ui.L("Placement", "Platzierung"));
                Gap(2);
                ui.Shares([ui.L("1st", "1."), ui.L("2nd", "2."), ui.L("3rd", "3."), ui.L("4th", "4.")], sum.Places);
            });
        if (sum.Rating is { } rating)
            ui.Card("stats-rating", () =>
            {
                ui.Heading(ui.L("Rating", "Wertung"));
                Gap(2);
                ui.Stats(
                    new(ui.L("At the start", "Zu Beginn"), ui.Number(rating.Start), ui.L("Before the first ranked match", "Vor der ersten Ranglistenpartie")),
                    new(ui.L("Now", "Jetzt"), ui.Number(rating.End), ui.L("After the last reading", "Nach dem letzten Wert")),
                    new(ui.L("Change", "Veränderung"), Signed(ui, rating.Change),
                        rating.PerMatch is { } per ? ui.L($"{Signed(ui, per, "#,0.0")} per match", $"{Signed(ui, per, "#,0.0")} pro Partie") : null));
                Gap(6);
                if (rating.Trend.Length >= 2) ui.Trend(rating.Trend);
                else ui.Small(ui.L("The trend line appears after two ranked matches.", "Die Verlaufslinie erscheint nach zwei Ranglistenpartien."));
            });
        else if (sum.Ranked > 0)
            ui.Card("stats-rating", () =>
            {
                ui.Heading(ui.L("Rating", "Wertung"));
                Text(ui.L("Your rating could not be read in these matches yet.", "Deine Wertung konnte in diesen Partien noch nicht gelesen werden."), ui.Muted);
            });
        if (sum.Hands is { } hands)
            ui.Card("stats-hands", () =>
            {
                ui.Heading(ui.L("Hands", "Hände"));
                Gap(2);
                ui.Stats(
                    new(ui.L("Hands won", "Gewonnene Hände"), ui.Number(hands.WinRate * 100, "0") + " %",
                        ui.L($"Ron {hands.Ron} · Tsumo {hands.Tsumo} of {hands.Hands}", $"Ron {hands.Ron} · Tsumo {hands.Tsumo} von {hands.Hands}")),
                    new(ui.L("Dealt in", "In Ron gespielt"), ui.Number(hands.DealInRate * 100, "0") + " %", ui.L("Your discard won a hand", "Dein Abwurf gab einem Gegner Ron")),
                    new(ui.L("Riichi", "Riichi"), ui.Number(hands.RiichiRate * 100, "0") + " %", ui.L("Of the hands played", "Der gespielten Hände")),
                    new(ui.L("Calls", "Ausrufe"), ui.Number(hands.Pon + hands.Chi + hands.Kan),
                        ui.L($"Pon {hands.Pon} · Chi {hands.Chi} · Kan {hands.Kan}", $"Pong {hands.Pon} · Chi {hands.Chi} · Kang {hands.Kan}")));
            });
    }
}
