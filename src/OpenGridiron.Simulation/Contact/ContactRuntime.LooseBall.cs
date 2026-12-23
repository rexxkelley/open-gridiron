// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;

namespace OpenGridiron.Simulation.Contact;

/// <summary>
/// A ball on the ground in a play with <see cref="PlayOptions.SkilledMovement"/>. A man reads where it will be, commits to
/// one way of getting it and finds out when his hands arrive; it may have bounced elsewhere. Two men on it at once is a
/// pile, and the pile takes a moment to decide. The ball stays loose until somebody has it.
/// </summary>
internal sealed partial class ContactRuntime
{
    private const int MaximumOnTheBall = 3;
    private const int MaximumPerTeam = 2;
    private const int MaximumTries = 4;
    // An opponent this close to a man on the ground with the ball has him down.
    private const float TouchMeters = 1.0f;

    // A second man comes at it from beyond the first one's shoulders.
    private const float JoinMeters = 1.10f;

    private readonly Vector3[] _ballPath = new Vector3[LooseBall.PathTicks + 1];
    private LooseBallSnapshot? _loose;
    // On the turf with a hand on it: nobody blocks, tackles or shoves him, and he goes nowhere.
    private uint _onTheBall;
    private bool _covered;

    private bool OnTheBall(int slot) => (_onTheBall & (1u << slot)) != 0;

    private long Scaled(int ticksAtSixty) => Math.Max(1L, (long)ticksAtSixty * rate / 60);

    private double LooseRoll(int slot, long tick, int salt) =>
        new SplitMix64(options.Seed ^ 0x4C4F4F53454241UL ^ ((ulong)tick << 24) ^ ((ulong)salt << 12) ^ (ulong)slot).NextUnitInterval();

    private static int TicksOf(RecoveryTechnique technique) => technique switch
    {
        RecoveryTechnique.Kneel or RecoveryTechnique.Reach => 11,
        RecoveryTechnique.Scoop => 13,
        RecoveryTechnique.Slide => 16,
        _ => 15
    };

    /// <summary>Metres from the middle of him to his hands when they get there.</summary>
    private static float ReachOf(RecoveryTechnique technique) => technique switch
    {
        RecoveryTechnique.Dive => 0.95f,
        RecoveryTechnique.Reach => 0.70f,
        RecoveryTechnique.Slide => 0.55f,
        RecoveryTechnique.Fall => 0.45f,
        _ => 0.35f
    };

    private static float ChanceOf(RecoveryTechnique technique) => technique switch
    {
        RecoveryTechnique.Fall => 0.92f,
        RecoveryTechnique.Kneel => 0.90f,
        RecoveryTechnique.Slide => 0.86f,
        RecoveryTechnique.Scoop => 0.82f,
        RecoveryTechnique.Dive => 0.74f,
        _ => 0.68f
    };

    /// <summary>Carries everybody who has committed to the ball through his go at it, before anybody meets anybody.</summary>
    private void CarryRecoveries(ContactState state, MatchSnapshot previous, PlayerSnapshot[] players, ContactStatus[] statuses,
        List<WrapState> wraps, SimulationTick tick)
    {
        _loose = state.Projection.LooseBall;
        _onTheBall = 0;
        _covered = false;
        if (_loose is null)
        {
            return;
        }

        foreach (RecoverySnapshot attempt in _loose.Attempts)
        {
            int slot = SlotOf(attempt.Player);
            PlayerSnapshot before = previous.Players[slot];
            if (attempt.Phase == RecoveryPhase.Going && statuses[slot] is ContactStatus.Open or ContactStatus.Stumbled)
            {
                players[slot] = Commit(attempt.AimMeters, attempt.ReachMeters, attempt.HandsTick, attempt.Bearing,
                    attempt.Technique == RecoveryTechnique.Scoop, before, slot, tick);
            }
            else if (attempt.Grounds && attempt.Phase is RecoveryPhase.Contested ||
                attempt.Grounds && attempt.Phase is RecoveryPhase.Secured && state.Ball.Owner == attempt.Player)
            {
                _onTheBall |= 1u << slot;
                Vector3 velocity = before.VelocityMetersPerSecond * 0.84f;
                players[slot] = new PlayerSnapshot(before.EntityId, before.PlayerId, before.TeamId,
                    before.PositionMeters + velocity * _dt, velocity, before.HeadingRadians);
                if (attempt.Phase == RecoveryPhase.Secured && scrimmage.HasValue && (_loose.DecidedTick is not null ||
                    tick.Value >= attempt.HandsTick.Value + Scaled(22) || RivalWithin(previous.Players, statuses, slot, before.PositionMeters) < TouchMeters))
                {
                    // Touched, or curled up round it with no thought of getting up.
                    statuses[slot] = ContactStatus.Downed;
                    int wrap = IndexOfCarrierWrap(wraps, slot);
                    if (wrap >= 0)
                    {
                        wraps.RemoveAt(wrap);
                    }

                    _covered = true;
                }
            }
        }

        // Nobody shoves a man on the ball, so nobody may stand in him either.
        for (int other = 0; other < roster.Length && _onTheBall != 0; other++)
        {
            if (OnTheBall(other) || statuses[other] is not (ContactStatus.Open or ContactStatus.Stumbled) || Tries(other))
            {
                continue;
            }

            for (int down = 0; down < roster.Length; down++)
            {
                Vector2 off = OnTheBall(down) ? Planar(players[other].PositionMeters - players[down].PositionMeters) : new Vector2(9f, 0f);
                float gap = off.Length();
                if (gap is < 0.72f and > 0.01f)
                {
                    float room = MathF.Min(0.72f - gap, 1.8f * _dt);
                    players[other] = WithPose(players[other], players[other].PositionMeters + new Vector3(off * (room / gap), 0f), players[other].VelocityMetersPerSecond * 0.9f);
                }
            }
        }

        bool Tries(int slot)
        {
            foreach (RecoverySnapshot attempt in _loose.Attempts)
            {
                if (attempt.Player.Value == slot + 1 && attempt.Phase == RecoveryPhase.Going)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>His last steps and the way down: to where his hands meet the ball he expects, facing it.</summary>
    private PlayerSnapshot Commit(Vector3 aim, float reach, SimulationTick lands, float bearing, bool keepsGoing, PlayerSnapshot before, int slot, SimulationTick tick)
    {
        var way = new Vector2((float)SimMath.Cos(bearing), (float)SimMath.Sin(bearing));
        Vector2 spot = Planar(aim) - way * reach;
        float seconds = MathF.Max(1f, lands.Value - tick.Value + 1) * _dt;
        Vector2 going = Planar(before.VelocityMetersPerSecond);
        Vector2 wanted = (spot - Planar(before.PositionMeters)) / seconds;
        if (keepsGoing && Vector2.Dot(wanted, way) < 2.2f)
        {
            // He does not stop over it.
            wanted += way * (2.2f - Vector2.Dot(wanted, way)) * 0.5f;
        }

        // The body cannot do what the legs did not.
        float step = 34f * _dt, cap = MathF.Min(roster[slot].PhysicalProperties.MaxSprintSpeedMetersPerSecond, going.Length() + 1.8f);
        Vector2 change = wanted - going;
        going += change.Length() > step ? change * (step / change.Length()) : change;
        going *= going.Length() > cap ? cap / going.Length() : 1f;
        double turn = Math.IEEERemainder(bearing - before.HeadingRadians, Math.Tau);
        double heading = FieldCoordinates.NormalizeHeadingRadians(before.HeadingRadians + Math.Clamp(turn, -9f * _dt, 9f * _dt));
        var velocity = new Vector3(going, 0f);
        return new PlayerSnapshot(before.EntityId, before.PlayerId, before.TeamId, before.PositionMeters + velocity * _dt, velocity, heading);
    }

    /// <summary>How near the nearest opponent on his feet is.</summary>
    private float RivalWithin(IReadOnlyList<PlayerSnapshot> players, ContactStatus[] statuses, int slot, Vector3 point)
    {
        float nearest = float.MaxValue;
        for (int other = 0; other < roster.Length; other++)
        {
            if (players[other].TeamId != players[slot].TeamId && statuses[other] is not (ContactStatus.Floored or ContactStatus.Downed))
            {
                nearest = MathF.Min(nearest, Vector2.Distance(Planar(players[other].PositionMeters), Planar(point)));
            }
        }

        return nearest;
    }

    /// <summary>Hands that arrive, a pile that is decided and men who go for it, in that order.</summary>
    /// <returns>Where the ball is after all of that, and who has it if anybody.</returns>
    private (BallSnapshot Ball, int Winner) Scramble(in BallStep step, PlayerSnapshot[] players, ContactStatus[] statuses, float[] balances,
        ReadOnlySpan<ContactIntent> intents, SimulationTick tick)
    {
        BallSnapshot ball = step.Ball;
        LooseBallSnapshot loose = _loose is { } known && !known.Attempts.Any(static a => a.Phase == RecoveryPhase.Secured) ? known : new LooseBallSnapshot(tick, []);
        List<RecoverySnapshot> attempts = [.. loose.Attempts];
        long decided = loose.DecidedTick?.Value ?? -1;
        int winner = -1;
        for (int i = 0; i < attempts.Count && winner < 0; i++)
        {
            RecoverySnapshot attempt = attempts[i];
            int slot = SlotOf(attempt.Player);
            if (attempt.Phase != RecoveryPhase.Going)
            {
                continue;
            }

            if (statuses[slot] is not (ContactStatus.Open or ContactStatus.Stumbled))
            {
                attempts[i] = Miss(attempt, RecoveryMiss.Contact, players, statuses, balances);
                continue;
            }

            if (tick.Value < attempt.HandsTick.Value)
            {
                continue;
            }

            var way = new Vector2((float)SimMath.Cos(attempt.Bearing), (float)SimMath.Sin(attempt.Bearing));
            Vector2 hands = Planar(players[slot].PositionMeters) + way * attempt.ReachMeters;
            float gap = Vector2.Distance(hands, Planar(ball.PositionMeters));
            if (decided >= 0)
            {
                attempts[i] = gap < 0.85f && attempt.Grounds ? attempt with { Phase = RecoveryPhase.Contested }
                    : Miss(attempt, RecoveryMiss.Late, players, statuses, balances);
                continue;
            }

            float height = attempt.Grounds ? 0.55f : 1.15f;
            if (gap > (attempt.Technique == RecoveryTechnique.Dive ? 0.55f : 0.48f) || ball.PositionMeters.Z > height ||
                scrimmage.HasValue && IsOutsideField(players[slot].PositionMeters, fieldBounds!.Value))
            {
                bool hopped = ball.PositionMeters.Z > 0.25f || MathF.Abs(ball.VelocityMetersPerSecond.Z) > 0.8f;
                attempts[i] = Miss(attempt, hopped ? RecoveryMiss.Bounce : RecoveryMiss.Overrun, players, statuses, balances);
                continue;
            }

            float rival = RivalWithin(players, statuses, slot, ball.PositionMeters);
            bool jostled = rival < 0.95f;
            float pace = Vector2.Distance(Planar(ball.VelocityMetersPerSecond), Planar(players[slot].VelocityMetersPerSecond));
            float chance = Math.Clamp((ChanceOf(attempt.Technique) - 0.02f * pace) *
                (0.74f + 0.2f * _attributes[slot].Grip + 0.2f * _attributes[slot].BallSecurity) * (0.75f + 0.25f * balances[slot]) *
                (!jostled ? 1f : attempt.Technique == RecoveryTechnique.Scoop ? 0.55f : 0.82f), 0.05f, 0.97f);
            if (LooseRoll(slot, tick.Value, 1) >= chance)
            {
                // Off his hands, mostly the way he was going.
                float hard = (float)LooseRoll(slot, tick.Value, 2), across = (float)LooseRoll(slot, tick.Value, 3) - 0.5f;
                Vector2 off = way * (1.0f + 2.2f * hard) + new Vector2(-way.Y, way.X) * (across * 3.4f);
                ball = ball with
                {
                    PositionMeters = ball.PositionMeters with { Z = MathF.Max(ball.PositionMeters.Z, _ball.RadiusMeters + 0.05f) },
                    VelocityMetersPerSecond = new Vector3(off, 1.0f + 1.3f * hard),
                    AngularVelocityRadiansPerSecond = new Vector3(-way.Y, way.X, 0f) * (3f + 4f * hard),
                    Phase = BallPhase.Loose
                };
                attempts[i] = Miss(attempt, jostled ? RecoveryMiss.Contact : RecoveryMiss.Bobble, players, statuses, balances);
                continue;
            }

            if (attempt.Grounds && (rival < 0.85f || attempts.Exists(other => other.Phase == RecoveryPhase.Going && other.Grounds &&
                TeamOf(other.Player) != TeamOf(attempt.Player) && other.HandsTick.Value - tick.Value <= Scaled(16) &&
                Vector2.Distance(Planar(other.AimMeters), Planar(ball.PositionMeters)) < 1.1f)))
            {
                attempts[i] = attempt with { Phase = RecoveryPhase.Contested };
                decided = tick.Value + Scaled(26 + (int)(34 * LooseRoll(slot, tick.Value, 4)));
                continue;
            }

            attempts[i] = attempt with { Phase = RecoveryPhase.Secured };
            winner = slot;
        }

        if (decided >= 0 && winner < 0)
        {
            int holder = attempts.FindIndex(static a => a.Phase == RecoveryPhase.Contested);
            RecoverySnapshot first = attempts[holder];
            ball = ball with
            {
                PositionMeters = (players[SlotOf(first.Player)].PositionMeters + new Vector3((float)SimMath.Cos(first.Bearing),
                    (float)SimMath.Sin(first.Bearing), 0f) * first.ReachMeters) with
                { Z = _ball.RadiusMeters },
                VelocityMetersPerSecond = Vector3.Zero,
                AngularVelocityRadiansPerSecond = Vector3.Zero
            };
            if (tick.Value >= decided)
            {
                winner = Decide(attempts, tick);
                for (int i = 0; i < attempts.Count; i++)
                {
                    if (attempts[i].Phase is RecoveryPhase.Contested or RecoveryPhase.Going)
                    {
                        bool his = SlotOf(attempts[i].Player) == winner;
                        attempts[i] = attempts[i] with { Phase = his ? RecoveryPhase.Secured : RecoveryPhase.Missed, Miss = his ? RecoveryMiss.None : RecoveryMiss.Late };
                    }
                }
            }
        }

        if (winner >= 0)
        {
            for (int i = 0; i < attempts.Count; i++)
            {
                if (attempts[i].Phase == RecoveryPhase.Going)
                {
                    attempts[i] = Miss(attempts[i], RecoveryMiss.Late, players, statuses, balances);
                }
            }
        }
        else
        {
            Volunteer(attempts, ball, decided >= 0, loose.SinceTick.Value, players, statuses, balances, intents, tick);
        }

        _loose = new LooseBallSnapshot(loose.SinceTick, attempts.ToArray(), decided >= 0 ? new SimulationTick(decided) : null);
        return (ball, winner);
    }

    /// <summary>He is down with nothing, or off balance and past it. Either way he has to gather himself before the next go.</summary>
    private static RecoverySnapshot Miss(RecoverySnapshot attempt, RecoveryMiss why, PlayerSnapshot[] players, ContactStatus[] statuses, float[] balances)
    {
        int slot = attempt.Player.Value - 1;
        if (statuses[slot] is ContactStatus.Open or ContactStatus.Stumbled)
        {
            statuses[slot] = attempt.Grounds ? ContactStatus.Floored : ContactStatus.Stumbled;
            balances[slot] = MathF.Min(balances[slot], attempt.Grounds ? 0.24f : 0.40f);
            players[slot] = WithPose(players[slot], players[slot].PositionMeters, players[slot].VelocityMetersPerSecond * (attempt.Grounds ? 0.8f : 0.7f));
        }

        return attempt with { Phase = RecoveryPhase.Missed, Miss = why };
    }

    /// <summary>Who comes out of the pile with it: mostly the man who was there first, sometimes a stronger one.</summary>
    private int Decide(List<RecoverySnapshot> attempts, SimulationTick tick)
    {
        double total = 0;
        bool first = true;
        var weights = new double[attempts.Count];
        for (int i = 0; i < attempts.Count; i++)
        {
            if (attempts[i].Phase == RecoveryPhase.Contested)
            {
                ContactAttributes own = _attributes[SlotOf(attempts[i].Player)];
                weights[i] = (first ? 1.0 : 0.5) * (0.6 + 0.5 * own.Grip + 0.4 * own.Strength);
                total += weights[i];
                first = false;
            }
        }

        double roll = LooseRoll(0, tick.Value, 5) * total;
        int winner = -1;
        for (int i = 0; i < weights.Length; i++)
        {
            if (weights[i] > 0 && (winner < 0 || roll >= 0))
            {
                winner = SlotOf(attempts[i].Player);
            }

            roll -= weights[i];
            if (weights[i] > 0 && roll < 0)
            {
                break;
            }
        }

        return winner;
    }

    /// <summary>Anybody who can get to it from where he is, and knows it is there, commits.</summary>
    private void Volunteer(List<RecoverySnapshot> attempts, BallSnapshot ball, bool pile, long since, PlayerSnapshot[] players,
        ContactStatus[] statuses, float[] balances, ReadOnlySpan<ContactIntent> intents, SimulationTick tick)
    {
        Span<int> ours = stackalloc int[2];
        foreach (RecoverySnapshot attempt in attempts)
        {
            if (attempt.Phase is RecoveryPhase.Going or RecoveryPhase.Contested)
            {
                ours[_defenderFlags[SlotOf(attempt.Player)] ? 1 : 0]++;
            }
        }

        bool traced = false;
        for (int slot = 0; slot < roster.Length && ours[0] + ours[1] < MaximumOnTheBall; slot++)
        {
            PlayerSnapshot man = players[slot];
            int side = _defenderFlags[slot] ? 1 : 0, tries = 0;
            float near = Vector2.Distance(Planar(man.PositionMeters), Planar(ball.PositionMeters));
            if (near > 5.5f || ours[side] >= MaximumPerTeam || statuses[slot] is not (ContactStatus.Open or ContactStatus.Stumbled) ||
                balances[slot] < Fumbles.MinimumRecoveryBalance || intents[slot].Kind is ContactActionKind.Block or ContactActionKind.Tackle && near > 1f ||
                tick.Value - since < LooseBall.AwareAfter(options.Seed, slot, _attributes[slot].Anticipation, near < 1.2f) * rate / 60)
            {
                continue;
            }

            bool busy = false;
            foreach (RecoverySnapshot attempt in attempts)
            {
                if (attempt.Player == man.PlayerId)
                {
                    busy |= attempt.Phase != RecoveryPhase.Missed;
                    tries++;
                }
            }

            if (busy || tries >= MaximumTries || scrimmage.HasValue && IsOutsideField(man.PositionMeters, fieldBounds!.Value))
            {
                continue;
            }

            if (!traced)
            {
                LooseBall.Trace(ball, _ball, fieldBounds ?? bounds, _dt, _ballPath);
                traced = true;
            }

            if (Choose(slot, pile, attempts, players, statuses) is not { } way)
            {
                continue;
            }

            int lead = (int)Scaled(TicksOf(way));
            Vector3 aim = Expect(slot, way, lead, tick);
            Vector2 at = Planar(aim - man.PositionMeters);
            bool joins = attempts.Exists(static other => other.Phase is RecoveryPhase.Going or RecoveryPhase.Contested);
            float bearing = at.Length() > 0.2f ? (float)SimMath.Atan2(at.Y, at.X) : (float)FieldCoordinates.NormalizeHeadingRadians(man.HeadingRadians);
            // Round the men already there, not through them.
            foreach (RecoverySnapshot attempt in attempts)
            {
                if (attempt.Phase is RecoveryPhase.Going or RecoveryPhase.Contested)
                {
                    float apart = (float)Math.IEEERemainder(bearing - attempt.Bearing, Math.Tau);
                    bearing += MathF.Abs(apart) < 1.0f ? (apart < 0 ? -1f : 1f) * (1.0f - MathF.Abs(apart)) : 0f;
                }
            }

            attempts.Add(new RecoverySnapshot(man.PlayerId, way, RecoveryPhase.Going, RecoveryMiss.None, tick,
                new SimulationTick(tick.Value + lead), (float)Math.IEEERemainder(bearing, Math.Tau), tries + 1, aim, joins && way != RecoveryTechnique.Scoop ? JoinMeters : ReachOf(way)));
            ours[side]++;
        }
    }

    /// <summary>Where he thinks it will be. A ball that is rolling he reads well; one that has yet to bounce, less so.</summary>
    private Vector3 Expect(int slot, RecoveryTechnique way, int lead, SimulationTick tick)
    {
        lead = Math.Min(lead, LooseBall.PathTicks);
        Vector3 there = _ballPath[lead];
        float pace = Planar(there - _ballPath[lead - 1]).Length() / _dt;
        bool bounces = false;
        for (int k = 1; k <= lead; k++)
        {
            bounces |= _ballPath[k].Z > _ball.RadiusMeters + 0.12f;
        }

        float wrong = (0.08f + 0.05f * pace + (bounces ? 0.26f : 0f)) * (1.55f - _attributes[slot].Anticipation) * (way == RecoveryTechnique.Scoop ? 1.15f : 1f);
        return there + new Vector3((float)LooseRoll(slot, tick.Value, 6) - 0.5f, (float)LooseRoll(slot, tick.Value, 7) - 0.5f, 0f) * (2f * wrong);
    }

    /// <summary>What fits the ball, his speed, his balance and how much time the nearest opponent leaves him; null to keep running.</summary>
    private RecoveryTechnique? Choose(int slot, bool pile, List<RecoverySnapshot> attempts, PlayerSnapshot[] players, ContactStatus[] statuses)
    {
        int lead = (int)Math.Min(Scaled(14), LooseBall.PathTicks);
        Vector3 there = _ballPath[lead];
        Vector2 off = Planar(there - players[slot].PositionMeters), going = Planar(players[slot].VelocityMetersPerSecond);
        Vector2 rolling = Planar(there - _ballPath[lead - 1]) / _dt;
        float distance = off.Length(), rival = RivalWithin(players, statuses, slot, there);
        Vector2 way = distance > 0.05f ? off / distance : Facing(_bodies[slot]);
        float toward = Vector2.Dot(going, way);
        if (toward < -1f || there.Z > 0.95f)
        {
            return null;
        }

        RecoveryTechnique? pick;
        bool taken = attempts.Exists(a => a.Phase == RecoveryPhase.Going && TeamOf(a.Player) == players[slot].TeamId && a.Technique == RecoveryTechnique.Scoop);
        double hands = LooseRoll(slot, _loose?.SinceTick.Value ?? 0, 8);
        float scoops = (0.15f + 0.95f * _attributes[slot].BallSecurity) * (rival > 3.6f ? 1f : rival > 2.2f ? 0.4f : 0.06f);
        if (statuses[slot] == ContactStatus.Stumbled)
        {
            pick = RecoveryTechnique.Reach;
        }
        else if (pile)
        {
            pick = distance > 1.35f && toward > 3f ? RecoveryTechnique.Dive : RecoveryTechnique.Fall;
        }
        else if (!taken && hands < scoops)
        {
            pick = RecoveryTechnique.Scoop;
        }
        else if (there.Z > 0.5f)
        {
            // Too high to fall on: he lets it come down.
            return null;
        }
        else if (Vector2.Dot(rolling, way) > 1.8f && toward > 3f)
        {
            pick = RecoveryTechnique.Slide;
        }
        else if (distance > (rival < 2.2f ? 1.6f : 2.1f))
        {
            pick = toward > 3f ? RecoveryTechnique.Dive : null;
        }
        else if (toward < 1.8f && distance < 0.85f)
        {
            pick = RecoveryTechnique.Kneel;
        }
        else
        {
            pick = toward < 2f && distance is > 0.9f and < 1.35f && rival < 1.6f ? RecoveryTechnique.Reach : RecoveryTechnique.Fall;
        }

        return pick is { } chosen && distance - ReachOf(chosen) <= (MathF.Max(toward, 0f) + 1.1f) * Scaled(TicksOf(chosen)) * _dt ? chosen : null;
    }
}
