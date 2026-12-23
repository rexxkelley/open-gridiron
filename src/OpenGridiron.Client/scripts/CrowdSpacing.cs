// SPDX-License-Identifier: GPL-3.0-only

using OpenGridiron.Contracts;
using FieldPoint = System.Numerics.Vector3;
using FieldVector = System.Numerics.Vector2;

namespace OpenGridiron.Client;

/// <summary>
/// Presentation-only personal space for between-play walks (after-play walk-off, huddle gather and break). The
/// planned paths are straight lines that cross freely; this layer keeps a small offset per player on top of them: a
/// player who is about to meet someone veers around him ahead of time, a new overlap is stepped out of, and each
/// offset eases back out as the player arrives so every mark is still reached exactly. Walkers go around standers,
/// bodies already tangled at the start are never shoved apart, and every correction builds and fades gradually so a
/// stride never lurches. It only reshapes presented poses and never writes gameplay state.
/// </summary>
internal sealed class CrowdSpacing
{
    /// <summary>Body radius; two players' centres stay at least twice this apart.</summary>
    public const float RadiusMeters = 0.42f;
    private const float HorizonSeconds = 0.9f;
    /// <summary>How far along a known path the caller samples <c>ahead</c>, so braking and arrivals are foreseen.</summary>
    public const float LookAheadSeconds = 0.45f;
    private const float AvoidGain = 3.0f;
    private const float RelaxPerSecond = 2.4f;
    private const float MaxOffsetMeters = 1.6f;
    private const int Iterations = 4;
    private const float MaxSeparationSpeed = 2.5f;
    /// <summary>How fast an anticipatory veer may build or fade (m/s²): it blends into the stride, never a jolt.</summary>
    private const float MaxVeerAcceleration = 12f;
    private const float MaxVeerSpeed = 3f;
    private const float MaxDriftSpeed = 3f;
    /// <summary>How fast a player's mobility follows the caller's (per second): a walker joins in gradually.</summary>
    private const float MobilityRamp = 2.5f;
    /// <summary>The share of the give-and-take a standing player takes, relative to a walker.</summary>
    private const float StanderYield = 0.25f;
    /// <summary>How fast an overlap side-step may build or fade (m/s²).</summary>
    private const float MaxSeparationAcceleration = 24f;

    private readonly FieldVector[] _offset;
    private readonly FieldVector[] _veer;
    private readonly float[] _mobility;
    private readonly FieldVector[] _sidestep;
    private readonly float[,] _space;
    private readonly float[,] _allowed;
    private bool _seeded;

    /// <param name="marks">The spots the walk stops on, when known (huddle spots, formation marks): two players
    /// whose marks are closer than two radii (a quarterback under centre, shoulders in the huddle) may come that
    /// close.</param>
    public CrowdSpacing(int players, params MatchSnapshot?[] marks)
    {
        _offset = new FieldVector[players];
        _veer = new FieldVector[players];
        _mobility = new float[players];
        _sidestep = new FieldVector[players];
        Array.Fill(_mobility, -1f);
        _space = new float[players, players];
        _allowed = new float[players, players];
        for (int i = 0; i < players; i++)
        {
            for (int j = 0; j < players; j++)
            {
                float space = 2f * RadiusMeters;
                foreach (MatchSnapshot? mark in marks)
                {
                    if (mark is not null && mark.Players.Count == players)
                    {
                        float apart = FieldVector.Distance(Flat(mark.Players[i].PositionMeters),
                            Flat(mark.Players[j].PositionMeters));
                        space = MathF.Min(space, 0.95f * apart);
                    }
                }

                _space[i, j] = space;
            }
        }
    }

    public int Count => _offset.Length;

    /// <summary>The largest offset currently applied to anyone (metres).</summary>
    public float MaxOffset => _offset.Length == 0 ? 0 : _offset.Max(static o => o.Length());

    /// <param name="mobility">0 holds a player where the plan puts him (on the turf, mid-celebration); others still
    /// steer around him. Null means everyone may move.</param>
    /// <param name="arrival">A player's progress along his path (1 at his mark); offsets ease out over the last
    /// fifth. Null keeps offsets (an open-ended walk, whose end pose seeds the next transition).</param>
    /// <param name="ahead">The plan <see cref="LookAheadSeconds"/> from now, when the paths are known. Without it a
    /// player is assumed to hold his speed, and a runner sees a man braking onto his mark ahead of him too late.</param>
    public MatchSnapshot Apply(MatchSnapshot planned, float seconds, Func<int, float>? mobility = null,
        Func<int, float>? arrival = null, MatchSnapshot? ahead = null)
    {
        int n = planned.Players.Count;
        if (n != _offset.Length)
        {
            return planned;
        }

        float dt = float.IsFinite(seconds) ? Math.Clamp(seconds, 0f, 0.1f) : 0f;
        var plannedAt = new FieldVector[n];
        var velocity = new FieldVector[n];
        var weight = new float[n];
        for (int i = 0; i < n; i++)
        {
            PlayerSnapshot player = planned.Players[i];
            plannedAt[i] = Flat(player.PositionMeters);
            velocity[i] = Flat(player.VelocityMetersPerSecond);
            float wanted = mobility is null ? 1f : Math.Clamp(mobility(i), 0f, 1f);
            // A player who starts (or stops) walking eases in and out of the give-and-take instead of switching.
            _mobility[i] = _mobility[i] < 0f ? wanted
                : _mobility[i] + Math.Clamp(wanted - _mobility[i], -MobilityRamp * dt, MobilityRamp * dt);
            // Whoever is walking goes around a player standing still; the stander only gives a little ground.
            float moving = Math.Clamp(velocity[i].Length() / 1.2f, 0f, 1f);
            weight[i] = _mobility[i] * (StanderYield + (1f - StanderYield) * moving);
            if (arrival is not null)
            {
                // A player settling onto his mark holds it; whoever is still on the move steps around him.
                weight[i] *= 1f - SmoothStep(0.9f, 1f, Math.Clamp(arrival(i), 0f, 1f));
            }
        }

        // Bodies already tangled (a pile at the whistle, a huddle that just formed) are never shoved apart; they only
        // keep whatever room they gain as they walk away from each other. New overlaps are what this prevents.
        for (int i = 0; i < n; i++)
        {
            for (int j = i + 1; j < n; j++)
            {
                float apart = FieldVector.Distance(plannedAt[i] + _offset[i], plannedAt[j] + _offset[j]);
                float allowed = _seeded ? MathF.Max(_allowed[i, j], apart) : apart;
                _allowed[i, j] = _allowed[j, i] = MathF.Min(_space[i, j], allowed);
            }
        }

        _seeded = true;
        var before = (FieldVector[])_offset.Clone();
        if (dt > 0f)
        {
            FieldVector[] course = ahead is null ? velocity : [.. ahead.Players.Select((player, i) =>
                (Flat(player.PositionMeters) - plannedAt[i]) / LookAheadSeconds)];
            Steer(plannedAt, velocity, course, weight, dt);
        }

        var settled = (FieldVector[])_offset.Clone();
        Separate(plannedAt, weight);
        for (int i = 0; i < n; i++)
        {
            // Overlaps resolve as a quick side-step over a few frames, never a one-frame shove, and only as fast as the
            // player can move: someone just getting going is nudged, not shoved.
            FieldVector wanted = dt > 0f ? (_offset[i] - settled[i]) / dt : FieldVector.Zero;
            float cap = MaxSeparationSpeed * weight[i];
            if (wanted.Length() > cap)
            {
                wanted = cap > 0f ? FieldVector.Normalize(wanted) * cap : FieldVector.Zero;
            }

            FieldVector change = wanted - _sidestep[i];
            float maxChange = MaxSeparationAcceleration * dt;
            _sidestep[i] = change.Length() > maxChange ? _sidestep[i] + FieldVector.Normalize(change) * maxChange : wanted;
            _offset[i] = settled[i] + _sidestep[i] * dt;
            if (arrival is not null)
            {
                float progress = Math.Clamp(arrival(i), 0f, 1f);
                _offset[i] = progress >= 1f ? FieldVector.Zero : _offset[i] * (1f - SmoothStep(0.8f, 1f, progress));
            }

            float length = _offset[i].Length();
            if (length > MaxOffsetMeters)
            {
                _offset[i] *= MaxOffsetMeters / length;
            }
        }

        var players = new PlayerSnapshot[n];
        for (int i = 0; i < n; i++)
        {
            PlayerSnapshot player = planned.Players[i];
            FieldVector drift = dt > 0f ? (_offset[i] - before[i]) / dt : FieldVector.Zero;
            if (drift.Length() > MaxDriftSpeed)
            {
                drift = FieldVector.Normalize(drift) * MaxDriftSpeed;
            }

            players[i] = new PlayerSnapshot(player.EntityId, player.PlayerId, player.TeamId,
                player.PositionMeters + new FieldPoint(_offset[i], 0f),
                player.VelocityMetersPerSecond + new FieldPoint(drift, 0f), player.HeadingRadians);
        }

        return new MatchSnapshot(planned.MatchId, planned.Tick, players, planned.Passing, planned.Contact,
            planned.Intelligence);
    }

    /// <summary>
    /// Anticipation: for each pair, find where they would be closest over the next second on their planned
    /// velocities. If that is inside personal space, each veers away from the other in proportion to how soon and
    /// how close the meeting is. A moving player also eases his offset back toward his planned path.
    /// </summary>
    private void Steer(FieldVector[] plannedAt, FieldVector[] velocity, FieldVector[] course, float[] weight, float dt)
    {
        int n = _offset.Length;
        var push = new FieldVector[n];
        for (int i = 0; i < n; i++)
        {
            for (int j = i + 1; j < n; j++)
            {
                // Weights are absolute: two walkers split the work, but a player who can barely move (just getting
                // going) only gives that little, never the whole correction because his partner gives none.
                float share = MathF.Max(1f, weight[i] + weight[j]);
                if (weight[i] + weight[j] <= 0f)
                {
                    continue;
                }

                float space = Personal(i, j) * 1.3f;
                FieldVector r = plannedAt[j] + _offset[j] - plannedAt[i] - _offset[i];
                FieldVector v = course[j] - course[i];
                float speedSq = v.LengthSquared();
                if (speedSq < 0.01f || r.LengthSquared() > 64f)
                {
                    continue;
                }

                float tc = Math.Clamp(-FieldVector.Dot(r, v) / speedSq, 0f, HorizonSeconds);
                FieldVector closest = r + v * tc;
                float miss = closest.Length();
                if (miss >= space)
                {
                    continue;
                }

                // Head-on: the lower index keeps to his left of the closing direction, a stable tie break.
                FieldVector away = miss > 1e-3f ? closest / miss : FieldVector.Normalize(new FieldVector(-v.Y, v.X));
                float urgency = (1f - tc / HorizonSeconds) * (1f - miss / space);
                // At least the sideways speed that clears him by the time they meet.
                float amount = MathF.Max(urgency * MathF.Sqrt(speedSq) * AvoidGain, (space - miss) / MathF.Max(tc, 0.15f));
                push[i] -= away * (amount * weight[i] / share);
                push[j] += away * (amount * weight[j] / share);
            }
        }

        for (int i = 0; i < n; i++)
        {
            // The veer (sideways push plus easing back onto the planned path) is a velocity that changes gradually.
            FieldVector wanted = FieldVector.Zero;
            if (weight[i] > 0f)
            {
                float moving = Math.Clamp(velocity[i].Length() / 1.2f, 0f, 1f);
                wanted = push[i] - _offset[i] * ((1f - MathF.Exp(-RelaxPerSecond * moving * dt)) / dt);
                if (wanted.Length() > MaxVeerSpeed)
                {
                    wanted = FieldVector.Normalize(wanted) * MaxVeerSpeed;
                }
            }

            FieldVector change = wanted - _veer[i];
            float maxChange = MaxVeerAcceleration * dt;
            _veer[i] = change.Length() > maxChange ? _veer[i] + FieldVector.Normalize(change) * maxChange : wanted;
            _offset[i] += _veer[i] * dt;
        }
    }

    /// <summary>Overlapping bodies are pushed apart along the line between them, the mobile one taking the step.</summary>
    private void Separate(FieldVector[] plannedAt, float[] weight)
    {
        int n = _offset.Length;
        for (int iteration = 0; iteration < Iterations; iteration++)
        {
            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    float share = MathF.Max(1f, weight[i] + weight[j]);
                    if (weight[i] + weight[j] <= 0f)
                    {
                        continue;
                    }

                    float space = Personal(i, j);
                    FieldVector r = plannedAt[j] + _offset[j] - plannedAt[i] - _offset[i];
                    float distance = r.Length();
                    if (distance >= space)
                    {
                        continue;
                    }

                    FieldVector direction = distance > 1e-4f ? r / distance
                        : new FieldVector(MathF.Cos(i * 2.39996f), MathF.Sin(i * 2.39996f));
                    float overlap = space - distance;
                    _offset[i] -= direction * (overlap * weight[i] / share);
                    _offset[j] += direction * (overlap * weight[j] / share);
                }
            }
        }
    }

    private float Personal(int i, int j) => _allowed[i, j];

    private static FieldVector Flat(FieldPoint point) => new(point.X, point.Y);

    private static float SmoothStep(float from, float to, float x)
    {
        float t = Math.Clamp((x - from) / (to - from), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
