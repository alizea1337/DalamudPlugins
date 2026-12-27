using System.Numerics;
using Dalamud.Bindings.ImGui;
using MitReminder.Logic;
using static MitReminder.UI.Kit;

namespace MitReminder.UI;

internal sealed partial class Window
{
    private string? roleFight;

    private void AskRole()
    {
        if (raid.Visit.Fight is not { } fight)
            return;
        roleFight = fight.Code;
        roleProfileId = raid.ProfileId ?? DefaultProfile(fight.Code)?.Id;
        roleSlot = raid.Visit.Slot ?? profiles.Last(fight.Code)?.Slot ?? "M1";
        fake = IsRanged() || (profiles.Last(fight.Code)?.FakeMelee ?? false);
        showRole = true;
        overlay.Stop();
    }

    private bool IsRanged() => Actions.IsRanged(raid.Job);

    private void RememberChoice()
    {
        if (raid.Visit is { Fight: { } fight, Slot: { } slot } && raid.ProfileId is { } id && !profiles.ReadOnly)
            Try(() => profiles.Remember(fight.Code, id, slot, raid.Visit.FakeMelee));
    }

    private void DrawRole()
    {
        if (raid.Visit.Fight is not { } fight)
            return;
        // A save in the editor replaces the record while this picker can stay open.
        // Keep only the choice between frames and use the exact revision shown for confirmation.
        var roleProfile = profiles.For(fight.Code).FirstOrDefault(p => p.Id == roleProfileId);
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.WorkPos + viewport.WorkSize * 0.5f, ImGuiCond.Appearing, new Vector2(0.5f));
        ImGui.SetNextWindowSizeConstraints(new Vector2(Math.Min(viewport.WorkSize.X, 478 * S), 0),
            Vector2.Min(viewport.WorkSize, new Vector2(478 * S, 620 * S)));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Colour(Surface));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(20, 17) * S);
        bool draw = ImGui.Begin("Choose your position###MitReminderRole", ImGuiWindowFlags.NoTitleBar |
            ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings);
        try
        {
            if (!draw)
                return;
            Brand();
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            Label($"{fight.Code}    {raid.Job} · Lv. {raid.Level}", Accent);
            ImGui.Spacing();
            Title(L("Choose your position", "Position wählen"));
            Label(L("Confirm once per visit. Your position stays selected after a wipe.", "Einmal bestätigen. Deine Position bleibt nach einem Wipe erhalten."), Muted, true);
            ImGui.Spacing();
            Label(L("Group profile", "Gruppenprofil"), Muted);
            if (roleProfile != null)
            {
                ImGui.SetNextItemWidth(-1);
                if (ImGui.BeginCombo("##roleprofile", roleProfile.Plan.Profile))
                {
                    foreach (var item in profiles.For(fight.Code))
                    {
                        ImGui.PushID(item.Id.ToString());
                        if (ImGui.Selectable(item.Plan.Profile.Replace("##", "# #"), roleProfile.Id == item.Id))
                        {
                            roleProfileId = item.Id;
                            roleProfile = item;
                        }
                        ImGui.PopID();
                    }
                    ImGui.EndCombo();
                }
            }
            else
                Label(L("No saved profile yet. Create one or import your group's plan.", "Kein Profil gespeichert. Erstelle eins oder importiere den Plan deiner Gruppe."), Warning, true);

            ImGui.Spacing();
            float w = (Space - 24 * S) / 4f;
            for (int i = 0; i < Visit.Slots.Length; i++)
            {
                if (i % 4 != 0)
                    ImGui.SameLine();
                string slot = Visit.Slots[i];
                var job = roleProfile?.Plan.Jobs?.GetValueOrDefault(slot) ?? Dash;
                ImGui.PushStyleColor(ImGuiCol.Text, Colour(slot == roleSlot ? Accent : Role(slot)));
                ImGui.PushStyleColor(ImGuiCol.Button, Colour(slot == roleSlot ? Selected : Raised));
                ImGui.PushStyleColor(ImGuiCol.Border, Colour(slot == roleSlot ? Accent : Edge));
                if (Button(slot + "\n" + job, width: w))
                {
                    roleSlot = slot;
                    fake = IsRanged();
                }
                ImGui.PopStyleColor(3);
            }

            if (roleSlot is "M1" or "M2")
            {
                ImGui.BeginDisabled(IsRanged());
                ImGui.Checkbox("Fake Melee", ref fake);
                ImGui.EndDisabled();
                ImGui.SameLine();
                Label(L("Ranged job in a melee position", "Fernkämpfer auf einem Nahkampfplatz"), Muted);
            }

            if (roleProfile != null)
            {
                var job = roleProfile.Plan.Jobs?.GetValueOrDefault(roleSlot);
                if (job != null && job != raid.Job)
                    Label(German ? $"Für {roleSlot} ist {job} geplant. Du siehst nur Aktionen für {raid.Job}." :
                        $"The plan lists {job} on {roleSlot}. Only actions available to {raid.Job} can show.", Warning, true);
                else
                    Label($"{roleSlot} · {raid.Job}" + L("   This choice only affects your reminders.", "   Deine Wahl gilt nur für dich."), Accent, true);
            }
            ImGui.Separator();
            if (Button(L("Skip · keep off", "Überspringen")) || (ImGui.IsWindowFocused() && ImGui.IsKeyPressed(ImGuiKey.Escape)))
            {
                showRole = false;
                raid.Skip();
            }
            ImGui.SameLine();
            if (roleProfile != null)
            {
                if (Button(L("Confirm ", "Bestätigen · ") + roleSlot, true, Space))
                {
                    raid.Confirm(roleProfile, roleSlot, fake, display.LeadMs);
                    showRole = false;
                    if (combat)
                        stashChoice = true;
                    else
                        RememberChoice();
                    if (!editor.Dirty && !Unapplied && discard == null)
                        Load(fight.Code, roleProfile);
                }
            }
            else if (Button(L("Create or import", "Erstellen oder importieren"), true, Space))
            {
                raid.Skip();
                showRole = false;
                Open = true;
                Switch(() =>
                {
                    Load(fight.Code, null);
                    ShowGroup();
                });
            }
        }
        finally
        {
            ImGui.End();
            ImGui.PopStyleVar();
            ImGui.PopStyleColor();
        }
    }
}
