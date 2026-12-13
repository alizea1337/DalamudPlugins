using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Game;
using Provenance.Core.Logic.Character;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI;

/// <summary>
/// One achievement in a list: its name, what earns it ("Friendly", "the intersocietal quests"), the title or item it
/// awards, whether the character has it (null: the game hasn't sent it yet), and its game icon (0: a trophy glyph).
/// </summary>
internal readonly record struct AchievementEntry(string Name, string Requirement, bool? Done, uint Icon = 0, string Title = "", string Item = "");

internal static partial class Ui
{
    /// <summary>
    /// The achievement list every page uses: a header ("Achievements", "2 of 4 done" at the right), then one list row per
    /// achievement with its icon, name, requirement and reward, and a Done / Not yet / Unknown chip at the end. Done rows
    /// read quieter. While the states are unknown the game is asked for them quietly; if that doesn't bring them, one
    /// hint under the header offers to open the game's Achievements window. Without <paramref name="heading"/> the
    /// caller drew its own header and the count stands on its own line.
    /// </summary>
    public static void AchievementList(IReadOnlyList<AchievementEntry> entries, string? heading = null, string id = "ach")
    {
        if (entries.Count == 0) return;
        var s = S;
        var width = RemainingWidth();
        var tally = AchievementLoad.Tally(entries.Select(e => e.Done).ToArray());
        var count = tally is { Total: > 1 } t ? L($"{t.Done} of {t.Total} done") : null;
        var hint = tally == null && entries.Any(e => e.Done == null) && AchievementWatch.Waiting();

        if (heading != null)
        {
            var head = ImGui.GetCursorScreenPos();
            using (F.Strong.Push()) Text(heading);
            if (count != null)
            {
                var after = ImGui.GetCursorScreenPos();
                float lineH, cw;
                using (F.Strong.Push()) lineH = ImGui.GetTextLineHeight();
                using (F.Small.Push())
                {
                    cw = ImGui.CalcTextSize(count).X;
                    ImGui.GetWindowDrawList().AddText(new Vector2(head.X + width - cw, head.Y + (lineH - ImGui.GetTextLineHeight()) / 2),
                        Palette.U32(Palette.TextMuted), count);
                }
                ImGui.SetCursorScreenPos(after);
            }
        }
        else if (count != null)
            using (F.Small.Push()) Muted(count);

        if (hint)
        {
            Wrapped(L("The game hasn't sent which of these you have yet."), Palette.TextMuted);
            if (LinkButton(L("Open the Achievements window"), Palette.Accent, FontAwesomeIcon.ExternalLinkAlt, id: $"##{id}open"))
                AchievementWatch.Open();
        }
        ImGui.Dummy(new Vector2(0, 2 * s));

        foreach (var e in entries)
        {
            var chip = e.Done switch
            {
                true => new RowChip(L("Done"), Palette.Good, FontAwesomeIcon.Check),
                false => new RowChip(L("Not yet"), Palette.TextMuted),
                null => new RowChip(hint ? L("Unknown") : L("Checking…"), Palette.TextMuted),
            };
            var reward = e.Title.Length > 0 ? L($"Title: {e.Title}") : e.Item.Length > 0 ? L($"Reward: {e.Item}") : "";
            var detail = e.Requirement.Length == 0 ? reward : reward.Length == 0 ? e.Requirement : $"{e.Requirement.TrimEnd('.')} · {reward}";
            var lead = e.Icon != 0 ? RowLead.Item(e.Icon) : RowLead.Of(FontAwesomeIcon.Trophy);
            var chipW = ChipWidth(chip.Text, chip.Icon);
            var at = ListRow(lead, e.Name, detail.Length > 0 ? detail : null, actions: chipW, done: e.Done == true, width: width);
            AtRowEnd(at, () =>
            {
                ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() + new Vector2(0, 5 * s));
                Chip(chip.Text, chip.Color, chip.Icon);
            });
        }
    }
}
