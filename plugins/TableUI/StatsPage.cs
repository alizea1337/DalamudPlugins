using Dalamud.Bindings.ImGui;
using static TableUI.Panel;

namespace TableUI;

/// <summary>The parts both Statistics pages share: the period switch with the empty states, and clearing with a confirm step.</summary>
internal static class StatsPage
{
    /// <summary>
    /// The period switch, or the card that says why there is nothing to show yet. True when the page has matches to show.
    /// </summary>
    public static bool Head(Panel ui, ref int period, ulong character, int saved, int shown)
    {
        if (character == 0)
        {
            ui.Card("stats-out", () =>
            {
                ui.Heading(ui.L("Log in to see your statistics", "Melde dich an, um deine Statistik zu sehen"));
                Text(ui.L("Each character has its own statistics.", "Jeder Charakter hat seine eigene Statistik."), ui.Muted);
            });
            return false;
        }
        if (saved == 0)
        {
            ui.Card("stats-empty", () =>
            {
                ui.Heading(ui.L("No matches yet", "Noch keine Partien"));
                Text(ui.L("Every match you finish from now on is counted here, with or without autoplay. Only numbers are saved, on this PC, for each character on its own.",
                    "Jede Partie, die du ab jetzt beendest, wird hier gezählt, mit oder ohne Automatik. Gespeichert werden nur Zahlen, auf diesem PC und für jeden Charakter getrennt."), ui.Muted);
            });
            return false;
        }
        ui.Segmented("period", [ui.L("7 days", "7 Tage"), ui.L("14 days", "14 Tage"), ui.L("30 days", "30 Tage"), ui.L("All", "Alle")], ref period);
        Gap(6);
        if (shown > 0) return true;
        int days = Logic.Records.PeriodDays[Math.Clamp(period, 0, 3)];
        ui.Card("stats-period", () =>
        {
            ui.Heading(ui.L($"No matches in the last {days} days", $"Keine Partien in den letzten {days} Tagen"));
            Text(ui.L("Choose a longer time to see older matches.", "Wähle einen längeren Zeitraum, um ältere Partien zu sehen."), ui.Muted);
        });
        return false;
    }

    /// <summary>The card to delete this character's statistics: a danger button, then a second step that names what goes.</summary>
    public static void Clear(Panel ui, ref bool confirming, int saved, Action clear)
    {
        bool asking = confirming;
        ui.Card("stats-clear", () =>
        {
            ui.Strong(ui.L("Clear statistics", "Statistik löschen"));
            if (!asking)
            {
                Text(ui.L($"Deletes the {saved} saved matches of this character. Other characters keep theirs.",
                    $"Löscht die {saved} gespeicherten Partien dieses Charakters. Andere Charaktere behalten ihre."), ui.Muted);
                Gap(4);
                if (ui.Button(ui.L("Clear statistics", "Statistik löschen"), Kind.Danger)) asking = true;
                return;
            }
            Text(ui.L($"Delete all {saved} matches of this character? This cannot be undone.",
                $"Alle {saved} Partien dieses Charakters löschen? Das lässt sich nicht rückgängig machen."), ui.Warning);
            Gap(4);
            if (ui.Button(ui.L("Delete", "Löschen"), Kind.Danger)) { clear(); asking = false; }
            ImGui.SameLine(0, 10 * S);
            if (ui.Button(ui.L("Keep them", "Behalten"))) asking = false;
        });
        confirming = asking;
    }
}
