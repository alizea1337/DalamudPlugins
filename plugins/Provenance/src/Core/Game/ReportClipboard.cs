using System;
using System.IO;
using System.Runtime.InteropServices;
using Provenance.Core.Logic.Diagnostics;

namespace Provenance.Core.Game;

/// <summary>
/// The bug report copied as a file: written under its own name in the logs folder and put on the clipboard as a file
/// (what Explorer's Copy does), so Ctrl+V in Discord attaches it as that file instead of a "message.txt" that a second
/// paste asks to replace. Windows only; anywhere else, or when the clipboard is busy, the caller copies the text.
/// </summary>
internal static class ReportClipboard
{
    private const uint CfHdrop = 15;
    private const uint GmemMoveableZeroInit = 0x0002 | 0x0040;

    /// <summary>The file written and copied, or null when it couldn't be (the caller falls back to the text).</summary>
    public static string? Copy(string packed)
    {
        try
        {
            var dir = Path.Combine(Services.PluginInterface.ConfigDirectory.FullName, "logs");
            Directory.CreateDirectory(dir);
            // Older report files go: one per copy would pile up.
            foreach (var old in Directory.GetFiles(dir, "Provenance-bugreport-*.txt"))
                if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-3)) File.Delete(old);
            var file = Path.Combine(dir, ReportFile.Name(CoreContext.Version, DateTime.Now));
            File.WriteAllText(file, packed);
            return PutFileOnClipboard(file) ? file : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private static bool PutFileOnClipboard(string file)
    {
        var bytes = ReportFile.DropFiles(file);
        var memory = GlobalAlloc(GmemMoveableZeroInit, (UIntPtr)bytes.Length);
        if (memory == IntPtr.Zero) return false;
        var locked = GlobalLock(memory);
        if (locked == IntPtr.Zero) { GlobalFree(memory); return false; }
        Marshal.Copy(bytes, 0, locked, bytes.Length);
        GlobalUnlock(memory);
        // The clipboard can be held by another program for a moment.
        for (var tries = 0; tries < 5; tries++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                EmptyClipboard();
                // On success the clipboard owns the memory; on failure it is ours to free.
                var done = SetClipboardData(CfHdrop, memory) != IntPtr.Zero;
                CloseClipboard();
                if (!done) GlobalFree(memory);
                return done;
            }
            System.Threading.Thread.Sleep(20);
        }
        GlobalFree(memory);
        return false;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetClipboardData(uint format, IntPtr memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalFree(IntPtr memory);
}
