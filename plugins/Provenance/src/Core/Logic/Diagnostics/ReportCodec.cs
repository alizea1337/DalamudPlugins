using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Provenance.Core.Logic.Diagnostics;

/// <summary>
/// The bug report as players copy it: a readable first line, then the whole plain report compressed (Brotli) and
/// written as text (base64) after a "PRV1:" tag. About seven times shorter than the plain text, and nothing is left
/// out. It isn't encrypted: anyone with the decoder can read it, and the report never names the player anyway.
/// </summary>
/// <remarks>
/// The packed bytes: the plain report's length in bytes (4, big-endian), the first 4 bytes of its SHA-256, then the
/// Brotli stream. The two checks tell a cut-off or changed paste from a whole one (Brotli alone can unpack the start
/// of a cut-off stream without complaint).
/// </remarks>
public static class ReportCodec
{
    /// <summary>Marks where the compressed report starts; a later format gets a new tag.</summary>
    public const string Tag = "PRV1:";

    public static string Encode(string plain, string version)
    {
        var bytes = Encoding.UTF8.GetBytes(plain);
        using var output = new MemoryStream();
        output.Write(BigEndian(bytes.Length));
        output.Write(SHA256.HashData(bytes).AsSpan(0, 4));
        using (var brotli = new BrotliStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
            brotli.Write(bytes, 0, bytes.Length);
        return $"Provenance {version} bug report (compressed). Paste all of it into your report.\n{Tag}{Convert.ToBase64String(output.ToArray())}";
    }

    /// <summary>
    /// The plain report from a pasted one, wherever it sits (a Discord message, an issue): the block after the tag,
    /// also when it was broken over several lines; whatever follows it is left out. Throws
    /// <see cref="FormatException"/> with a plain reason when it can't be read whole.
    /// </summary>
    public static string Decode(string pasted) => Decode(pasted, MaxPlainBytes);

    /// <summary>The largest plain report unpacked (a pasted block can say anything; a real report is a few megabytes).</summary>
    internal const int MaxPlainBytes = 64 * 1024 * 1024;

    internal static string Decode(string pasted, int maxBytes)
    {
        var at = pasted.IndexOf(Tag, StringComparison.Ordinal);
        if (at < 0) throw new FormatException("There's no compressed Provenance bug report in it (it starts with " + Tag + ").");

        // The block's lines: up to a blank line, or a line with anything besides base64 letters.
        var lines = new List<string>();
        foreach (var raw in pasted[(at + Tag.Length)..].Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || !line.All(IsBase64)) break;
            lines.Add(line);
        }
        // A message line right after the block can look like base64 too ("thanks"): longest first, then shorter.
        for (var n = lines.Count; n > 0; n--)
            if (TryUnpack(string.Concat(lines.Take(n)), maxBytes, out var plain)) return plain;
        throw new FormatException("The compressed report is cut off or changed: copy it again and paste all of it.");
    }

    private static bool TryUnpack(string base64, int maxBytes, out string plain)
    {
        plain = "";
        try
        {
            var packed = Convert.FromBase64String(base64);
            if (packed.Length < 8) return false;
            var length = (packed[0] << 24) | (packed[1] << 16) | (packed[2] << 8) | packed[3];
            if (length < 0 || length > maxBytes) return false;
            using var input = new BrotliStream(new MemoryStream(packed, 8, packed.Length - 8), CompressionMode.Decompress);
            // Never more than the header promised (one byte over tells a longer stream): a crafted paste can't blow up.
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

    private static byte[] BigEndian(int value) => new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value };
}
