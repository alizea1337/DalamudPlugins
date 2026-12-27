using System.Numerics;
using Dalamud.Bindings.ImGui;
using Lumina;
using Lumina.Data;
using Lumina.Data.Files;
using MitReminder.Logic;
using SheetAction = Lumina.Excel.Sheets.Action;

namespace MitReminder.Preview;

internal sealed unsafe partial class Renderer
{
    // Tests use distinct texture handles even without the optional local game data.
    private const int IconBase = 100000;
    private static readonly Dictionary<uint, Atlas> Icons = LoadIcons();
    private static readonly Atlas Sample = new(2, 2, [62, 185, 147, 255, 119, 152, 233, 255,
        119, 152, 233, 255, 62, 185, 147, 255]);

    public ImTextureID? Icon(uint action)
    {
        int id = IconBase + (int)action;
        atlases[id] = Icons.GetValueOrDefault(action, Sample);
        return new ImTextureID(id);
    }

    public static bool HasIcon(string name, int count = 1)
    {
        long id = IconBase + Actions.All.Single(a => a.Name == name).Id;
        var draw = ImGui.GetDrawData();
        for (int j = 0; j < draw.CmdListsCount; j++)
        {
            var commands = new ImDrawListPtr(draw.CmdLists[j]).CmdBuffer;
            for (int i = 0; i < commands.Size; i++)
                if (commands[i].ElemCount != 0 && (long)commands[i].TextureId.Handle == id && --count == 0)
                    return true;
        }
        return false;
    }

    public static Vector2 IconPosition(string name)
    {
        long id = IconBase + Actions.All.Single(a => a.Name == name).Id;
        var draw = ImGui.GetDrawData();
        for (int j = 0; j < draw.CmdListsCount; j++)
        {
            var list = new ImDrawListPtr(draw.CmdLists[j]);
            for (int i = 0; i < list.CmdBuffer.Size; i++)
            {
                var cmd = list.CmdBuffer[i];
                if (cmd.ElemCount != 0 && (long)cmd.TextureId.Handle == id)
                    return list.VtxBuffer[(int)cmd.VtxOffset + list.IdxBuffer[(int)cmd.IdxOffset]].Pos;
            }
        }
        throw new InvalidOperationException($"Missing icon for {name}.");
    }

    private static Dictionary<uint, Atlas> LoadIcons()
    {
        var path = Environment.GetEnvironmentVariable("MITREMINDER_PREVIEW_SQPACK");
        if (string.IsNullOrWhiteSpace(path))
            return [];
        using var data = new GameData(path);
        var sheet = data.GetExcelSheet<SheetAction>(Language.English)
            ?? throw new InvalidDataException("Action sheet missing.");
        var icons = new Dictionary<uint, Atlas>();
        foreach (var skill in Actions.All)
        {
            var row = sheet.GetRow(skill.Id);
            if (row.Icon == 0 || !string.Equals(row.Name.ExtractText(), skill.Name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Check action {skill.Id} ({skill.Name}) against {row.Name.ExtractText()}.");
            var stem = $"ui/icon/{row.Icon / 1000 * 1000:000000}/{row.Icon:000000}";
            var tex = data.GetFile<TexFile>(stem + "_hr1.tex") ?? data.GetFile<TexFile>(stem + ".tex")
                ?? throw new InvalidDataException($"No icon for {skill.Name}.");
            byte[] pixels = tex.ImageData.ToArray();
            if (pixels.Length == 0 || pixels.Length != 4 * tex.Header.Width * tex.Header.Height)
                throw new InvalidDataException($"Unexpected icon size for {skill.Name}.");
            for (int i = 0; i < pixels.Length; i += 4)
                (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
            icons.Add(skill.Id, new Atlas(tex.Header.Width, tex.Header.Height, pixels));
        }
        Console.WriteLine($"Verified {icons.Count} action icons against the installed client.");
        return icons;
    }
}
