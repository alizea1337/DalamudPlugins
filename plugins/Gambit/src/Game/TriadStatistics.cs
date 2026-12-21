using Gambit.Logic;
using TableUI;
using TableUI.Logic;
using static TableUI.Panel;

namespace Gambit.Game;

// The Statistics page: this character's finished matches over the chosen period, from the statistics file.
internal sealed partial class Triad
{
    private int period = 1;
    private bool clearing;
    private (int Revision, ulong Character, int Period, long Minute) summed = (-1, 0, -1, 0);
    private TriadSummary? summary;

    private TriadSummary Summary()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var key = (records.Revision, records.Character, period, now / 60);
        if (summary == null || key != summed)
        {
            summed = key;
            summary = TriadStats.Summarise(records.Mine, now, Records.PeriodDays[Math.Clamp(period, 0, 3)]);
        }
        return summary;
    }

    private void Statistics(Panel ui)
    {
        int saved = records.Mine.Count;
        // Achievements stand apart from the period and from saved matches: they are read from the character.
        if (records.Character != 0) AchievementCard(ui);
        bool show = StatsPage.Head(ui, ref period, records.Character, saved, Summary().Matches);
        if (show) StatisticsCards(ui, Summary());
        if (saved > 0) StatsPage.Clear(ui, ref clearing, saved, records.ClearMine);
    }

    private static void StatisticsCards(Panel ui, TriadSummary sum)
    {
        ui.Card("stats-matches", () =>
        {
            ui.Heading(ui.L("Matches", "Partien"));
            Gap(2);
            ui.Stats(
                new(ui.L("Played", "Gespielt"), ui.Number(sum.Matches),
                    sum.WinRate is { } rate ? ui.L($"{ui.Number(rate * 100, "0")} % won", $"{ui.Number(rate * 100, "0")} % gewonnen") : null),
                new(ui.L("Won", "Gewonnen"), ui.Number(sum.Wins)),
                new(ui.L("Lost", "Verloren"), ui.Number(sum.Losses)),
                new(ui.L("Drawn", "Unentschieden"), ui.Number(sum.Draws)));
        });
        ui.Card("stats-who", () =>
        {
            ui.Heading(ui.L("Who and where", "Wer und wo"));
            Gap(2);
            List<Stat> stats =
            [
                new(ui.L("Played by autoplay", "Von der Automatik"), ui.Number(sum.Autoplay),
                    ui.L($"You played {sum.Player} yourself", $"{sum.Player} selbst gespielt")),
                new(ui.L("At a table in the world", "An einem Tisch in der Welt"), ui.Number(sum.Outside),
                    ui.L("NPCs and challenges", "NPCs und Herausforderungen")),
                new(ui.L("In the Duty Finder", "Über die Inhaltssuche"), ui.Number(sum.InDuty),
                    ui.L("Battlehall and Invitational Parlor", "Battlehall und Einladungsturnier")),
            ];
            ui.Stats([.. stats]);
        });
        if (sum.Mgp != null || sum.Cards != null)
            ui.Card("stats-gains", () =>
            {
                ui.Heading(ui.L("Rewards", "Belohnungen"));
                Gap(2);
                List<Stat> stats = [];
                if (sum.Mgp is { } mgp) stats.Add(new(ui.L("MGP won", "Gewonnene MGP"), ui.Number(mgp), ui.L("Gained during these matches", "In diesen Partien erhalten")));
                if (sum.Cards is { } cards) stats.Add(new(ui.L("Cards won", "Gewonnene Karten"), ui.Number(cards)));
                ui.Stats([.. stats]);
            });
    }
}
