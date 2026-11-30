using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>How navigation writes places in its messages and log lines.</summary>
public static class NavText
{
    /// <summary>A place to the nearest yalm: "12, 5, -340" (coordinates only, never a name).</summary>
    public static string Where(Vector3 p) => $"{p.X:0}, {p.Y:0}, {p.Z:0}";
}
