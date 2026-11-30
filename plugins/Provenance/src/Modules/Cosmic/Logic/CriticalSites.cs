using System.Collections.Generic;

namespace Provenance.Modules.Cosmic.Logic;

/// <summary>Ground near each critical delivery marker, used before the collection object enters the player's view.</summary>
internal static class CriticalSites
{
    // Built offline from WKSMissionToDo's delivery marker and the planet's planlive.lgb. The nearest PopRange
    // in the matching WKSEmergencyProblem.EventLayout layer is within eight yalms of each marker centre.
    private static readonly Dictionary<uint, (short X, short Z, float Y)> Sites = new()
    {
        [38] = (-74, 776, 51.00f),
        [39] = (-459, -64, 37.65f),
        [40] = (166, 556, 9.46f),
        [41] = (-84, -239, 19.18f),
        [42] = (-214, 216, 24.06f),
        [43] = (41, -344, 36.28f),
        [44] = (836, -374, -57.92f),
        [45] = (496, -849, -113.63f),
        [46] = (386, 713, 51.80f),
        [47] = (108, -205, 18.41f),
        [48] = (546, 54, 36.98f),
        [49] = (661, 108, 51.67f),
        [83] = (426, -439, 52.00f),
        [84] = (436, -164, 55.66f),
        [85] = (173, -202, 42.66f),
        [86] = (-617, -514, 11.56f),
        [87] = (246, -697, 134.04f),
        [88] = (-507, -757, -5.98f),
        [89] = (6, 339, 7.93f),
        [90] = (411, 36, 17.98f),
        [91] = (396, 213, -228.46f),
        [92] = (554, 635, -251.27f),
        [93] = (159, 500, -7.66f),
        [94] = (-482, 39, 25.00f),
        [101] = (73, -476, -56.61f),
        [102] = (-190, -64, -0.33f),
        [103] = (-571, 156, 22.50f),
        [104] = (-365, 882, 107.53f),
        [105] = (592, -425, -59.97f),
        [106] = (135, -65, -0.28f),
        [107] = (-662, -461, -86.01f),
        [108] = (-113, -51, 0.05f),
        [185] = (-36, 351, 187.61f),
        [186] = (-654, 289, 187.49f),
        [187] = (14, 125, 165.01f),
        [188] = (301, 14, 167.57f),
        [189] = (-367, 427, 147.30f),
        [190] = (-235, -506, 145.15f),
        [191] = (746, 513, 184.28f),
        [192] = (-354, 226, 167.62f),
    };

    public static float? Ground(uint marker, float x, float z)
        => Sites.TryGetValue(marker, out var site) && site.X == x && site.Z == z ? site.Y : null;
}
