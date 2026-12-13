using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Provenance.Modules.Sightseeing.Logic;

namespace Provenance.Tests;

// Rounded movement samples and frame recordings from grindless autosightseeinglog's 2026-10-18 Kugane climbs (used with its
// author's written permission): the evidence its jump controller was tuned on.

internal static class KuganeBalconyRecording
{
    public static JumpSample[] Read(string file = "kugane-balcony-20261018.csv", [CallerFilePath] string here = "")
        => File.ReadLines(Path.Combine(Path.GetDirectoryName(here)!, "Fixtures", file)).Skip(1).Select(line =>
        {
            var fields = line.Split(',');
            return new JumpSample(new Vector3(Number(fields[1]), Number(fields[2]), Number(fields[3])), bool.Parse(fields[5]),
                double.Parse(fields[0], CultureInfo.InvariantCulture));
        }).ToArray();

    /// <summary>Each airborne stretch, with the grounded frame before it and the first grounded frame after.</summary>
    public static List<JumpSample[]> Flights(JumpSample[] frames)
    {
        var flights = new List<JumpSample[]>();
        var start = -1;
        for (var index = 1; index < frames.Length; index++)
        {
            if (frames[index].Airborne && start < 0) start = index - 1;
            else if (!frames[index].Airborne && start >= 0)
            {
                flights.Add(frames[start..(index + 1)]);
                start = -1;
            }
        }
        return flights;
    }

    private static float Number(string value) => float.Parse(value, CultureInfo.InvariantCulture);
}

internal static class KuganeRegression
{
    // User's 2026-10-18 12:06:05 leg 2 trace, third attempt. Times and coordinates are
    // the rounded diagnostic samples, including the grounded startup of the jump animation.
    public static readonly JumpSample[] FirstJump =
    [
        new(new(-42.13f, 14.03f, -36.19f), true, 0.008),
        new(new(-42.11f, 14.03f, -36.19f), true, 0.032),
        new(new(-42.08f, 14.03f, -36.19f), true, 0.055),
        new(new(-42.03f, 14.06f, -36.19f), true, 0.078),
        new(new(-41.98f, 14.30f, -36.19f), true, 0.101),
        new(new(-41.93f, 14.51f, -36.19f), true, 0.125),
        new(new(-41.88f, 14.74f, -36.19f), true, 0.151),
        new(new(-41.83f, 14.91f, -36.19f), true, 0.173),
        new(new(-41.78f, 15.07f, -36.19f), true, 0.196),
        new(new(-41.72f, 15.24f, -36.19f), true, 0.223),
        new(new(-41.67f, 15.37f, -36.19f), true, 0.246),
        new(new(-41.63f, 15.48f, -36.19f), true, 0.268),
        new(new(-41.58f, 15.57f, -36.19f), true, 0.290),
        new(new(-41.53f, 15.65f, -36.19f), true, 0.313),
        new(new(-41.48f, 15.72f, -36.19f), true, 0.336),
        new(new(-41.43f, 15.77f, -36.19f), true, 0.358),
        new(new(-41.38f, 15.81f, -36.19f), true, 0.382),
        new(new(-41.33f, 15.82f, -36.18f), true, 0.406),
        new(new(-41.28f, 15.83f, -36.18f), true, 0.430),
        new(new(-41.23f, 15.81f, -36.18f), true, 0.452),
        new(new(-41.19f, 15.78f, -36.18f), true, 0.474),
        new(new(-41.14f, 15.74f, -36.18f), true, 0.496),
        new(new(-41.08f, 15.67f, -36.18f), true, 0.522),
        new(new(-41.03f, 15.58f, -36.18f), true, 0.549),
        new(new(-40.98f, 15.51f, -36.18f), true, 0.573),
    ];
}

// Rounded movement samples from the local 2026-10-18 Kugane failure logs.
internal static class KuganeLaunchRegression
{
    // 12:17:43.492, after the guarded alignment fix; this jump overshot the landing ledge.
    public static readonly JumpSample[] Overshoot =
    [
        new(new(-39.33f, 17.21f, -37.83f), true, 0.010),
        new(new(-39.23f, 17.21f, -37.86f), true, 0.038),
        new(new(-39.07f, 17.21f, -37.92f), true, 0.074),
        new(new(-38.94f, 17.45f, -37.96f), true, 0.099),
        new(new(-38.75f, 17.81f, -38.03f), true, 0.139),
        new(new(-38.57f, 18.09f, -38.09f), true, 0.175),
        new(new(-38.44f, 18.29f, -38.13f), true, 0.203),
        new(new(-38.25f, 18.52f, -38.20f), true, 0.241),
        new(new(-38.07f, 18.70f, -38.26f), true, 0.280),
        new(new(-37.92f, 18.82f, -38.31f), true, 0.308),
        new(new(-37.75f, 18.92f, -38.37f), true, 0.343),
        new(new(-37.63f, 18.97f, -38.41f), true, 0.368),
        new(new(-37.45f, 19.01f, -38.47f), true, 0.405),
        new(new(-37.27f, 19.01f, -38.53f), true, 0.441),
        new(new(-37.13f, 18.98f, -38.58f), true, 0.470),
        new(new(-36.95f, 18.90f, -38.64f), true, 0.508),
        new(new(-36.78f, 18.79f, -38.70f), true, 0.543),
        new(new(-36.65f, 18.69f, -38.74f), true, 0.569),
        new(new(-36.48f, 18.52f, -38.80f), true, 0.605),
        new(new(-36.35f, 18.35f, -38.85f), true, 0.631),
        new(new(-36.18f, 18.12f, -38.91f), true, 0.668),
        new(new(-35.98f, 17.80f, -38.97f), true, 0.705),
        new(new(-35.86f, 17.57f, -39.01f), true, 0.732),
        new(new(-35.67f, 17.20f, -39.08f), true, 0.769),
        new(new(-35.47f, 16.74f, -39.15f), true, 0.812),
    ];
    public static readonly JumpSample[] SecondJump =
    [
        new(new(-40.67f, 15.48f, -36.06f), true, 0.011),
        new(new(-40.64f, 15.47f, -36.11f), true, 0.027),
        new(new(-40.59f, 15.46f, -36.18f), true, 0.050),
        new(new(-40.54f, 15.45f, -36.26f), true, 0.071),
        new(new(-40.49f, 15.59f, -36.32f), true, 0.088),
        new(new(-40.44f, 15.81f, -36.41f), true, 0.110),
        new(new(-40.38f, 16.01f, -36.50f), true, 0.134),
        new(new(-40.34f, 16.14f, -36.56f), true, 0.149),
        new(new(-40.27f, 16.33f, -36.65f), true, 0.174),
        new(new(-40.21f, 16.51f, -36.74f), true, 0.198),
        new(new(-40.17f, 16.61f, -36.80f), true, 0.215),
        new(new(-40.10f, 16.75f, -36.90f), true, 0.239),
        new(new(-40.03f, 16.89f, -37.00f), true, 0.265),
        new(new(-39.99f, 16.96f, -37.06f), true, 0.283),
        new(new(-39.92f, 17.06f, -37.16f), true, 0.309),
        new(new(-39.85f, 17.15f, -37.27f), true, 0.337),
        new(new(-39.80f, 17.19f, -37.34f), true, 0.355),
        new(new(-39.73f, 17.23f, -37.44f), true, 0.381),
        new(new(-39.66f, 17.25f, -37.54f), true, 0.408),
        new(new(-39.62f, 17.25f, -37.61f), true, 0.425),
        new(new(-39.55f, 17.24f, -37.70f), true, 0.450),
        new(new(-39.49f, 17.21f, -37.80f), true, 0.476),
        new(new(-39.46f, 17.21f, -37.83f), true, 0.494),
        new(new(-39.46f, 17.21f, -37.83f), true, 0.519),
        new(new(-39.46f, 17.21f, -37.83f), true, 0.544),
    ];
    public static readonly JumpSample[] HighLanding =
    [
        new(new(-33.55f, 19.21f, -39.04f), true, 0.008),
        new(new(-33.45f, 19.21f, -39.04f), true, 0.023),
        new(new(-33.30f, 19.21f, -39.03f), true, 0.045),
        new(new(-33.12f, 19.21f, -39.01f), true, 0.070),
        new(new(-32.95f, 19.40f, -39.00f), true, 0.093),
        new(new(-32.78f, 19.63f, -38.99f), true, 0.119),
        new(new(-32.59f, 19.86f, -38.98f), true, 0.144),
        new(new(-32.41f, 20.05f, -38.97f), true, 0.169),
        new(new(-32.22f, 20.25f, -38.96f), true, 0.195),
        new(new(-32.05f, 20.40f, -38.95f), true, 0.218),
        new(new(-31.89f, 20.53f, -38.94f), true, 0.240),
        new(new(-31.72f, 20.64f, -38.92f), true, 0.264),
        new(new(-31.56f, 20.74f, -38.91f), true, 0.286),
        new(new(-31.39f, 20.83f, -38.90f), true, 0.310),
        new(new(-31.23f, 20.90f, -38.89f), true, 0.333),
        new(new(-31.06f, 20.95f, -38.88f), true, 0.358),
        new(new(-30.88f, 20.99f, -38.87f), true, 0.383),
        new(new(-30.71f, 21.01f, -38.86f), true, 0.406),
        new(new(-30.55f, 21.01f, -38.85f), true, 0.428),
        new(new(-30.38f, 21.00f, -38.84f), true, 0.451),
        new(new(-30.22f, 20.97f, -38.83f), true, 0.474),
        new(new(-30.02f, 20.92f, -38.82f), true, 0.501),
        new(new(-29.97f, 20.91f, -38.81f), true, 0.524),
        new(new(-29.97f, 20.91f, -38.81f), true, 0.546),
        new(new(-29.97f, 20.91f, -38.81f), true, 0.568),
    ];
}

internal static class KuganeRoofRegression
{
    public static readonly Vector3 Launch = new(-49.60f, 43.81f, -70.35f);
    public static readonly Vector3 Target = new(-53.04f, 45.31f, -70.22f);

    // All usable calibration observations BEFORE the failed 12:35:52 jump (2026-10-18).
    // The failed flight below is held out when checking the launch model's prediction.
    public static readonly JumpLaunchObservation[] Prior =
    [
        new(0.105f, 4.46f, 0.282f),
        new(0.154f, 4.96f, 0.313f),
        new(0.208f, 5.42f, 0.354f),
        new(0.620f, 7.04f, 0.515f),
        new(0.080f, 4.10f, 0.241f),
        new(0f, 2.07f, 0.093f),
        new(0.112f, 4.51f, 0.273f),
    ];

    public static readonly JumpSample[] Miss =
    [
        new(new(-49.64f, 43.81f, -70.35f), true, 0.009),
        new(new(-49.77f, 43.81f, -70.35f), true, 0.032),
        new(new(-49.95f, 43.81f, -70.34f), true, 0.062),
        new(new(-50.10f, 43.92f, -70.33f), true, 0.085),
        new(new(-50.30f, 44.21f, -70.33f), true, 0.114),
        new(new(-50.45f, 44.42f, -70.32f), true, 0.138),
        new(new(-50.66f, 44.67f, -70.31f), true, 0.170),
        new(new(-50.81f, 44.84f, -70.31f), true, 0.193),
        new(new(-51.04f, 45.05f, -70.30f), true, 0.227),
        new(new(-51.18f, 45.17f, -70.29f), true, 0.249),
        new(new(-51.40f, 45.32f, -70.28f), true, 0.282),
        new(new(-51.55f, 45.41f, -70.28f), true, 0.305),
        new(new(-51.75f, 45.50f, -70.27f), true, 0.334),
        new(new(-51.95f, 45.57f, -70.26f), true, 0.366),
        new(new(-52.10f, 45.60f, -70.26f), true, 0.388),
        new(new(-52.30f, 45.61f, -70.25f), true, 0.418),
        new(new(-52.45f, 45.61f, -70.24f), true, 0.442),
        new(new(-52.65f, 45.57f, -70.24f), true, 0.471),
        new(new(-52.80f, 45.53f, -70.23f), true, 0.495),
        new(new(-53.00f, 45.45f, -70.22f), true, 0.524),
        new(new(-53.15f, 45.37f, -70.22f), true, 0.547),
        new(new(-53.38f, 45.22f, -70.21f), true, 0.581),
        new(new(-53.52f, 45.11f, -70.20f), true, 0.604),
        new(new(-53.73f, 44.92f, -70.19f), true, 0.636),
        new(new(-53.94f, 44.71f, -70.19f), true, 0.667),
    ];
}
