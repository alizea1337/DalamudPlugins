using System.Numerics;
using Dalamud.Bindings.ImGui;
using TableUI.Logic;
using static TableUI.Panel;

namespace TableUI;

/// <summary>The home page's Gold Saucer cards: "Locked" with the quest chain and an Unlock button, or "Queue".</summary>
internal static class SaucerView
{
    /// <summary>While the mode is locked its card takes the place of the "waiting for a match" card.</summary>
    public static bool Replaces(SaucerState? s) => s?.Screen is SaucerCard.NeedsStory or SaucerCard.Locked or SaucerCard.Unlocking;

    public static void Draw(Panel ui, SaucerState? s, Preferences prefs, Action<SaucerIntent> act)
    {
        if (s == null || s.Screen == SaucerCard.LoggedOut) return;
        if (s.Screen == SaucerCard.Queue) Queue(ui, s, prefs, act);
        else Locked(ui, s, act);
    }

    private static string Name(Panel ui, QuestLine q) => ui.L($"\"{q.En}\"", $"\"{q.De}\"");
    private static string Name(Panel ui, NamedEntry e) => ui.L(e.En, e.De);

    private static void Locked(Panel ui, SaucerState s, Action<SaucerIntent> act)
    {
        var mode = ui.L(s.Mode.En, s.Mode.De);
        var unlocking = s.Screen == SaucerCard.Unlocking;
        ui.Card("unlock", () =>
        {
            TitleRow(ui, ui.L($"{mode} is locked", $"{mode} ist noch gesperrt"),
                unlocking ? ui.L("Unlocking", "Wird freigeschaltet") : ui.L("Locked", "Gesperrt"), unlocking ? ui.Accent : ui.Muted);
            if (s.Screen == SaucerCard.NeedsStory)
            {
                var envoys = string.Join(ui.L(", ", ", "), s.Story.Take(s.Story.Length - 1).Select(q => Name(ui, q)))
                    + ui.L(" or ", " oder ") + Name(ui, s.Story[^1]);
                Text(ui.L($"The main story isn't far enough yet. First finish {envoys}, the level 14 main story quest of your starting city. The Gold Saucer opens after it.",
                    $"Die Hauptgeschichte ist noch nicht weit genug. Schließe zuerst {envoys} ab, die Hauptszenario-Quest deiner Startstadt auf Stufe 14. Danach öffnet sich das Gold Saucer."), ui.Ink);
            }
            else Text(s.Provenance
                    ? ui.L("These quests unlock it. Provenance can play them for you.", "Diese Quests schalten es frei. Provenance kann sie für dich spielen.")
                    : ui.L("These quests unlock it.", "Diese Quests schalten es frei."), ui.Muted);
            Gap(4);
            foreach (var q in s.Chain) QuestRow(ui, q);
            Gap(4);
            RunLine(ui, s);
            if (!s.Provenance)
            {
                ui.Small(ui.L("Provenance needed to unlock automatically. Play the quests above yourself; the list updates as you finish them.",
                    "Für die automatische Freischaltung wird Provenance gebraucht. Spiele die Quests oben selbst; die Liste zeigt deinen Fortschritt."));
                return;
            }
            // Without the main story there is nothing to press: the hint above says what to do.
            if (s.Screen == SaucerCard.NeedsStory) return;
            Gap(4);
            if (unlocking)
            {
                if (ui.Button(ui.L("Stop", "Stoppen"), Kind.Danger, tooltip: ui.L("Stops Provenance's quest run.", "Beendet Provenances Questlauf.")))
                    act(new SaucerIntent.Stop());
                return;
            }
            if (ui.Button(s.Ours && s.Run.Kind == RunKind.Failed ? ui.L("Try again", "Erneut versuchen") : ui.L("Unlock", "Freischalten"),
                    Kind.Primary, tooltip: ui.L("Provenance travels to each quest giver and plays the quests that aren't done.",
                        "Provenance reist zu jedem Questgeber und spielt die Quests, die noch offen sind.")))
                act(new SaucerIntent.Play(s.Chain.Where(q => !q.Done).Select(q => q.Id).ToArray()));
        });
    }

    private static void Queue(Panel ui, SaucerState s, Preferences prefs, Action<SaucerIntent> act)
    {
        ui.Card("queue", () =>
        {
            TitleRow(ui, ui.L("Queue for a match", "Für eine Partie anmelden"),
                s.InQueue ? ui.L("In the queue", "In der Warteschlange") : ui.L("Unlocked", "Freigeschaltet"), s.InQueue ? ui.Accent : ui.Muted);
            var entries = s.Entries.Select(e => e.Entry).ToArray();
            var current = s.Selected.Entry;
            var kinds = entries.Select(e => e.Kind).Distinct().ToArray();
            var kind = s.Mode.Kinds[current.Kind];
            if (kinds.Length > 1)
            {
                var labels = kinds.Select(k => s.Mode.Kinds[k].GameName
                    ? Name(ui, s.Entries.First(e => e.Entry.Kind == k)) : ui.L(s.Mode.Kinds[k].En, s.Mode.Kinds[k].De)).ToArray();
                var index = Array.IndexOf(kinds, current.Kind);
                if (ui.Segmented("kind", labels, ref index)) Choose(ui, prefs, Unlock.Switch(entries, current, kinds[index], null));
                Gap(2);
            }
            if (entries.Count(e => e.Kind == current.Kind) > 1)
            {
                var length = current.Quick ? 1 : 0;
                if (ui.Segmented("length", [ui.L("Full match", "Ganze Partie"), ui.L("Quick match", "Schnelle Partie")], ref length))
                    Choose(ui, prefs, Unlock.Switch(entries, current, null, length == 1));
                Gap(2);
            }
            if (!kind.GameName || kinds.Length == 1) ui.Strong(Name(ui, s.Selected));
            ui.Small(ui.L(kind.AboutEn, kind.AboutDe));
            Gap(6);
            if (ui.Checkbox(ui.L("Queue again after each match", "Nach jeder Partie erneut anmelden"), ref prefs.Requeue,
                    ui.L("Registers for the same entry when you're back from a match. Stops if you leave the queue yourself.",
                        "Meldet dich wieder für denselben Eintrag an, sobald du von einer Partie zurück bist. Hört auf, wenn du die Warteschlange selbst verlässt.")))
                ui.Save();
            Gap(4);
            QueueLine(ui, s);
            var working = s.Queue is QueueStep.Opening or QueueStep.Selecting or QueueStep.Joining or QueueStep.Confirming;
            if (ui.Button(ui.L("Queue", "Anmelden"), Kind.Primary, enabled: !working && !s.InQueue,
                    tooltip: s.InQueue ? ui.L("You're already in a queue or a duty.", "Du bist schon in einer Warteschlange oder einem Inhalt.")
                        : ui.L("Opens the Duty Finder at this entry and registers you.", "Öffnet die Inhaltssuche bei diesem Eintrag und meldet dich an.")))
                act(new SaucerIntent.Queue(current.Condition));

            foreach (var (quest, entry) in s.Later)
            {
                Gap(10);
                Text(ui.L($"{Name(ui, entry)} opens with the quest {Name(ui, quest)}.",
                    $"{Name(ui, entry)} wird mit der Quest {Name(ui, quest)} freigeschaltet."), ui.Muted);
                RunLine(ui, s);
                if (!s.Provenance) continue;
                Gap(2);
                if (s.Ours && s.Run.Kind is RunKind.Running or RunKind.Waiting)
                {
                    if (ui.Button(ui.L("Stop", "Stoppen"), Kind.Danger)) act(new SaucerIntent.Stop());
                }
                else if (ui.Button(ui.L("Unlock it", "Freischalten"),
                             tooltip: ui.L("Provenance plays the quest for you.", "Provenance spielt die Quest für dich.")))
                    act(new SaucerIntent.Play([quest.Id]));
            }
        });
    }

    private static void Choose(Panel ui, Preferences prefs, DutyEntry entry)
    {
        prefs.QueueRow = entry.Condition;
        ui.Save();
    }

    /// <summary>A card title with a status chip at the card's right edge.</summary>
    private static void TitleRow(Panel ui, string title, string chip, Vector4 colour)
    {
        var start = ImGui.GetCursorScreenPos();
        ui.Heading(title);
        var end = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(start + new Vector2(ui.Remaining() - ui.ChipWidth(chip), 3 * S));
        ui.Chip(chip, colour);
        ImGui.SetCursorScreenPos(end);
        Gap(2);
    }

    private static void QuestRow(Panel ui, QuestLine q)
    {
        var start = ImGui.GetCursorScreenPos();
        ui.Strong(ui.L(q.En, q.De), q.Done ? ui.Muted : ui.Ink);
        var end = ImGui.GetCursorScreenPos();
        var chip = q.Done ? ui.L("Done", "Erledigt") : ui.L("To do", "Offen");
        ImGui.SetCursorScreenPos(start + new Vector2(ui.Remaining() - ui.ChipWidth(chip), 0));
        ui.Chip(chip, q.Done ? ui.Accent : ui.Muted);
        ImGui.SetCursorScreenPos(end + new Vector2(0, 2 * S));
    }

    /// <summary>Provenance's quest run, when this plugin started it, or why it didn't start.</summary>
    private static void RunLine(Panel ui, SaucerState s)
    {
        string Detail(string fallback) => s.Run.Detail.Length > 0 ? ": " + s.Run.Detail : fallback;
        if (s.Refused)
            Text(ui.L("Provenance is busy with something else. Try again once it has finished.",
                "Provenance ist gerade mit etwas anderem beschäftigt. Versuche es danach noch einmal."), ui.Warning);
        else if (!s.Ours) return;
        else if (s.Run.Kind == RunKind.Running)
            Text(ui.L("Provenance is playing the quests", "Provenance spielt die Quests") + Detail("."), ui.Accent);
        else if (s.Run.Kind == RunKind.Waiting)
            Text(ui.L("Provenance needs you", "Provenance braucht dich") + Detail("."), ui.Warning);
        else if (s.Run.Kind == RunKind.Failed)
            Text(ui.L("Provenance stopped", "Provenance hat aufgehört") + Detail("."), ui.Warning);
        else if (s.Run.Kind == RunKind.Done)
            Text(ui.L("Provenance finished the quests.", "Provenance hat die Quests abgeschlossen."), ui.Accent);
        else return;
        Gap(2);
    }

    private static void QueueLine(Panel ui, SaucerState s)
    {
        var name = s.Registering is { } e ? Name(ui, e) : "";
        var (text, colour) = s.Queue switch
        {
            QueueStep.Opening or QueueStep.Selecting or QueueStep.Joining or QueueStep.Confirming =>
                (ui.L("Registering in the Duty Finder…", "Anmeldung in der Inhaltssuche …"), ui.Muted),
            QueueStep.Queued when s.InQueue => (ui.L($"In the queue for {name}.", $"In der Warteschlange für {name}."), ui.Accent),
            QueueStep.Failed => (Problem(ui, s.Problem), ui.Warning),
            _ => ("", ui.Muted),
        };
        if (text.Length == 0) return;
        Text(text, colour);
        Gap(4);
    }

    private static string Problem(Panel ui, QueueProblem problem) => problem switch
    {
        QueueProblem.Queued => ui.L("You're already in a queue or a duty.", "Du bist schon in einer Warteschlange oder einem Inhalt."),
        QueueProblem.GameBusy => ui.L("The game was busy. Try again in a moment.", "Das Spiel war beschäftigt. Versuche es gleich noch einmal."),
        QueueProblem.NoWindow => ui.L("The Duty Finder didn't open. Open it yourself and register there.",
            "Die Inhaltssuche hat sich nicht geöffnet. Öffne sie selbst und melde dich dort an."),
        QueueProblem.OtherEntries => ui.L("Other entries are ticked in the Duty Finder. Untick them, or register there yourself.",
            "In der Inhaltssuche sind andere Einträge markiert. Entferne sie oder melde dich dort selbst an."),
        QueueProblem.NotSelected => ui.L("The entry wasn't selected in the Duty Finder. Choose it there and register yourself.",
            "Der Eintrag wurde in der Inhaltssuche nicht ausgewählt. Wähle ihn dort und melde dich selbst an."),
        QueueProblem.JoinUnavailable => ui.L("The Duty Finder doesn't let you join this entry right now. Its window says why.",
            "Die Inhaltssuche lässt dich gerade nicht teilnehmen. Ihr Fenster zeigt den Grund."),
        _ => ui.L("The game didn't confirm the queue. Check the Duty Finder.", "Das Spiel hat die Anmeldung nicht bestätigt. Sieh in der Inhaltssuche nach."),
    };
}
