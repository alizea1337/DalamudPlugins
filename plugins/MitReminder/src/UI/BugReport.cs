using System.Numerics;
using Dalamud.Bindings.ImGui;
using static MitReminder.UI.Kit;

namespace MitReminder.UI;

internal sealed partial class Window
{
    private long copyFeedbackUntil;
    private bool copied;
    private string? CopyFeedback => Environment.TickCount64 >= copyFeedbackUntil ? null :
        copied ? "Bug report copied. Paste with Ctrl+V." : "Could not verify the clipboard. Click the bug to try again.";

    private static bool CopyText(string text)
    {
        ImGui.SetClipboardText(text);
        return ImGui.GetClipboardText()?.ReplaceLineEndings() == text;
    }

    private void BugReportButton()
    {
        if (Button("##copyBugReport", width: 31 * S))
        {
            // A busy clipboard must never stop reminders or close the editor.
            try { copied = copyReport(raid.Log.Report()); }
            catch (Exception) { copied = false; }
            copyFeedbackUntil = Environment.TickCount64 + 3000;
        }
        var centre = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * .5f;
        var dl = ImGui.GetWindowDrawList();
        Vector2 At(float x, float y) => centre + new Vector2(x, y) * S;
        var feedback = CopyFeedback;
        if (copied && feedback != null)
        {
            dl.AddLine(At(-7, 0), At(-2, 5), U(Accent), 2.4f * S);
            dl.AddLine(At(-2, 5), At(7, -5), U(Accent), 2.4f * S);
        }
        else
        {
            uint colour = U(feedback != null ? Danger : Accent);
            for (int side = -1; side <= 1; side += 2)
            {
                dl.AddLine(At(side, -5), At(4 * side, -9), colour, 1.5f * S);
                dl.AddLine(At(4 * side, -1), At(8 * side, -5), colour, 1.7f * S);
                dl.AddLine(At(4 * side, 2), At(9 * side, 2), colour, 1.7f * S);
                dl.AddLine(At(3 * side, 4), At(7 * side, 8), colour, 1.7f * S);
            }
            dl.AddCircleFilled(At(0, -4), 3.4f * S, colour);
            dl.AddRectFilled(At(-5, -2), At(5, 8), colour, 4 * S);
            dl.AddLine(At(-5, -2), At(5, -2), U(Raised), 1.5f * S);
            dl.AddLine(At(0, 1), At(0, 8), U(Raised), 1.5f * S);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        Hint(feedback ?? "Copy bug report\nIncludes your duty, job, role, timings and recent reminders. No names or chat. Nothing is sent.",
            onFocus: true);
    }
}
