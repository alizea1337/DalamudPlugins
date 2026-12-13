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
    /// The achievement list every page uses: a header ("Achievements", "2 of 4 done" at the right, or under it when the
    /// card is narrow), then one list row per achievement with its icon, name, requirement and reward. "Not yet" carries
    /// a chip in the text colour; done rows read quieter (muted name, dimmed icon, a muted "Done" chip). While the states
    /// are unknown the rows have no chip and one line under the header says why: Provenance is asking the game quietly,
    /// or the game hasn't sent them (with a link that opens the game's Achievements window), or the game was busy, or a
    /// game update broke reading them. Without <paramref name="heading"/> the caller drew its own header.
    /// </summary>
    public static void AchievementList(IReadOnlyList<AchievementEntry> entries, string? heading = null, string id = "ach")
    {
        if (entries.Count == 0) return;
        var s = S;
        var width = RemainingWidth();
        var tally = AchievementLoad.Tally(entries.Select(e => e.Done).ToArray());
        var count = tally is { Total: > 1 } t ? L($"{t.Done} of {t.Total} done") : null;
        var hint = entries.Any(e => e.Done == null) ? AchievementWatch.Waiting() : AchievementHint.None;

        if (heading != null)
        {
            var head = ImGui.GetCursorScreenPos();
            float headW, lineH;
            using (F.Strong.Push())
            {
                headW = ImGui.CalcTextSize(heading).X;
                lineH = ImGui.GetTextLineHeight();
                Text(heading);
            }
            if (count != null)
            {
                float cw;
                using (F.Small.Push()) cw = ImGui.CalcTextSize(count).X;
                if (headW + 12 * s + cw <= width)
                {
                    var after = ImGui.GetCursorScreenPos();
                    using (F.Small.Push())
                        ImGui.GetWindowDrawList().AddText(new Vector2(head.X + width - cw, head.Y + (lineH - ImGui.GetTextLineHeight()) / 2),
                            Palette.U32(Palette.TextMuted), count);
                    ImGui.SetCursorScreenPos(after);
                }
                else
                    using (F.Small.Push()) Muted(count);
            }
        }
        else if (count != null)
            using (F.Small.Push()) Muted(count);

        switch (hint)
        {
            case AchievementHint.Checking:
                Wrapped(L("Checking which of these you have…"), Palette.TextMuted);
                break;
            case AchievementHint.NotSent:
            case AchievementHint.Busy:
                Wrapped(hint == AchievementHint.Busy ? L("The game was busy: try again when it's free.") : L("The game hasn't sent which of these you have yet."),
                    Palette.TextMuted);
                if (LinkButton(L("Open the Achievements window"), Palette.Accent, FontAwesomeIcon.ExternalLinkAlt, id: $"##{id}open"))
                    AchievementWatch.Open();
                break;
            case AchievementHint.Unreadable:
                Wrapped(L("Provenance can't read your achievements since the last game update."), Palette.TextMuted);
                break;
        }
        ImGui.Dummy(new Vector2(0, 2 * s));

        foreach (var e in entries)
        {
            RowChip? chip = e.Done switch
            {
                true => new RowChip(L("Done"), Palette.TextMuted, FontAwesomeIcon.Check),
                false => new RowChip(L("Not yet"), Palette.Text),
                null => null,
            };
            var reward = e.Title.Length > 0 ? L($"Title: {e.Title}") : e.Item.Length > 0 ? L($"Reward: {e.Item}") : "";
            var detail = e.Requirement.Length == 0 ? reward : reward.Length == 0 ? e.Requirement : $"{e.Requirement.TrimEnd('.')} · {reward}";
            var done = e.Done == true;
            var lead = e.Icon != 0 ? RowLead.Item(e.Icon) with { Dim = done } : RowLead.Of(FontAwesomeIcon.Trophy);
            var chipW = chip is { } c ? ChipWidth(c.Text, c.Icon) : 0;
            var at = ListRow(lead, e.Name, detail.Length > 0 ? detail : null, actions: chipW, done: done, width: width);
            if (chip is { } shown)
                AtRowEnd(at, () =>
                {
                    ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() + new Vector2(0, 5 * s));
                    Chip(shown.Text, shown.Color, shown.Icon);
                });
        }
    }
}
