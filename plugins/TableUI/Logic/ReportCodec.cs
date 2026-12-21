using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace TableUI.Logic;

/// <summary>
/// The bug report as players copy it: a readable first line, then the whole plain report compressed (Brotli) and
/// written as base64 after the plugin's tag ("TEN1:", "GAM1:"). Not encrypted: the report never names anyone anyway.
/// </summary>
/// <remarks>
/// The packed bytes: the plain report's length in bytes (4, big-endian), the first 4 bytes of its SHA-256, then the
/// Brotli stream. The two checks tell a cut-off or changed paste from a whole one (Brotli alone can unpack the start
/// of a cut-off stream without complaint). Ported from Provenance's PRV1 codec.
/// </remarks>
internal static class ReportCodec
{
    /// <summary>The largest plain report unpacked: a pasted block can claim anything, a real report is well under a megabyte.</summary>
    private const int MaxPlainBytes = 16 * 1024 * 1024;

    /// <param name="title">The plugin and its version, as the readable line starts: "Tenpai 0.1.0.0".</param>
    public static string Encode(string plain, string tag, string title)
    {
        var bytes = Encoding.UTF8.GetBytes(plain);
        using var output = new MemoryStream();
        output.Write([(byte)(bytes.Length >> 24), (byte)(bytes.Length >> 16), (byte)(bytes.Length >> 8), (byte)bytes.Length]);
        output.Write(SHA256.HashData(bytes).AsSpan(0, 4));
        using (var brotli = new BrotliStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
            brotli.Write(bytes, 0, bytes.Length);
        return $"{title} bug report (compressed). Paste all of it into your report.\n{tag}{Convert.ToBase64String(output.ToArray())}";
    }

    /// <summary>
    /// The plain report from a paste, wherever the block sits, also when it was broken over several lines; whatever
    /// follows it is left out. Throws <see cref="FormatException"/> with a plain reason when it can't be read whole.
    /// </summary>
    public static string Decode(string pasted, string tag)
    {
        var at = pasted.IndexOf(tag, StringComparison.Ordinal);
        if (at < 0) throw new FormatException($"There's no compressed bug report in it (it starts with {tag}).");
        // The block's lines: up to a blank line, or a line with anything besides base64 letters.
        var lines = new List<string>();
        foreach (var raw in pasted[(at + tag.Length)..].Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || !line.All(IsBase64)) break;
            lines.Add(line);
        }
        // A message line right after the block can look like base64 too ("thanks"): longest first, then shorter.
        for (var n = lines.Count; n > 0; n--)
            if (TryUnpack(string.Concat(lines.Take(n)), out var plain)) return plain;
        throw new FormatException("The compressed report is cut off or changed: copy it again and paste all of it.");
    }

    private static bool TryUnpack(string base64, out string plain)
    {
        plain = "";
        try
        {
            var packed = Convert.FromBase64String(base64);
            if (packed.Length < 8) return false;
            var length = (packed[0] << 24) | (packed[1] << 16) | (packed[2] << 8) | packed[3];
            if (length < 0 || length > MaxPlainBytes) return false;
            using var input = new BrotliStream(new MemoryStream(packed, 8, packed.Length - 8), CompressionMode.Decompress);
            // Never more than the header promised (one byte over tells a longer stream).
            var bytes = new byte[length + 1];
            var read = 0;
            while (read < bytes.Length && input.Read(bytes, read, bytes.Length - read) is var n and > 0) read += n;
            if (read != length) return false;
            Array.Resize(ref bytes, length);
            if (!SHA256.HashData(bytes).AsSpan(0, 4).SequenceEqual(packed.AsSpan(4, 4))) return false;
            plain = Encoding.UTF8.GetString(bytes);
            return true;
        }
        catch (Exception e) when (e is FormatException or InvalidDataException or IOException)
        {
            return false;
        }
    }

    private static bool IsBase64(char c) => char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=';
}
