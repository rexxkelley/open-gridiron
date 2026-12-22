// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

internal enum TackleFamily { Wrap, Drive, LowWrap, Side, RearDrag, Hit, Dive, Shoestring, Strip }

internal enum ContactHeight { Low, Mid, High }

/// <summary>Where the hit lands on the carrier, in 45 degree sectors around his direction of travel.</summary>
internal enum ImpactDirection { Front, FrontLeft, Left, RearLeft, Rear, RearRight, Right, FrontRight }

/// <summary>How a committed down reads: the direction and order in which the pair loses its feet.</summary>
internal enum TackleFinish
{
    DriveBack, FallForward, SideRoll, RearDrag, LowCollapse, TwistDown, Stonewall, DefenderUnder, SoloFall, Gang
}

internal enum TackleMissKind { Inside, Outside, Overrun, Dive, ArmSlip, BrokenWrap }

internal enum TackleEscape
{
    PowerThrough, ShrugOffLeft, ShrugOffRight, SpinOutLeft, SpinOutRight, HighStep, ArmTackle, StiffArmLeft, StiffArmRight
}

/// <summary>What another defender does once the first has contact.</summary>
internal enum AssistRole { HighWrap, LowWrap, SideDrive, RearPush, LegCollect, Strip, LatePile, Failed }

/// <summary>One body as the presentation knows it at contact. Velocities are Godot world space, on the ground plane.</summary>
internal readonly record struct TackleAthlete(Vector3 Position, Vector3 Velocity, Vector3 Forward, float Mass,
    float Height, float Strength, float Balance, float Skill)
{
    public float Speed => new Vector2(Velocity.X, Velocity.Z).Length();
}

/// <summary>
/// Everything the choice of a tackle reads. Built from committed snapshots only, so the same play always presents the
/// same way; nothing here is written back.
/// </summary>
internal readonly record struct TackleFacts(TackleAthlete Carrier, TackleAthlete Tackler, TackleOutcome Outcome,
    bool BallLeft, int BodiesInContact, bool Stumbling, ulong Seed)
{
    /// <summary>Unit direction of the carrier's travel, or his facing when he is nearly still.</summary>
    public Vector3 Travel => Carrier.Speed > 0.6f ? TackleSelection.Flat(Carrier.Velocity).Normalized()
        : TackleSelection.Flat(Carrier.Forward).Normalized();

    /// <summary>Signed angle from the carrier's travel to the tackler, positive on the carrier's left.</summary>
    public float Bearing => TackleSelection.SignedAngle(Travel, TackleSelection.Flat(Tackler.Position - Carrier.Position));

    public float Distance => TackleSelection.Flat(Tackler.Position - Carrier.Position).Length();

    private Vector3 Normal
    {
        get
        {
            Vector3 across = TackleSelection.Flat(Carrier.Position - Tackler.Position);
            return across.LengthSquared() > 1e-4f ? across.Normalized() : -Travel;
        }
    }

    /// <summary>Approach speed along the line between the bodies.</summary>
    public float Closing => MathF.Max(0f, (TackleSelection.Flat(Tackler.Velocity) - TackleSelection.Flat(Carrier.Velocity)).Dot(Normal));

    /// <summary>Relative speed across that line: high means a glancing or arm tackle.</summary>
    public float Tangential
    {
        get
        {
            Vector3 relative = TackleSelection.Flat(Tackler.Velocity) - TackleSelection.Flat(Carrier.Velocity);
            return (relative - Normal * relative.Dot(Normal)).Length();
        }
    }

    /// <summary>The pair's velocity once both bodies move as one.</summary>
    public Vector3 CommonVelocity => (TackleSelection.Flat(Carrier.Velocity) * Carrier.Mass +
        TackleSelection.Flat(Tackler.Velocity) * Tackler.Mass) / MathF.Max(1f, Carrier.Mass + Tackler.Mass);

    /// <summary>0..1.4: closing momentum against the carrier's mass, the number that scales reactions and sound.</summary>
    public float Intensity => Mathf.Clamp(Closing * Tackler.Mass / MathF.Max(40f, Carrier.Mass) / 8f, 0.05f, 1.4f);
}

/// <summary>The presentation plan for one tackler. Pure data; the solver and clips read it.</summary>
internal readonly record struct TacklePlan(TackleFamily Family, ContactHeight Height, bool LeftShoulder,
    ImpactDirection Direction, float Intensity, float EngageSeconds)
{
    public bool Grips => Family != TackleFamily.Hit;
}

/// <summary>
/// Contextual, deterministic tackle selection. Weights come from geometry, momentum, build and ratings; a seeded hash
/// picks among the plausible candidates so repeated situations vary without ever consulting a clock or shared random
/// stream. It chooses how a committed result looks, never what the result is.
/// </summary>
internal static class TackleSelection
{
    public static Vector3 Flat(Vector3 value) => new(value.X, 0f, value.Z);

    /// <summary>Signed ground-plane angle; positive turns toward a Godot model's left (+X when it faces +Z).</summary>
    public static float SignedAngle(Vector3 from, Vector3 to)
    {
        if (from.LengthSquared() < 1e-6f || to.LengthSquared() < 1e-6f)
        {
            return 0f;
        }

        return Mathf.Atan2(from.Z * to.X - from.X * to.Z, from.X * to.X + from.Z * to.Z);
    }

    public static ImpactDirection Classify(float bearingRadians)
    {
        int sector = Mathf.PosMod(Mathf.RoundToInt(bearingRadians / (Mathf.Pi / 4f)), 8);
        return (ImpactDirection)sector;
    }

    /// <summary>
    /// Relative strength and tackling technique by position group, 0..1. The committed snapshot carries neither; these
    /// only shade how a result looks.
    /// </summary>
    public static (float Strength, float Skill) RoleStrength(string? role) => role switch
    {
        "C" or "G" or "T" or "OL" => (0.90f, 0.30f),
        "DT" or "DL" or "NT" => (0.88f, 0.66f),
        "DE" => (0.84f, 0.76f),
        "LB" => (0.84f, 0.84f),
        "TE" or "FB" => (0.80f, 0.42f),
        "RB" => (0.72f, 0.40f),
        "S" => (0.76f, 0.85f),
        "CB" => (0.64f, 0.80f),
        "WR" or "KR" or "PR" => (0.58f, 0.45f),
        "QB" or "K" or "P" => (0.52f, 0.20f),
        _ => (0.70f, 0.60f)
    };

    /// <summary>A repeatable 0..1 value for one decision about one pair on one tick.</summary>
    public static float Roll(ulong seed, int salt)
    {
        ulong z = seed + 0x9E3779B97F4A7C15UL * (ulong)(salt + 1);
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return (z >> 40) / (float)(1 << 24);
    }

    public static ulong Seed(MatchSnapshot snapshot, PlayerId tackler, PlayerId carrier) => unchecked(
        (ulong)snapshot.MatchId.Value * 0x100000001B3UL ^ (ulong)snapshot.Tick.Value * 0x9E3779B1UL ^
        (ulong)tackler.Value << 32 ^ (ulong)carrier.Value << 20);

    public static TacklePlan Plan(in TackleFacts facts)
    {
        float bearing = MathF.Abs(facts.Bearing);
        float front = Smooth(1.45f, 0.35f, bearing);
        float rear = Smooth(1.75f, 2.45f, bearing);
        float side = Mathf.Clamp(1f - front - rear, 0f, 1f);
        float closing = Smooth(3f, 7.5f, facts.Closing);
        float reach = Smooth(0.95f, 1.5f, facts.Distance);
        float size = facts.Tackler.Mass / MathF.Max(40f, facts.Carrier.Mass);
        float outsized = Smooth(1.0f, 0.78f, size);
        float glancing = Smooth(2.5f, 6f, facts.Tangential) * (1f - closing);
        bool holds = facts.Outcome is TackleOutcome.Wrapped or TackleOutcome.DraggingCarrier or TackleOutcome.Completed or
            TackleOutcome.Assisted;
        bool loose = facts.Outcome is TackleOutcome.Glancing or TackleOutcome.CarrierStumbled or TackleOutcome.BrokenByCarrier;

        Span<float> weight = stackalloc float[9];
        weight[(int)TackleFamily.Wrap] = (0.35f + 0.65f * front) * (1.1f - 0.7f * closing) * (1f - 0.6f * outsized) * (1f - rear);
        weight[(int)TackleFamily.Drive] = front * closing * (0.4f + 0.8f * facts.Tackler.Strength) * Smooth(0.75f, 1.05f, size) * 1.5f;
        weight[(int)TackleFamily.LowWrap] = (1f - rear) * (0.18f + 1.3f * outsized) * (1f - 0.4f * side);
        weight[(int)TackleFamily.Side] = side * 1.5f * (1f - 0.35f * outsized);
        weight[(int)TackleFamily.RearDrag] = rear * (1.25f - 0.8f * reach) * Smooth(1.6f, 1.25f, facts.Distance);
        weight[(int)TackleFamily.Dive] = (rear + 0.55f * side) * reach * 1.1f;
        weight[(int)TackleFamily.Shoestring] = loose ? rear * reach * 2.2f : rear * reach * 0.12f;
        weight[(int)TackleFamily.Hit] = loose ? (0.35f + glancing + 0.5f * side) * (1f - rear) * 1.6f : 0f;
        // Going for the ball needs a hand free: only from behind or beside, held, and not at full speed.
        weight[(int)TackleFamily.Strip] = holds && facts.BodiesInContact > 0 ? (side + rear) * 0.35f : (side + rear) * 0.06f;
        if (facts.Outcome == TackleOutcome.Missed)
        {
            weight[(int)TackleFamily.Hit] = 0f;
            // Out of reach and beaten, he leaves his feet.
            weight[(int)TackleFamily.Dive] += (1f - front) * reach * 2f;
        }

        TackleFamily family = (TackleFamily)Choose(weight, Roll(facts.Seed, 1));
        return new TacklePlan(family, HeightOf(facts, family), LeftShoulder(facts), Classify(facts.Bearing), facts.Intensity,
            EngageSeconds(facts, family));
    }

    public static ContactHeight HeightOf(in TackleFacts facts, TackleFamily family) => family switch
    {
        TackleFamily.LowWrap or TackleFamily.Dive or TackleFamily.Shoestring => ContactHeight.Low,
        TackleFamily.Hit or TackleFamily.Drive => facts.Tackler.Height * 0.98f > facts.Carrier.Height ||
            Roll(facts.Seed, 2) < 0.3f ? ContactHeight.High : ContactHeight.Mid,
        _ => ContactHeight.Mid
    };

    /// <summary>
    /// The shoulder that keeps the tackler's head on the carrier's near side: he hits with the shoulder on the side
    /// the runner is crossing toward, and squares up on either when the runner comes straight at him.
    /// </summary>
    public static bool LeftShoulder(in TackleFacts facts)
    {
        Vector3 facing = Flat(facts.Carrier.Position - facts.Tackler.Position);
        float crossing = SignedAngle(facing, Flat(facts.Carrier.Velocity) - Flat(facts.Tackler.Velocity) * 0.25f);
        float across = facts.Carrier.Speed * MathF.Sin(crossing);
        return MathF.Abs(across) > 0.8f ? across > 0f : Roll(facts.Seed, 3) < 0.5f;
    }

    /// <summary>
    /// How long both athletes fight for their feet between contact and the fall. An even, squared-up pair stalls; a big
    /// collision, a mismatch or a carrier already off balance ends quickly.
    /// </summary>
    public static float EngageSeconds(in TackleFacts facts, TackleFamily family)
    {
        float mismatch = MathF.Abs(facts.Tackler.Mass * (0.5f + facts.Tackler.Strength) /
            MathF.Max(1f, facts.Carrier.Mass * (0.5f + facts.Carrier.Strength)) - 1f);
        float fight = 0.36f - 0.17f * Smooth(0.35f, 1.1f, facts.Intensity) - 0.08f * Mathf.Clamp(mismatch * 2f, 0f, 1f);
        fight *= 0.55f + 0.45f * facts.Carrier.Balance;
        fight += 0.05f * (Roll(facts.Seed, 4) - 0.5f);
        fight += family switch
        {
            TackleFamily.RearDrag => 0.10f,
            TackleFamily.LowWrap or TackleFamily.Dive => -0.08f,
            TackleFamily.Shoestring => -0.04f,
            _ => 0f
        };
        return Mathf.Clamp(fight, 0.10f, 0.46f);
    }

    /// <summary>
    /// The fall that the pair's combined momentum supports at the moment balance is lost. <paramref name="common"/> is
    /// their shared velocity, which after a live wrap may be far from where the tackle began.
    /// </summary>
    public static (TackleFinish Finish, bool Left) Finish(in TackleFacts facts, in TacklePlan plan, Vector3 common)
    {
        float along = common.Dot(facts.Travel);
        float bearing = MathF.Abs(facts.Bearing);
        bool left = facts.Bearing > 0f;
        float roll = Roll(facts.Seed, 5);
        if (plan.Family == TackleFamily.Shoestring || plan.Height == ContactHeight.Low && plan.Family != TackleFamily.Dive)
        {
            return (along > 3.2f && roll < 0.55f ? TackleFinish.FallForward : TackleFinish.LowCollapse, left);
        }

        if (bearing > 2.0f)
        {
            return (along > 4.5f && roll < 0.35f ? TackleFinish.FallForward : TackleFinish.RearDrag, left);
        }

        if (bearing > 0.95f)
        {
            return (roll < 0.62f ? TackleFinish.SideRoll : TackleFinish.TwistDown, left);
        }

        if (along < -0.35f || along < 0.4f && facts.Intensity > 0.75f)
        {
            return (TackleFinish.DriveBack, left);
        }

        if (along > 1.6f)
        {
            return (facts.Carrier.Mass > facts.Tackler.Mass * 1.08f && roll < 0.7f || roll < 0.3f
                ? TackleFinish.DefenderUnder : TackleFinish.FallForward, left);
        }

        return (roll < 0.4f ? TackleFinish.TwistDown : TackleFinish.Stonewall, left);
    }

    public static TackleMissKind Miss(in TackleFacts facts, bool dived)
    {
        if (dived)
        {
            return TackleMissKind.Dive;
        }

        if (facts.Tangential < 1.6f && facts.Tackler.Speed > 5.5f)
        {
            return TackleMissKind.Overrun;
        }

        if (facts.Distance < 0.95f && Roll(facts.Seed, 6) < 0.6f)
        {
            return TackleMissKind.ArmSlip;
        }

        // Inside is toward the tackler's own right hand, where the runner cut back across his face.
        Vector3 facing = Flat(facts.Tackler.Forward);
        return SignedAngle(facing, Flat(facts.Carrier.Position + facts.Carrier.Velocity * 0.15f - facts.Tackler.Position)) < 0f
            ? TackleMissKind.Inside : TackleMissKind.Outside;
    }

    /// <summary>How a carrier who beat the tackle got free of it.</summary>
    public static TackleEscape Escape(in TackleFacts facts, in TacklePlan plan)
    {
        bool left = facts.Bearing > 0f;
        float bearing = MathF.Abs(facts.Bearing);
        if (plan.Height == ContactHeight.Low)
        {
            return TackleEscape.HighStep;
        }

        Span<float> weight = stackalloc float[4];
        float strong = Smooth(0.92f, 1.2f, facts.Carrier.Mass / MathF.Max(40f, facts.Tackler.Mass));
        weight[0] = Smooth(1.4f, 0.4f, bearing) * (0.3f + strong);
        weight[1] = 0.35f + 0.5f * Smooth(0.5f, 1.4f, bearing);
        weight[2] = facts.Carrier.Speed > 2f ? 0.35f * (1.2f - strong) : 0f;
        // The free arm can only fend off a tackler on its own side.
        weight[3] = left != facts.BallLeft && bearing is > 0.35f and < 2f ? 0.6f : 0f;
        return Choose(weight, Roll(facts.Seed, 7)) switch
        {
            0 => TackleEscape.PowerThrough,
            1 => bearing > 1.6f ? TackleEscape.ArmTackle : left ? TackleEscape.ShrugOffLeft : TackleEscape.ShrugOffRight,
            2 => left ? TackleEscape.SpinOutRight : TackleEscape.SpinOutLeft,
            _ => left ? TackleEscape.StiffArmLeft : TackleEscape.StiffArmRight
        };
    }

    /// <summary>
    /// The part a further defender plays, given what is already held. <paramref name="lowTaken"/> and
    /// <paramref name="highTaken"/> keep two defenders off the same space.
    /// </summary>
    public static AssistRole Assist(in TackleFacts facts, bool lowTaken, bool highTaken, bool down)
    {
        if (down)
        {
            return AssistRole.LatePile;
        }

        float bearing = MathF.Abs(facts.Bearing);
        float roll = Roll(facts.Seed, 8);
        if (facts.Distance > 1.5f || facts.Tackler.Balance < 0.4f)
        {
            return AssistRole.Failed;
        }

        if (bearing > 2.2f)
        {
            return !lowTaken && roll < 0.45f ? AssistRole.LegCollect : roll < 0.7f ? AssistRole.RearPush : AssistRole.Strip;
        }

        if (!lowTaken && (highTaken || roll < 0.4f))
        {
            return AssistRole.LowWrap;
        }

        if (!highTaken)
        {
            return AssistRole.HighWrap;
        }

        return roll < 0.6f ? AssistRole.SideDrive : AssistRole.Strip;
    }

    /// <summary>Index of the weighted choice at <paramref name="roll"/>; the first positive weight when all else fails.</summary>
    public static int Choose(ReadOnlySpan<float> weights, float roll)
    {
        float total = 0f;
        foreach (float weight in weights)
        {
            total += float.IsFinite(weight) ? MathF.Max(0f, weight) : 0f;
        }

        if (total <= 0f)
        {
            return 0;
        }

        float at = Mathf.Clamp(roll, 0f, 0.999999f) * total;
        int last = 0;
        for (int i = 0; i < weights.Length; i++)
        {
            float weight = float.IsFinite(weights[i]) ? MathF.Max(0f, weights[i]) : 0f;
            if (weight <= 0f)
            {
                continue;
            }

            last = i;
            if (at < weight)
            {
                return i;
            }

            at -= weight;
        }

        return last;
    }

    /// <summary>Smoothstep that also runs downhill when <paramref name="from"/> is above <paramref name="to"/>.</summary>
    internal static float Smooth(float from, float to, float value)
    {
        float t = Mathf.Clamp((value - from) / (to - from), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
