using System;
using System.Text;

namespace Provenance.Core.Logic.Diagnostics;

/// <summary>
/// The bug report as a file on the clipboard: pasted into Discord it attaches under its own name, not as a "message.txt"
/// that a second paste asks to replace.
/// </summary>
public static class ReportFile
{
    /// <summary>A name no other report shares: the version and the second it was made.</summary>
    public static string Name(string version, DateTime local) => $"Provenance-bugreport-{version}-{local:yyyyMMdd-HHmmss}.txt";

    /// <summary>
    /// The clipboard's file list (CF_HDROP): a 20-byte DROPFILES header (names start at 20, UTF-16 names), then the path
    /// and an extra NUL ending the list.
    /// </summary>
    public static byte[] DropFiles(string path)
    {
        var names = Encoding.Unicode.GetBytes(path + "\0\0");
        var bytes = new byte[20 + names.Length];
        BitConverter.GetBytes(20).CopyTo(bytes, 0);
        BitConverter.GetBytes(1).CopyTo(bytes, 16);
        names.CopyTo(bytes, 20);
        return bytes;
    }
}
