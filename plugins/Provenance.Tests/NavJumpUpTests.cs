using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Xunit;
using static Provenance.Tests.LedgeCases;

namespace Provenance.Tests;

/// <summary>A jump up onto higher ground, by a character that moves as measured in the game (<see cref="MovementModel"/>).</summary>
public class NavJumpUpTests
{
    /// <summary>The higher ground begins this far past the take-off point.</summary>
    private const float Lip = JumpSettings.PressBeforeLip;

    [Theory]
    [InlineData(0f, 60, false)]
    [InlineData(.5f, 60, false)]
    [InlineData(.7f, 60, false)]
    [InlineData(1f, 30, false)]
    [InlineData(1f, 60, false)]
    [InlineData(1f, 144, false)]
    [InlineData(1.3f, 60, false)]
    [InlineData(.7f, 60, true)]
    [InlineData(1f, 60, true)]
    [InlineData(1.3f, 60, true)]
    public void A_jump_up_keeps_its_push_from_the_press_on_and_lands(float rise, int fps, bool mounted)
    {
        var model = MovementModel.Measured;
        var speed = mounted ? JumpSettings.MountedRunSpeed : model.RunSpeed;
        Assert.True(model.TryFlightSeconds(rise, out var flight));
        // Lift-off is about half a yalm past the take-off point, the crouch at full speed.
        var link = new GroundLink(Vector3.Zero, new(0, rise, model.RunSpeed * model.Crouch + speed * flight), LinkKind.Jump, false, mounted ? 0x20000053u : 37u);
        var at = RunUp - (mounted ? JumpSettings.MountedKeyLead : 0) * Vector3.UnitZ;
        var goal = new Vector3(0, rise, 40);
        var trip = new Trip(new TripRequest(at, goal, 1, false, true, mounted, false, false), 7, null);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Crossing, [link.From, link.To], Crossing: link), new TripLeg(LegKind.Walk, [link.To, goal])], false, "", null), 0);

        double t = 0, pressed = double.NaN;
        var step = 1.0 / fps;
        var held = 0f;
        var across = Vector3.Zero;
        var up = 0f;
        byte state = 0;
        for (; t < 6 && trip.Phase == TripPhase.Crossing; t += step)
        {
            var order = trip.Tick(Feet(t, at, state) with { Mounted = mounted });
            if (order.Press == TripPress.Jump && double.IsNaN(pressed)) (pressed, state) = (t, 1);
            if (state <= 1)
            {
                if (state == 1) Assert.True(order.Move, $"let go in the crouch, {t - pressed:0.000} s after the press");
                // On the ground and in the crouch the order steers, and letting go stops at once.
                held = order.Move ? held + (float)step : 0;
                across = order.Move ? Heading.Direction(order.Heading) * model.SpeedAfter(held, speed) : Vector3.Zero;
                at += across * (float)step;
                if (state == 1 && t - pressed >= model.Crouch) (up, state) = (model.UpSpeed, 3);
                continue;
            }
            var next = at + across * (float)step + up * (float)step * Vector3.UnitY;
            up -= model.Gravity * (float)step;
            if (at.Z < Lip && next.Z >= Lip && next.Y < rise) next.Z = at.Z; // against the face
            var floor = next.Z >= Lip ? rise : 0;
            state = up > 0 ? (byte)3 : (byte)4;
            if (up < 0 && next.Y <= floor) (next.Y, state) = (floor, 0);
            at = next;
        }

        Assert.True(trip.Phase == TripPhase.Walk, $"{trip.Phase} at {t:0.00} s, feet at {at}: {trip.TakeLedgeLine()}");
        Assert.Equal(0, trip.Misses.Seen);
    }
}
