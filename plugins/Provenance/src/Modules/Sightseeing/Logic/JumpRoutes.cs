using System.Collections.Generic;
using System.Numerics;
using static Provenance.Modules.Sightseeing.Logic.JumpStep;

namespace Provenance.Modules.Sightseeing.Logic;

/// <summary>
/// One step of a recorded jump-puzzle climb: <see cref="Point"/> is where it ends (the landing of a jump, the waypoint of a
/// walk). <see cref="RunUpSeconds"/> encodes the kind: -1 a walk, -2 a drop (walk off the ledge without pressing Jump), 0 a
/// standing jump, above 0 a jump after a run-up of that many seconds (<see cref="JumpPhysics.RunUpMeters"/>).
/// <see cref="PreserveRunUp"/> keeps the measured run-up instead of fitting the landing (hops round collision);
/// <see cref="RunUpSlope"/> is the height change per metre of a run-up that goes downhill on a roof.
/// </summary>
internal readonly record struct JumpStep(Vector3 Point, float RunUpSeconds, bool PreserveRunUp = false, float RunUpSlope = 0f)
{
    private const float WalkOnly = -1f;
    private const float DropOnly = -2f;

    public bool Jumps => RunUpSeconds >= 0f;
    public bool Drops => RunUpSeconds == DropOnly;

    /// <summary>How close a landing must settle to the point; narrow chained takeoffs need less than the usual 0.12.</summary>
    public float LandingTolerance { get; init; } = 0.12f;

    public static JumpStep Walk(Vector3 point) => new(point, WalkOnly);
    public static JumpStep Walk(float x, float y, float z) => new(new Vector3(x, y, z), WalkOnly);
    public static JumpStep Jump(float x, float y, float z, float runUpSeconds, bool preserveRunUp = false, float runUpSlope = 0f)
        => new(new Vector3(x, y, z), runUpSeconds, preserveRunUp, runUpSlope);
    public static JumpStep Drop(float x, float y, float z) => new(new Vector3(x, y, z), DropOnly);
}

/// <summary>A whole climb. A recorded route is exact (arrive within 0.1); a scripted one marks each ledge (0.25).</summary>
internal readonly record struct JumpRoute(JumpStep[] Steps, bool Recorded)
{
    public int Length => Steps.Length;
    public float ArriveMeters => Recorded ? 0.1f : 0.25f;
    public JumpStep this[int leg] => Steps[leg];
    public Vector3 Entrance => Steps[0].Point;
    public Vector3 Top => Steps[^1].Point;
}

/// <summary>The measured relation between a run-up's time and its length on the ground.</summary>
internal static class JumpPhysics
{
    private const float RunUpStartLatencySeconds = 0.05f;
    private const float RunUpMetersPerSecond = 3.7f;

    public static float RunUpMeters(float runUpSeconds) => System.MathF.Max(0f, (runUpSeconds - RunUpStartLatencySeconds) * RunUpMetersPerSecond);
    public static float RunUpSeconds(float runUpMeters) => runUpMeters / RunUpMetersPerSecond + RunUpStartLatencySeconds;

    /// <summary>The run-up to cover before pressing Jump; a positive timing below the latency is still a moving jump.</summary>
    public static float LaunchDistance(float runUpSeconds) => runUpSeconds > 0f ? System.MathF.Max(0.01f, RunUpMeters(runUpSeconds)) : 0f;
}

/// <summary>
/// The Sightseeing jump puzzles, keyed by the Adventure row. The four climbs are grindless autosightseeinglog's recorded
/// routes (used with its author's written permission); its vista numbers are the sheet's row index plus one, so its
/// number N is our row 2162687 + N.
/// </summary>
internal static class JumpRoutes
{
    public const uint FirstRow = 2162688;

    /// <summary>The Adventure row of a vista by grindless's number (the sheet's row index plus one).</summary>
    public static uint Row(int number) => FirstRow + (uint)number - 1;

    private static readonly JumpStep[] BokairoInn =
    [
        Walk(-71.08f, 18f, -163.48f),
        Jump(-70.51f, 19.56f, -163.55f, 0f),
        Jump(-68.75f, 20.67f, -163.53f, 0.08f),
        Walk(-50.73f, 20.36f, -164.27f),
        Walk(-50.73f, 18.84f, -166.43f),
        Walk(-50.72f, 18.82f, -173.75f),
        Jump(-50.73f, 20.37f, -175.9f, 0.08f),
        Walk(-48.93f, 22.54f, -178.88f),
        Jump(-47.27f, 24.4f, -180.06f, 0.08f),
        Walk(-49.88f, 24.43f, -180.03f),
        Walk(-51.06f, 25.18f, -180.01f),
        Walk(-61.88f, 31.76f, -179.93f),
        Jump(-62.9f, 32.85f, -179.99f, 0.08f),
        Walk(-66.15f, 29.84f, -184.13f),
        Jump(-70.91f, 29.79f, -184f, 0.1f),
        Walk(-79.75f, 29.79f, -184.13f),
        Walk(-79.85f, 29.47f, -180.2f),
        Jump(-81.35f, 31.41f, -179.91f, 0f),
        Walk(-86.32f, 33.2f, -180.04f),
        Walk(-90.8f, 31.41f, -179.86f),
        Walk(-92.22f, 29.47f, -180.28f),
        Walk(-92.2f, 29.79f, -184.14f),
        Jump(-92.34f, 29.79f, -186.24f, 0.08f),
        Walk(-98.73f, 29.79f, -186.06f),
        Jump(-103.13f, 30.7f, -186.13f, 0.08f),
        Walk(-105.47f, 35.42f, -211.49f),
        Walk(-103.32f, 35.76f, -211.88f),
        Walk(-101.19f, 37f, -209.27f),
        Jump(-101.01f, 38.26f, -211.8f, 0.08f),
        Jump(-100.51f, 40.01f, -211.58f, 0.08f),
        Walk(-100.56f, 40.01f, -213.45f),
        Walk(-72.41f, 38.26f, -213.77f),
        Jump(-71.68f, 40.01f, -213.41f, 0f),
        Walk(-71.41f, 40.01f, -212.62f),
        Walk(-71.47f, 40.01f, -185.29f),
        Walk(-81.17f, 39.96f, -185.46f),
        Jump(-81.07f, 41.7f, -181.94f, 0.1f),
        Jump(-81.05f, 43.5f, -184.65f, 0.08f),
        Walk(-81.25f, 43.5f, -184.66f),
        Jump(-75.84f, 43.6f, -184.49f, 0.2f),
        Jump(-72.41f, 45.31f, -184.6f, 0.1f),
        Jump(-72.48f, 46.82f, -185.38f, 0.08f),
        Walk(-85.15f, 52.28f, -191.26f),
        Jump(-86.25f, 53.35f, -193.51f, 0.08f),
    ];

    private static readonly JumpStep[] ShiokazeHostelry =
    [
        Walk(-42.05f, 14.03f, -36.19f),
        Jump(-40.42f, 15.43f, -36.18f, 0f),
        Walk(-40.73f, 15.49f, -35.87f),
        Jump(-39.56f, 17.21f, -37.69f, 0.08f),
        Jump(-36.19f, 17.41f, -38.9f, 0.09f),
        Walk(-36.9f, 17.41f, -38.98f),
        Jump(-34.34f, 19.21f, -39.08f, 0.11f),
        Jump(-30.72f, 20.91f, -38.86f, 0.22f),
        Jump(-31.94f, 22.7f, -40.1f, 0.09f),
        Walk(-31.91f, 24.2f, -43.32f),
        Walk(-28.68f, 24.18f, -46.49f),
        Walk(-28.67f, 24.8f, -47.85f),
        Walk(-27.37f, 24.53f, -68.99f),
        Walk(-37.99f, 25.32f, -78.26f),
        // Successful balcony-to-roof recording, 2026-10-18 09:27 UTC. These hops interact with
        // balcony collision geometry; preserve their measured approach instead of fitting an open arc.
        Walk(-38.5247f, 25.6796f, -78.0136f),
        Jump(-43.0511f, 26.5999f, -78.4041f, 0.5728f, preserveRunUp: true),
        Jump(-44.1252f, 27.76f, -78.4964f, 0f, preserveRunUp: true),
        Drop(-45.5981f, 26.5999f, -79.0057f),
        Walk(-51.7112f, 26.5999f, -81.0356f),
        Jump(-52.3328f, 28.3f, -81.5513f, 0f, preserveRunUp: true),
        Jump(-54.2077f, 30.01f, -81.4136f, 0.0626f, preserveRunUp: true),
        Jump(-54.0856f, 31.6954f, -80.3918f, 0f, preserveRunUp: true),
        Walk(-53.7938f, 32.1529f, -79.6703f),
        Walk(-53.3886f, 32.3548f, -79.3519f),
        Walk(-45.58f, 36.18f, -74.47f),
        Walk(-45.64f, 40.95f, -70.28f),
        Jump(-46.99f, 42.11f, -70.29f, 0f),
        Walk(-46.56f, 42.11f, -70.31f),
        Jump(-49.03f, 43.81f, -70.36f, 0.09f),
        Walk(-49.34f, 43.81f, -70.37f),
        Jump(-53.04f, 45.31f, -70.22f, 0.15f),
        Jump(-50.2f, 47.11f, -70.33f, 0.14f),
        Walk(-50.1f, 47.11f, -70.48f),
        Jump(-47.3f, 48.91f, -70.68f, 0.13f),
        Walk(-46.91f, 48.91f, -70.69f),
        Jump(-46.87f, 50.69f, -70.2f, 0f),
        Walk(-46.85f, 51.09f, -69.61f),
        Walk(-52.43f, 52.86f, -65.87f),
        Walk(-52.71f, 52.76f, -65.82f),
        Jump(-52.79f, 53.22f, -65.76f, 0f),
        Walk(-52.99f, 53.41f, -65.59f),
        Walk(-53.24f, 53.67f, -65.35f),
        // The 13:06 attempt started 6cm past this point and lost height during jump startup.
        // Centre the takeoff, then preserve the 2.7cm run-up that succeeded at 12:52:37.
        // A free-flight prediction cannot establish clearance around this ornament.
        Jump(-54.15f, 54.51f, -64.42f, 0f) with { LandingTolerance = 0.03f },
        Jump(-55.5f, 55.13f, -62.6f, JumpPhysics.RunUpSeconds(0.027f), preserveRunUp: true),
        Walk(-56.38f, 55.25f, -62.36f),
        Walk(-55.8f, 56.48f, -57.71f),
        Jump(-55.09f, 57.76f, -57.23f, 0f),
        Jump(-54.79f, 59.53f, -56.32f, 0f),
        Walk(-54.47f, 59.53f, -55.94f),
        Jump(-54.46f, 61.31f, -58.06f, 0.08f),
        Jump(-54.46f, 62.75f, -56.7f, 0f),
        Jump(-54.84f, 64.31f, -59.59f, 0.08f),
        Walk(-54.81f, 64.31f, -59.78f),
        // Recorded 2026-10-18 09:55 UTC: stop on the lower part of the roof, then hop up it.
        // The old 66.48m endpoint described a position farther up the slope, above a single
        // jump's apex from the 64.31m post. These two standing hops have observed landings.
        Jump(-55.0168f, 65.5827f, -61.0693f, 0f, preserveRunUp: true),
        Jump(-54.8316f, 66.3534f, -62.4637f, 0f, preserveRunUp: true),
        Walk(-54.75f, 67.27f, -63.7f),
        Walk(-54.54f, 68.05f, -64.43f),
        Walk(-53.22f, 68.4f, -65.06f),
        // Successful portion of the 2026-10-18 09:58 UTC recording. The roof run-up descends
        // 0.17m over 0.25m; preserve it without treating grounded downhill movement as a fall.
        Walk(-52.5958f, 67.3504f, -65.59f),
        Walk(-52.5661f, 67.1225f, -65.8916f),
        Jump(-49.0003f, 68.4101f, -65.4803f, 0.1159f, preserveRunUp: true, runUpSlope: -0.68f),
        Jump(-47.3885f, 70.2102f, -65.4565f, 0.0628f),
        Jump(-45.5282f, 72.0101f, -65.5501f, 0.0676f),
        // The raw trace includes a short pause after moving right, then a run back left.
        // Endpoint-only run-up distance loses that reversal; use its actual starting point.
        Walk(-44.8004f, 72.0101f, -65.5867f),
        Jump(-48.7277f, 73.5101f, -65.4559f, 0.1876f),
        Jump(-50.5235f, 75.11f, -65.5476f, 0.0678f),
        Walk(-50.4997f, 75.11f, -65.8370f),
        Walk(-50.6749f, 75.11f, -65.8589f),
        Jump(-46.9543f, 76.41f, -65.5385f, 0.1153f),
        Jump(-45.7309f, 77.25f, -65.5488f, 0f),
        // The recording's next attempt fell. Retain the established takeoff and upper route.
        Walk(-44.24f, 77.25f, -65.65f),
        Jump(-42.81f, 79.05f, -64.55f, 0.07f),
        Walk(-41.51f, 79.05f, -65.82f),
        Walk(-41.33f, 79.05f, -65.79f),
        Jump(-39.78f, 80.85f, -63.98f, 0.11f),
        Walk(-39.74f, 80.85f, -63.73f),
        Jump(-41.53f, 82.24f, -61.86f, 0.08f),
        Jump(-41.54f, 82.25f, -56.47f, 0.08f),
        Jump(-40.99f, 83.75f, -55.39f, 0f),
        Walk(-40.4f, 83.75f, -55.31f),
        Jump(-39.12f, 85.55f, -51.9f, 0.1f),
        Jump(-40.05f, 87.35f, -54.45f, 0.08f),
        Jump(-40.35f, 88.49f, -54.42f, 0f),
        Jump(-39.96f, 89.65f, -52f, 0.08f),
        Walk(-39.49f, 89.65f, -52.34f),
        Jump(-40.81f, 90.89f, -51.97f, 0f),
        Walk(-42.18f, 89.16f, -53.73f),
        Walk(-41.64f, 89.15f, -65.36f),
        Walk(-46.15f, 89.15f, -65.34f),
        Jump(-48.28f, 90.88f, -66.2f, 0.05f),
        Walk(-44.86f, 90.89f, -66.22f),
        Jump(-39.95f, 91.01f, -68.3f, 0.1f),
        Walk(-40.25f, 91.01f, -68.85f),
        Jump(-36.94f, 92.81f, -67f, 0.1f),
        Jump(-37.46f, 94.6f, -65.43f, 0f),
        Jump(-38.51f, 95.38f, -65.56f, 0f),
        Walk(-45.27f, 100.97f, -61.27f),
        Walk(-46.5f, 102.45f, -59.9f),
        Walk(-46.53f, 102.48f, -52.86f),
        Jump(-46.4f, 103.67f, -52.4f, 0f),
        Jump(-46.9f, 104.53f, -52.47f, 0f),
        Walk(-48.4f, 104.58f, -52.22f),
        Walk(-48.92f, 104.51f, -52.8f),
        Walk(-49.06f, 104.51f, -53.48f),
        Walk(-49.27f, 104.51f, -55.08f),
        Jump(-49.26f, 105.81f, -56.67f, 0f),
        Jump(-48.52f, 107.6f, -57.59f, 0f),
        Walk(-48.33f, 107.6f, -58.36f),
    ];

    private static readonly JumpStep[] RuveydahFibersRooftopGarden =
    [
        Walk(-92.61f, 14f, 149.47f),
        Jump(-93.97f, 14.61f, 148.17f, 0.02f),
        Jump(-95.24f, 15.48f, 147.02f, 0f),
        Jump(-94.5f, 16.62f, 145.71f, 0.02f),
        Jump(-94.56f, 17.61f, 144.06f, 0.02f),
        Jump(-94.84f, 18.48f, 143.32f, 0f),
        Jump(-95.68f, 19.62f, 141.76f, 0.08f),
        Jump(-97.22f, 20.22f, 144.53f, 0.08f),
        Jump(-97.74f, 21.9f, 146.16f, 0f),
        Jump(-99.49f, 17.51f, 152.82f, 0.1f),
        Walk(-102.47f, 17.74f, 151.43f),
        Jump(-104.6f, 19.62f, 151.26f, 0.08f),
        Walk(-108.02f, 19.4f, 154.95f),
        Jump(-107.48f, 21.15f, 157.88f, 0.1f),
        Jump(-108.82f, 21.98f, 159.65f, 0.08f),
        Jump(-109.32f, 23.78f, 160.26f, 0.01f),
        Jump(-109.86f, 25.49f, 160.13f, 0.02f),
        Jump(-110.08f, 26.94f, 163.32f, 0.1f),
        Jump(-110.82f, 28.25f, 164.09f, 0.02f),
        Walk(-108.48f, 28.25f, 166.44f),
        Jump(-108.07f, 29.64f, 166.76f, 0f),
        Jump(-109.1f, 30.82f, 165.82f, 0.02f),
        Jump(-111.13f, 30.82f, 163.77f, 0.08f),
        Jump(-109.65f, 31.81f, 161.06f, 0.1f),
        Jump(-110.19f, 33.43f, 159.93f, 0.02f),
        Jump(-108.68f, 34.81f, 156.45f, 0.1f),
        Jump(-105.81f, 36.46f, 153.77f, 0.2f),
        Jump(-100.8f, 36.54f, 152.05f, 0.2f),
        Walk(-100.75f, 36.54f, 149.71f),
        Jump(-98.25f, 37.07f, 148.46f, 0.08f),
        Walk(-92.01f, 37.07f, 144.02f),
        Walk(-89.95f, 37.07f, 146.3f),
        Jump(-88.58f, 38.16f, 144.65f, 0.02f),
        Jump(-86.74f, 39.08f, 144.08f, 0.02f),
        Jump(-87.55f, 40.16f, 143.36f, 0.01f),
        Jump(-89.53f, 41.08f, 143.4f, 0.01f),
        Walk(-92.14f, 41.08f, 141.96f),
        Jump(-96.66f, 40.34f, 145.5f, 0.1f),
        Walk(-97.45f, 40.34f, 146.42f),
        Jump(-98.05f, 41.9f, 148.21f, 0.08f),
        Jump(-99.16f, 42.9f, 148.6f, 0f),
        Walk(-98.63f, 42.9f, 148.5f),
        Jump(-97.51f, 44.2f, 148.27f, 0f),
        Jump(-98.72f, 45.19f, 149.13f, 0f),
        Jump(-99.73f, 46.33f, 147.2f, 0.08f),
    ];

    private static readonly JumpStep[] Hunuiliy =
    [
        Walk(270.23f, 42.43f, -376.12f),
        Jump(269.36f, 43.44f, -376.01f, 0f),
        Jump(268.4f, 45f, -375.98f, 0f),
        Walk(267.35226f, 45f, -377.7382f),
        Jump(267.35f, 46.71f, -378.15f, 0f),
        Jump(267.34f, 48.43f, -381.26f, 0.1f),
        Jump(267.38f, 49.95f, -384.29f, 0.1f),
        Jump(267f, 51.66f, -387.12f, 0.1f),
        Jump(267.16f, 51.66f, -390.14f, 0.08f),
        Walk(267.17f, 51.66f, -390.26f),
        Jump(267.02f, 53.37f, -393f, 0.1f),
        Jump(265.71f, 54.3f, -393.12f, 0f),
        Walk(264.78f, 54.3f, -380.32f),
        Jump(264.86f, 55.5f, -379.61f, 0f),
        Jump(264.68f, 57.1f, -382.2f, 0.1f),
        Jump(264.74f, 58.8f, -379.66f, 0.08f),
        Jump(265.08f, 59.72f, -383.13f, 0.1f),
        Walk(265.99f, 59.73f, -383.1f),
        Walk(266.22f, 59.73f, -384.7f),
        Jump(267.57f, 61f, -386.6f, 0.08f),
        Walk(267.88f, 60.99f, -386.36f),
        Jump(267.15f, 62.5f, -388.92f, 0.08f),
        Jump(266.1f, 63.85f, -392.89f, 0.1f),
        Walk(265.98f, 63.85f, -394.98f),
        Jump(266.07f, 65.42f, -397.68f, 0.1f),
        Jump(264.94f, 67.2f, -400.58f, 0.1f),
        Walk(265.67f, 67.2f, -401.16f),
        Jump(261.56f, 67.18f, -401.39f, 0.08f),
        Walk(261.39f, 67.18f, -401.39f),
        Jump(257.85f, 68.39f, -401.48f, 0.1f),
        Jump(257.72f, 69.47f, -399.87f, 0.08f),
        Walk(263.72f, 69.47f, -399.47f),
        Walk(263.33f, 69.47f, -388.31f),
        Jump(261.44f, 70.94f, -388.12f, 0f),
        Walk(262.32f, 70.94f, -385.76f),
        Jump(262.78f, 72.46f, -384.46f, 0f),
        Jump(262.61f, 74.01f, -382.58f, 0.08f),
        Jump(262.75f, 75.59f, -384.71f, 0.08f),
        Jump(262.62f, 77.18f, -382.51f, 0.08f),
        Jump(262.78f, 78.77f, -384.7f, 0.08f),
        Jump(263.05f, 80.49f, -388.04f, 0.1f),
        Walk(263.02f, 80.49f, -389.04f),
        Jump(260.92f, 82.25f, -389.25f, 0.08f),
        Jump(262.02f, 83.75f, -386.71f, 0.08f),
        Jump(260.95f, 85.25f, -389.16f, 0.08f),
        Jump(261.43f, 86.72f, -391.51f, 0.08f),
        Jump(263.18f, 88.25f, -389.18f, 0.08f),
        Jump(262.39f, 89.62f, -392.74f, 0.1f),
        Walk(261.82f, 89.62f, -394.66f),
        Jump(261.69f, 91.17f, -395.34f, 0f),
        Jump(261.89f, 92.67f, -393.13f, 0.08f),
        Jump(262.96f, 94.17f, -395.23f, 0.1f),
        Walk(263f, 94.17f, -395.06f),
        Jump(261.91f, 95.67f, -393.01f, 0.08f),
        Jump(263.12f, 97.17f, -395.33f, 0.08f),
        Jump(260.77f, 98.88f, -395.47f, 0.08f),
        Walk(260.61f, 98.88f, -392.94f),
        Jump(260.58f, 98.88f, -387.28f, 0.2f),
        Jump(260.73f, 100.44f, -386.35f, 0f),
        Jump(260.81f, 102.02f, -383.72f, 0.08f),
        Jump(261.38f, 103.52f, -386.15f, 0.08f),
        Jump(260.94f, 105.02f, -383.52f, 0.08f),
        Jump(261.27f, 106.52f, -386.47f, 0.08f),
        Jump(261.86f, 107.93f, -388.47f, 0.08f),
        Jump(261.14f, 109.52f, -386.19f, 0.08f),
        Jump(260.85f, 111.02f, -383.81f, 0.08f),
        Jump(261.29f, 112.52f, -386f, 0.08f),
        Jump(261.07f, 114.02f, -383.7f, 0.08f),
        Jump(261.08f, 114.67f, -387.83f, 0.1f),
        Jump(259.23f, 115.64f, -385.93f, 0.08f),
        Walk(258.92f, 115.64f, -384.63f),
        Jump(260.62f, 116.85f, -383.23f, 0.08f),
        Jump(259.54f, 118.62f, -381.82f, 0.08f),
        Jump(261.17f, 120.39f, -382.38f, 0.08f),
        Jump(259.81f, 122.15f, -381.66f, 0.08f),
        Jump(260.68f, 123.92f, -383.02f, 0.08f),
        Jump(260.49f, 124.56f, -386.01f, 0.08f),
        Jump(260.38f, 125.4f, -388.32f, 0.08f),
        Jump(258.12f, 126.32f, -386.61f, 0.1f),
        Walk(258.56f, 126.32f, -387.9f),
        Jump(259.77f, 127.94f, -385.39f, 0.08f),
        Jump(259.29f, 129.44f, -387.91f, 0.1f),
        Jump(259.8f, 130.94f, -385.46f, 0.08f),
        Jump(259.54f, 132.44f, -387.91f, 0.08f),
        Jump(260.08f, 133.94f, -385.45f, 0.08f),
        Jump(260.83f, 135.44f, -387.72f, 0.08f),
        Jump(261.39f, 136.94f, -385.6f, 0.08f),
        Jump(260.97f, 138.44f, -387.69f, 0.08f),
        Jump(260.2f, 139.61f, -390.68f, 0.08f),
        Jump(258.93f, 141.31f, -389.49f, 0f),
        Jump(259.04f, 143.02f, -391.6f, 0.08f),
        Jump(257.28f, 144.21f, -390.92f, 0.1f),
    ];

    private static readonly Dictionary<uint, JumpRoute> Routes = new()
    {
        [Row(165)] = new(BokairoInn, Recorded: false),
        [Row(168)] = new(ShiokazeHostelry, Recorded: true),
        [Row(263)] = new(RuveydahFibersRooftopGarden, Recorded: false),
        [Row(300)] = new(Hunuiliy, Recorded: false),
    };

    /// <summary>Puzzle vistas with no recorded climb: left to the player (unless they already stand in the spot).</summary>
    private static readonly HashSet<uint> Unrouted = [Row(35), Row(38), Row(212)];

    public static JumpRoute? For(uint adventure) => Routes.TryGetValue(adventure, out var route) ? route : null;

    public static bool NeedsPuzzle(uint adventure) => Routes.ContainsKey(adventure) || Unrouted.Contains(adventure);
}
