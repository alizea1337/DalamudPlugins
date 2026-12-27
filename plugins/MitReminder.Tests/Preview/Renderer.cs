using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;

namespace MitReminder.Preview;

// Offscreen rasterisation of the native ImGui draw lists. This tool never connects to the game.
internal sealed unsafe partial class Renderer : IDisposable
{
    private sealed record Atlas(int Width, int Height, byte[] Pixels);
    private readonly Dictionary<long, Atlas> atlases = [];

    public Renderer(int width, int height, float scale)
    {
        ImGui.CreateContext();
        var io = ImGui.GetIO();
        io.IniFilename = null;
        io.DeltaTime = 1f / 60;
        io.DisplaySize = new Vector2(width, height);
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf");
        io.Fonts.AddFontFromFileTTF(path, 17 * scale);
        io.Fonts.Build();
        for (int i = 0; i < io.Fonts.Textures.Size; i++)
        {
            byte* pixels;
            int w, h;
            io.Fonts.GetTexDataAsRGBA32(i, &pixels, &w, &h);
            io.Fonts.SetTexID(i, new ImTextureID(i + 1));
            atlases[i + 1] = new Atlas(w, h, new Span<byte>(pixels, w * h * 4).ToArray());
        }
    }

    public static bool HasColour(int rgb, float left, float right, float top = 0, float bottom = float.MaxValue)
    {
        uint colour = ImGui.ColorConvertFloat4ToU32(UI.Kit.Colour(rgb));
        var draw = ImGui.GetDrawData();
        for (int j = 0; j < draw.CmdListsCount; j++)
        {
            var vertices = new ImDrawListPtr(draw.CmdLists[j]).VtxBuffer;
            for (int i = 0; i < vertices.Size; i++)
                if (vertices[i].Col == colour && vertices[i].Pos.X >= left && vertices[i].Pos.X <= right &&
                    vertices[i].Pos.Y >= top && vertices[i].Pos.Y <= bottom)
                    return true;
        }
        return false;
    }

    public void Save(string path)
    {
        var draw = ImGui.GetDrawData();
        int width = (int)draw.DisplaySize.X, height = (int)draw.DisplaySize.Y;
        var frame = new byte[width * height * 4];
        for (int j = 0; j < draw.CmdListsCount; j++)
        {
            var list = new ImDrawListPtr(draw.CmdLists[j]);
            for (int n = 0; n < list.CmdBuffer.Size; n++)
            {
                var cmd = list.CmdBuffer[n];
                if (cmd.ElemCount == 0)
                    continue;
                var atlas = atlases[(long)cmd.TextureId.Handle];
                var clip = cmd.ClipRect;
                ImDrawVert V(int index) => list.VtxBuffer[(int)cmd.VtxOffset + list.IdxBuffer[(int)cmd.IdxOffset + index]];
                for (int f = 0; f < cmd.ElemCount; f += 3)
                {
                    var a = V(f);
                    var b = V(f + 1);
                    var c = V(f + 2);
                    var low = Vector2.Max(new(clip.X, clip.Y), Vector2.Min(a.Pos, Vector2.Min(b.Pos, c.Pos)));
                    var high = Vector2.Min(new(clip.Z, clip.W), Vector2.Max(a.Pos, Vector2.Max(b.Pos, c.Pos)));
                    var e = b.Pos - a.Pos;
                    var d = c.Pos - a.Pos;
                    float area = Cross(e, d);
                    if (Math.Abs(area) < 0.0001f)
                        continue;
                    for (int y = Math.Max(0, (int)low.Y); y < Math.Min((int)Math.Ceiling(high.Y), height); y++)
                    for (int x = Math.Max(0, (int)low.X); x < Math.Min((int)Math.Ceiling(high.X), width); x++)
                    {
                        var p = new Vector2(x + .5f, y + .5f) - a.Pos;
                        float u = Cross(p, d) / area, v = Cross(e, p) / area, r = 1 - u - v;
                        if (u < -.00001f || v < -.00001f || r < -.00001f)
                            continue;
                        var uv = a.Uv * r + b.Uv * u + c.Uv * v;
                        int texel = 4 * (Math.Clamp((int)(uv.X * atlas.Width), 0, atlas.Width - 1) +
                            Math.Clamp((int)(uv.Y * atlas.Height), 0, atlas.Height - 1) * atlas.Width);
                        float Channel(int k) => (((a.Col >> k) & 255) * r + ((b.Col >> k) & 255) * u + ((c.Col >> k) & 255) * v) / 255f;
                        float alpha = atlas.Pixels[texel + 3] * Channel(24) / 255f;
                        int dst = 4 * (x + y * width);
                        for (int k = 0; k < 3; k++)
                        {
                            int pixel = dst + 2 - k;
                            frame[pixel] = (byte)Math.Clamp(frame[pixel] * (1 - alpha) + atlas.Pixels[texel + k] * Channel(8 * k) * alpha, 0, 255);
                        }
                        frame[dst + 3] = 255;
                    }
                }
            }
        }
        using var bitmap = new Bitmap(width, height);
        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(frame, 0, data.Scan0, frame.Length);
        bitmap.UnlockBits(data);
        bitmap.Save(path, ImageFormat.Png);
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - b.X * a.Y;
    public void Dispose() => ImGui.DestroyContext();
}
