// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Contact;

/// <summary>
/// Committed state of the latest ball-carrier move. <see cref="Kind"/> None means no move has started this rep.
/// <see cref="Direction"/> is the planar travel direction captured at the start; <see cref="EndTick"/> closes the
/// move window and <see cref="CooldownUntilTick"/> is the first tick another juke, spin, stiff-arm or truck may start.
/// </summary>
internal readonly record struct CarrierMoveState(
    int Slot,
    ContactActionKind Kind,
    CarrierMoveOutcome Outcome,
    long StartTick,
    long EndTick,
    float Side,
    Vector2 Direction,
    long CooldownUntilTick)
{
    public bool IsActive => Kind != ContactActionKind.None && Outcome == CarrierMoveOutcome.Active;
}

/// <summary>Versioned tuning for one carrier move. Times are seconds; speeds are m/s.</summary>
internal readonly record struct CarrierMoveTuning(
    float WindowSeconds, float CooldownSeconds, float StaminaCost, float SpeedRetention, float LateralSpeed,
    float FailBalancePenalty, float MaximumApproachAngleRadians);

/// <summary>
/// Ball-carrier moves: sprint burst cost, juke, spin, stiff-arm, truck, dive and the quarterback slide. All
/// decisions are authoritative and deterministic. A move consumes at most one seeded draw, and only when it meets a
/// tackle attempt inside its window, so repetitions without moves keep their original random sequence.
/// </summary>
internal static class CarrierMoves
{
    /// <summary>Stamina at or above which the carrier gets the sprint burst and may sprint at full speed.</summary>
    internal const float BurstStaminaThreshold = 0.2f;

    /// <summary>Stamina drained per second while the carrier runs above jog speed.</summary>
    internal const float SprintDrainPerSecond = 0.05f;

    /// <summary>Stamina recovered per second below jog speed, and by every non-carrier.</summary>
    internal const float RecoveryPerSecond = 0.03f;

    /// <summary>Balance a carrier needs before he can start an evasive or power move.</summary>
    internal const float MinimumMoveBalance = 0.5f;

    /// <summary>Lunge speed floor and bonus; a dive keeps most of the carrier's run speed and adds an extension.</summary>
    internal const float DiveMinimumSpeed = 4.5f;
    internal const float DiveSpeedBonus = 1.2f;
    internal const float DiveDecelerationPerSecond = 4f;

    /// <summary>A hurdle needs a run at it, and loses a little speed to the air.</summary>
    internal const float HurdleMinimumSpeed = 4f;
    internal const float HurdleDecelerationPerSecond = 0.8f;
    private const float HurdleLowBalance = 0.45f;

    /// <summary>Fall-forward lean window applied to forward speed at a tackle down, and its distance cap.</summary>
    internal const float FallForwardSeconds = 0.08f;
    internal const float MaximumFallForwardMeters = 0.3f;

    internal static CarrierMoveTuning Tuning(ContactActionKind kind) => kind switch
    {
        ContactActionKind.Juke => new(0.40f, 0.75f, 0.10f, 0.80f, 3.0f, 0.30f, 2.1f),
        ContactActionKind.Spin => new(0.50f, 0.95f, 0.14f, 0.72f, 1.5f, 0.40f, 2.1f),
        ContactActionKind.StiffArm => new(0.60f, 0.90f, 0.07f, 0.95f, 0f, 0.20f, 1.75f),
        ContactActionKind.Truck => new(0.45f, 0.85f, 0.12f, 0.90f, 0f, 0.35f, 1.05f),
        ContactActionKind.Dive => new(0.35f, 0.35f, 0f, 1f, 0f, 0f, 0f),
        ContactActionKind.Slide => new(0f, 0f, 0f, 1f, 0f, 0f, 0f),
        ContactActionKind.Hurdle => new(0.50f, 1.10f, 0.14f, 0.97f, 0f, 0.50f, 1.05f),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a carrier move.")
    };

    internal static CarrierMoveAvailability Flag(ContactActionKind kind) => kind switch
    {
        ContactActionKind.Juke => CarrierMoveAvailability.Juke,
        ContactActionKind.Spin => CarrierMoveAvailability.Spin,
        ContactActionKind.StiffArm => CarrierMoveAvailability.StiffArm,
        ContactActionKind.Truck => CarrierMoveAvailability.Truck,
        ContactActionKind.Dive => CarrierMoveAvailability.Dive,
        ContactActionKind.Slide => CarrierMoveAvailability.Slide,
        ContactActionKind.Hurdle => CarrierMoveAvailability.Hurdle,
        _ => CarrierMoveAvailability.None
    };

    internal static int Ticks(float seconds, int rate) => (int)MathF.Round(seconds * rate);

    /// <summary>Moves the carrier in <paramref name="slot"/> may start at <paramref name="tick"/>.</summary>
    /// <param name="skilled">Hurdles exist, and a move that did not fail may run into a different one.</param>
    internal static CarrierMoveAvailability Available(
        int slot, bool slideEligible, ContactStatus status, float balance, float stamina, in CarrierMoveState move,
        long tick, bool skilled = false, float speed = 0f)
    {
        if (status == ContactStatus.Downed ||
            (move.Slot == slot && move.Kind is ContactActionKind.Dive or ContactActionKind.Hurdle && move.IsActive))
        {
            return CarrierMoveAvailability.None;
        }

        CarrierMoveAvailability available = CarrierMoveAvailability.Dive;
        if (stamina >= BurstStaminaThreshold)
        {
            available |= CarrierMoveAvailability.Burst;
        }

        if (slideEligible)
        {
            available |= CarrierMoveAvailability.Slide;
        }

        bool steady = status == ContactStatus.Open && balance >= MinimumMoveBalance && (move.Slot != slot || !move.IsActive);
        bool rested = move.Slot != slot || tick >= move.CooldownUntilTick;
        bool chains = skilled && move.Outcome != CarrierMoveOutcome.Failed && tick >= move.EndTick;
        if (!steady || (!rested && !chains))
        {
            return available;
        }

        foreach (ContactActionKind kind in (ReadOnlySpan<ContactActionKind>)
                 [ContactActionKind.Juke, ContactActionKind.Spin, ContactActionKind.StiffArm, ContactActionKind.Truck])
        {
            if (stamina >= Tuning(kind).StaminaCost && (rested || kind != move.Kind))
            {
                available |= Flag(kind);
            }
        }

        if (skilled && speed >= HurdleMinimumSpeed && stamina >= Tuning(ContactActionKind.Hurdle).StaminaCost &&
            (rested || move.Kind != ContactActionKind.Hurdle))
        {
            available |= CarrierMoveAvailability.Hurdle;
        }

        return available;
    }

    /// <summary>The planar travel direction a move commits to: velocity when moving, otherwise facing.</summary>
    internal static Vector2 TravelDirection(in PlayerSnapshot carrier)
    {
        var velocity = new Vector2(carrier.VelocityMetersPerSecond.X, carrier.VelocityMetersPerSecond.Y);
        float speed = velocity.Length();
        return speed > 0.5f
            ? velocity / speed
            : new Vector2((float)SimMath.Cos(carrier.HeadingRadians), (float)SimMath.Sin(carrier.HeadingRadians));
    }

    /// <summary>
    /// Picks the cut side: an explicit sign wins, otherwise cut away from the nearest opponent ahead (ties and an
    /// empty field go right, in field-relative travel frame) so the result is stable.
    /// </summary>
    internal static float ResolveSide(float requested, Vector2 direction, in PlayerSnapshot carrier,
        IReadOnlyList<PlayerSnapshot> players)
    {
        if (requested != 0)
        {
            return MathF.Sign(requested);
        }

        var right = new Vector2(direction.Y, -direction.X);
        float best = float.MaxValue;
        float side = 1;
        foreach (PlayerSnapshot other in players)
        {
            if (other.TeamId == carrier.TeamId)
            {
                continue;
            }

            Vector2 offset = new(other.PositionMeters.X - carrier.PositionMeters.X,
                other.PositionMeters.Y - carrier.PositionMeters.Y);
            float distance = offset.LengthSquared();
            if (Vector2.Dot(offset, direction) > -0.5f && distance < best)
            {
                best = distance;
                side = Vector2.Dot(offset, right) > 0 ? -1 : 1;
            }
        }

        return side;
    }

    /// <summary>Applies a move's start impulse to the carrier's proposed pose for this tick.</summary>
    internal static PlayerSnapshot Begin(ContactActionKind kind, in PlayerSnapshot previous, in PlayerSnapshot proposed,
        Vector2 direction, float side, float maximumSpeed, bool wrapped, float stepSeconds)
    {
        var velocity = new Vector2(previous.VelocityMetersPerSecond.X, previous.VelocityMetersPerSecond.Y);
        float speed = velocity.Length();
        double heading = proposed.HeadingRadians;
        Vector2 next;
        switch (kind)
        {
            case ContactActionKind.Dive:
                float lunge = MathF.Min(MathF.Max(DiveMinimumSpeed, speed + DiveSpeedBonus), maximumSpeed);
                next = direction * (wrapped ? lunge * 0.5f : lunge);
                heading = SimMath.Atan2((double)direction.Y, direction.X);
                break;
            case ContactActionKind.Slide:
                // The slide's own motion is presentation only: the carrier is down where it begins.
                return proposed;
            default:
                CarrierMoveTuning tuning = Tuning(kind);
                var right = new Vector2(direction.Y, -direction.X);
                next = direction * (speed * tuning.SpeedRetention) + right * (side * tuning.LateralSpeed);
                float length = next.Length();
                if (length > maximumSpeed)
                {
                    next *= maximumSpeed / length;
                }

                break;
        }

        return Pose(previous, next, heading, stepSeconds);
    }

    /// <summary>Continues a man in the air: input is ignored and he slows along the line he left the ground on.</summary>
    internal static PlayerSnapshot Glide(in PlayerSnapshot previous, Vector2 direction, float stepSeconds,
        float decelerationPerSecond = DiveDecelerationPerSecond)
    {
        var velocity = new Vector2(previous.VelocityMetersPerSecond.X, previous.VelocityMetersPerSecond.Y);
        float speed = MathF.Max(0, Vector2.Dot(velocity, direction) - decelerationPerSecond * stepSeconds);
        return Pose(previous, direction * speed, SimMath.Atan2((double)direction.Y, direction.X), stepSeconds);
    }

    /// <summary>Forward lean of a tackled carrier, in meters along <paramref name="attackSign"/>.</summary>
    internal static float FallForwardMeters(in PlayerSnapshot beforeContact, int attackSign, ContactAttributes carrier)
    {
        float forwardSpeed = beforeContact.VelocityMetersPerSecond.X * attackSign;
        if (forwardSpeed <= 0.5f)
        {
            return 0;
        }

        return MathF.Min(forwardSpeed * FallForwardSeconds * (0.6f + 0.4f * carrier.Strength), MaximumFallForwardMeters);
    }

    /// <summary>
    /// Probability that a move inside its window defeats one tackle attempt. Zero outside the move's approach gate:
    /// a juke into a tackler behind or a truck into a side hit still fails and is punished.
    /// </summary>
    /// <param name="diving">The tackler has left his feet for the carrier's legs.</param>
    internal static float CounterChance(ContactActionKind kind, in ContactBody carrier, in ContactBody tackler,
        float approachAngleRadians, int ticksSinceStart, int windowTicks, bool diving = false)
    {
        CarrierMoveTuning tuning = Tuning(kind);
        if (approachAngleRadians > tuning.MaximumApproachAngleRadians)
        {
            return 0;
        }

        ContactAttributes c = carrier.Attributes;
        ContactAttributes t = tackler.Attributes;
        float massRatio = carrier.MassKilograms / MathF.Max(tackler.MassKilograms, 1);
        float carrierSpeed = new Vector2(carrier.VelocityMetersPerSecond.X, carrier.VelocityMetersPerSecond.Y).Length();
        float baseChance = kind switch
        {
            ContactActionKind.Juke => 0.25f + 0.40f * c.Balance - 0.30f * (t.Anticipation - 0.5f) -
                0.20f * (t.TackleTechnique - 0.5f),
            ContactActionKind.Spin => 0.20f + 0.35f * c.Balance + 0.15f * c.ContactStability -
                0.25f * (t.Anticipation - 0.5f) - 0.25f * (t.Grip - 0.5f),
            ContactActionKind.StiffArm => 0.20f + 0.50f * c.Strength - 0.35f * (t.TackleTechnique - 0.5f) +
                0.20f * (massRatio - 1),
            ContactActionKind.Truck => 0.10f + 0.40f * c.Strength + 0.35f * (massRatio - 1) +
                0.03f * carrierSpeed - 0.25f * (t.TackleTechnique - 0.5f),
            // Over a man at his knees, or into the chest of one who is standing.
            ContactActionKind.Hurdle => diving || tackler.Balance < HurdleLowBalance
                ? 0.35f + 0.45f * c.Balance - 0.20f * (t.Anticipation - 0.5f)
                : 0.02f + 0.08f * c.Balance,
            _ => 0
        };

        // Too late (the tackler is already in the hit) or stale (the window is nearly spent) moves lose sharpness.
        float phase = windowTicks <= 0 ? 1 : ticksSinceStart / (float)windowTicks;
        float timing = phase < 0.1f ? 0.55f : phase <= 0.6f ? 1f : 1f - 0.5f * ((phase - 0.6f) / 0.4f);
        return Math.Clamp(baseChance * Math.Clamp(timing, 0.5f, 1f), 0.05f, 0.85f);
    }

    private static PlayerSnapshot Pose(in PlayerSnapshot previous, Vector2 velocity, double heading, float stepSeconds) =>
        new(previous.EntityId, previous.PlayerId, previous.TeamId,
            previous.PositionMeters + new Vector3(velocity * stepSeconds, 0), new Vector3(velocity, 0),
            FieldCoordinates.NormalizeHeadingRadians(heading));
}
