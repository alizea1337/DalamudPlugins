using System.Globalization;

namespace TableUI.Logic;

internal static class IconFile
{
    public static int Number(string path)
    {
        var file = Path.GetFileName(path.AsSpan());
        return file.Length >= 10 && file[6..] is ".tex" or "_hr1.tex" &&
            int.TryParse(file[..6], NumberStyles.None, CultureInfo.InvariantCulture, out int id) ? id : 0;
    }
}
