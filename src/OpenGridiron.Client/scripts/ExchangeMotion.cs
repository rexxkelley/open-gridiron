// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;

namespace OpenGridiron.Client;

/// <summary>
/// Both halves of one exchange, written on one clock (content/assets/source/m3/exchange.py). <see cref="Pull"/> and
/// <see cref="Bluff"/> are the same as <see cref="Give"/> and <see cref="Take"/> until the ball does not change hands.
/// </summary>
internal readonly record struct ExchangeClips(string Give, string Take, string Pull, string Bluff);

/// <summary>Deterministic choice of handoff and pitch clips from the call and committed positions.</summary>
internal static class ExchangeMotion
{
    /// <summary>The names a call's exchange goes by, or null when it has none on the ground.</summary>
    public static ExchangeClips? For(PlayDefinition offense)
    {
        int back = BallExchange.BackSlot(offense);
        if (back < 0 || BallExchange.Pitches(offense) ||
            offense.Kind == PlayKind.Pass && offense.Concept is not (PlayConcept.PlayAction or PlayConcept.Bootleg))
        {
            return null;
        }

        ExchangeMesh mesh = BallExchange.Mesh(offense);
        // A boot is sold as the run it comes off, so an off-tackle path is enough for the outside fake.
        bool wide = MathF.Abs(offense.Assignments.First(a => a.Slot == back).ZoneCenter.Y) > (offense.Kind == PlayKind.Pass ? 3.4f : 5f);
        // Facing the back's path, whether that is the line or the side: does he come from the quarterback's right?
        string side = (mesh.Crosses ? mesh.Side > 0f : mesh.Side < 0f) ? "" : "Left";
        (string give, string take, string pull, string bluff) = offense.Concept switch
        {
            _ when back > 1 => ("QBGiveJet", "RBTakeJet", "QBFakeJet", "RBFakeJet"),
            PlayConcept.Draw => ("QBGiveDraw", "RBTakeDraw", "QBPullShotgun", "RBFakeShotgun"),
            PlayConcept.ReadOption => ("QBGiveRead", "RBTakeShotgun", "QBPullRead", "RBFakeShotgun"),
            PlayConcept.RunPassOption => ("QBGiveShotgun", "RBTakeShotgun", "QBPullShotgun", "RBFakeShotgun"),
            _ when mesh.Counter => ("QBGiveCounter", "RBTakeCounter", "QBFakeInside", "RBFakeInside"),
            _ when mesh.Crosses && wide => ("QBGiveStretch", "RBTakeOutside", "QBFakeStretch", "RBFakeOutside"),
            _ when mesh.Crosses => ("QBGiveShotgun", "RBTakeShotgun", "QBFakeShotgun", "RBFakeShotgun"),
            _ when wide => ("QBGiveOutside", "RBTakeOutside", "QBFakeOutside", "RBFakeOutside"),
            _ when offense.Shotgun => ("QBGivePistol", "RBTakeInside", "QBFakePistol", "RBFakeInside"),
            _ => ("QBGiveInside", "RBTakeInside", "QBFakeInside", "RBFakeInside")
        };
        return new ExchangeClips(give + side, take + side, pull + side, bluff + side);
    }

    /// <summary>
    /// Seconds until the two of them are a hand's reach apart, from how fast they are closing. A back still getting up to
    /// speed is given credit for it.
    /// </summary>
    public static float Until(Vector2 apart, Vector2 closing)
    {
        const float touch = 0.74f, gathering = 6f, running = 4.8f;
        float distance = apart.Length();
        if (distance <= touch)
        {
            return 0f;
        }

        float speed = MathF.Max(0f, -apart.Dot(closing) / distance), gap = distance - touch;
        float seconds = gap / MathF.Max(1f, speed);
        for (int pass = 0; pass < 3 && speed < running; pass++)
        {
            seconds = gap / MathF.Max(1f, MathF.Min(running, speed + 0.5f * gathering * seconds));
        }

        return seconds;
    }

    /// <summary>How the quarterback lets a pitch go.</summary>
    /// <param name="angle">From the way he is going to the man it is for, radians to his left.</param>
    /// <returns>The clip, and whether his legs go on under it.</returns>
    public static (string Clip, bool Running) Pitch(float metres, float speed, float angle, bool hit) =>
        hit ? (angle > 0f ? "QBPitchEmergencyLeft" : "QBPitchEmergency", true)
        : speed > 2f ? (angle > 0f ? "QBPitchOptionLeft" : "QBPitchOption", true)
        : (metres < 3.4f ? "QBPitchUnder" : "QBPitchToss", false);

    /// <summary>
    /// Where his hands take a pitch: on the side it comes from and just ahead of him, before it is across his body. The
    /// simulation gives it to him a stride short of that.
    /// </summary>
    public static (float Late, Vector3 Spot) PitchHands(Vector3 ball, Vector3 incoming)
    {
        const float late = 0.05f;
        float side = MathF.Abs(incoming.X) > 1f ? -MathF.Sign(incoming.X) : ball.X < 0f ? -1f : 1f;
        return (late, new Vector3(side * Mathf.Clamp(side * ball.X, 0.16f, 0.42f), Mathf.Clamp(ball.Y, 0.7f, 1.7f), Mathf.Clamp(ball.Z, 0.2f, 0.46f)));
    }

    /// <summary>How the back takes a pitch; a base clip has it coming from his left.</summary>
    public static CatchPlan TakePitch(in CatchFacts f)
    {
        bool left = MathF.Abs(f.From) > 0.15f ? f.From > 0f : f.Ball.X > 0f;
        string clip = f.Ball.Y < 0.92f ? "RBPitchLow" : f.Ball.Y > 1.45f ? "RBPitchHigh" : MathF.Abs(f.From) > 2f ? "RBPitchBehind" : "RBPitchCatch";
        return new CatchPlan(left ? clip : clip + "Left", 20f / 60f, false, true, true, default);
    }

    /// <summary>These clips lead with the hand away from the back: the left one in a mirrored clip.</summary>
    public static bool LeadsLeft(string clip) => clip.EndsWith("Left", StringComparison.Ordinal);
}
