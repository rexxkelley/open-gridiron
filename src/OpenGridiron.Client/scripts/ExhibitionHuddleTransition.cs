// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using FieldPoint = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>Samples an independent set of actor poses between two formations.</summary>
/// <param name="carryStartVelocity">Each player leaves <paramref name="start"/> at his published velocity (a
/// Hermite start tangent) instead of from rest, so an after-play walk flows into the huddle jog.</param>
/// <param name="via">A break called before the unit reached the huddle: everyone who can make it hurries into these
/// huddle spots, the huddle breaks together after a short beat, and only then does the unit jog out to the
/// formation. A player too far away to make the huddle in time runs straight to his spot instead.</param>
internal sealed class ExhibitionHuddleTransition
{
    private const float MaxSpeedMetersPerSecond = 9f;
    /// <summary>The hurried lead-in into the huddle before a late call's break.</summary>
    public const float MaxLeadSeconds = 1.3f;
    /// <summary>Everyone is in before the huddle breaks together.</summary>
    public const float HuddleBeatSeconds = 0.25f;
    /// <summary>How long after the break the huddle's spots are clear for a man running through.</summary>
    private const float BreakClearSeconds = 0.3f;
    private readonly MatchSnapshot _start;
    private readonly MatchSnapshot _end;
    private readonly FieldPoint[] _carry;
    private readonly float[] _travelTimes;
    private readonly float _legDuration;
    private readonly ExhibitionHuddleTransition? _lead;
    private readonly MatchSnapshot? _via;
    private readonly bool[] _direct;
    private readonly float _leadSeconds;
    private readonly float _duration;
    private readonly bool _hurry;
    private float _elapsed;

    public ExhibitionHuddleTransition(MatchSnapshot start, MatchSnapshot end, float duration,
        Transform3D startCamera, bool breaking, bool carryStartVelocity = false, MatchSnapshot? via = null)
        : this(start, end, duration, startCamera, breaking, carryStartVelocity, via, hurry: false, direct: null)
    {
    }

    private ExhibitionHuddleTransition(MatchSnapshot start, MatchSnapshot end, float duration,
        Transform3D startCamera, bool breaking, bool carryStartVelocity, MatchSnapshot? via, bool hurry, bool[]? direct)
    {
        StartCamera = startCamera;
        Breaking = breaking;
        int count = end.Players.Count;
        _direct = new bool[count];
        if (via is not null && via.Players.Count == start.Players.Count && via.Players.Count == count)
        {
            via = NearestSpots(start, via);
            // Who can reach his huddle spot within the hurried lead-in; the rest go straight to the line.
            var leadTarget = new PlayerSnapshot[count];
            var huddle = new PlayerSnapshot[count];
            for (int i = 0; i < count; i++)
            {
                float toHuddle = FieldPoint.Distance(start.Players[i].PositionMeters, via.Players[i].PositionMeters);
                _direct[i] = HurriedSeconds(toHuddle) > MaxLeadSeconds + 0.001f;
                leadTarget[i] = _direct[i] ? end.Players[i] : via.Players[i];
                huddle[i] = _direct[i] ? end.Players[i] : via.Players[i];
            }

            var leadEnd = new MatchSnapshot(end.MatchId, new SimulationTick(1), leadTarget);
            _lead = new ExhibitionHuddleTransition(start, leadEnd, MaxLeadSeconds, startCamera, breaking: false,
                carryStartVelocity, via: null, hurry: true, direct: _direct);
            _leadSeconds = _lead._legDuration + HuddleBeatSeconds;
            _via = via;
            start = new MatchSnapshot(end.MatchId, new SimulationTick(1), huddle);
            carryStartVelocity = false;
            hurry = true;
        }

        _hurry = hurry;
        _start = start;
        _end = end;
        _carry = new FieldPoint[count];
        _travelTimes = new float[count];
        _legDuration = _lead is null ? duration : 0f;
        float longest = 0f;
        for (int i = 0; i < count; i++)
        {
            float distance = FieldPoint.Distance(start.Players[i].PositionMeters, end.Players[i].PositionMeters);
            FieldPoint carry = carryStartVelocity ? start.Players[i].VelocityMetersPerSecond with { Z = 0 } : default;
            float speed = Math.Min(carry.Length(), MaxSpeedMetersPerSecond);
            _carry[i] = speed > 0 ? FieldPoint.Normalize(carry) * speed : default;
            // Smoothstep peaks at 1.5 times average speed (the hurried profile at 1.33). The Hermite carry derivative
            // is positive in the first third (where its weight plus the profile's normalized speed is <= 1),
            // and contributes at most one third of the carry speed in the remaining two thirds.
            float minTime = (hurry ? HurryPeak : 1.5f) * distance / (MaxSpeedMetersPerSecond - speed / 3f);
            // A hurried lead-in runs into the huddle at a quick jog instead of the usual walk-in.
            float desiredTime = breaking ? duration
                : hurry ? Math.Clamp(HurriedSeconds(distance), 0.3f, duration)
                : Math.Clamp(distance / 5f + 0.35f, 0.55f, duration);
            _travelTimes[i] = Math.Max(minTime, desiredTime);
            longest = Math.Max(longest, _travelTimes[i]);
            // A player running straight to the line does not hold up the huddle.
            if (direct is null || !direct[i])
            {
                _legDuration = Math.Max(_legDuration, _travelTimes[i]);
            }
        }

        if (_lead is not null)
        {
            _legDuration = Math.Max(_legDuration, duration);
        }

        if (breaking)
        {
            Array.Fill(_travelTimes, _legDuration);
        }

        _duration = _leadSeconds + _legDuration;
        if (_lead is not null)
        {
            for (int i = 0; i < count; i++)
            {
                if (_direct[i])
                {
                    _duration = Math.Max(_duration, _lead._travelTimes[i]);
                }
            }

            for (int i = 0; i < count; i++)
            {
                if (_direct[i])
                {
                    // He does not run through his team's standing ring: he times it to get there as it breaks.
                    float reached = _lead.FirstContactWithHuddle(i, _direct);
                    _lead._travelTimes[i] = Math.Max(_lead._travelTimes[i],
                        Math.Min(_duration, (_leadSeconds + BreakClearSeconds) / Math.Max(reached, 0.05f)));
                }
            }
        }
        else if (direct is not null)
        {
            _duration = Math.Max(_legDuration, longest);
        }
    }

    /// <summary>The share of his time after which a straight runner meets a man standing in a huddle (large: never).</summary>
    private float FirstContactWithHuddle(int runner, bool[] direct)
    {
        FieldPoint from = _start.Players[runner].PositionMeters;
        FieldPoint path = _end.Players[runner].PositionMeters - from;
        for (float t = 0.05f; t <= 1f; t += 0.05f)
        {
            FieldPoint at = from + path * HurryEase(t);
            for (int i = 0; i < direct.Length; i++)
            {
                if (!direct[i] && FieldPoint.Distance(at, _end.Players[i].PositionMeters) < 2f * CrowdSpacing.RadiusMeters)
                {
                    return t;
                }
            }
        }

        return float.MaxValue;
    }

    /// <summary>
    /// A hurried unit fills its ring from where each man is: teammates trade huddle spots (the quarterback keeps his)
    /// until no trade shortens the run, which also leaves no two of their straight paths crossing.
    /// </summary>
    private static MatchSnapshot NearestSpots(MatchSnapshot start, MatchSnapshot via)
    {
        PlayerSnapshot[] spots = [.. via.Players];
        float Run(int player, int spot) =>
            FieldPoint.Distance(start.Players[player].PositionMeters, spots[spot].PositionMeters);
        for (bool traded = true; traded;)
        {
            traded = false;
            for (int i = 1; i < spots.Length; i++)
            {
                for (int j = i + 1; j < spots.Length; j++)
                {
                    if (via.Players[i].TeamId == via.Players[j].TeamId &&
                        Run(i, j) + Run(j, i) < Run(i, i) + Run(j, j) - 0.01f)
                    {
                        (spots[i], spots[j]) = (spots[j], spots[i]);
                        traded = true;
                    }
                }
            }
        }

        return new MatchSnapshot(via.MatchId, via.Tick, [.. spots.Select((spot, i) => new PlayerSnapshot(
            via.Players[i].EntityId, via.Players[i].PlayerId, via.Players[i].TeamId, spot.PositionMeters,
            spot.VelocityMetersPerSecond, spot.HeadingRadians))]);
    }

    /// <summary>A hurried run's preferred time over <paramref name="distance"/> metres (a quick jog).</summary>
    private static float HurriedSeconds(float distance) => distance / 6.5f + 0.2f;

    public bool Breaking { get; }
    /// <summary>The unit is still hurrying into the huddle ahead of a late call's break.</summary>
    public bool InLead => _lead is not null && _elapsed < _leadSeconds;
    public bool HasLead => _lead is not null;
    public float LeadSeconds => _leadSeconds;
    public float DurationSeconds => _duration;
    public float ElapsedSeconds => _elapsed;
    public float Progress => Math.Clamp(_elapsed / DurationSeconds, 0, 1);
    public bool Complete => Progress >= 1;
    public Transform3D StartCamera { get; }
    /// <summary>The poses this transition ends on (a gather's huddle spots).</summary>
    public MatchSnapshot Target => _end;
    /// <summary>The huddle spots a late call's lead-in hurries into, if any.</summary>
    public MatchSnapshot? Via => _via;
    /// <summary>Whether player <paramref name="index"/> skips the huddle and runs straight to his spot.</summary>
    public bool GoesStraightToSpot(int index) => index >= 0 && index < _direct.Length && _direct[index];

    public void Advance(double seconds) => _elapsed += (float)seconds;

    public MatchSnapshot Sample() => SampleAt(_elapsed);

    public MatchSnapshot SampleAt(float elapsed)
    {
        var players = new PlayerSnapshot[_end.Players.Count];
        for (int i = 0; i < players.Length; i++)
        {
            players[i] = SamplePlayer(i, elapsed);
        }

        // A nonzero visual tick avoids the practice view's tick-zero line stance during the jog.
        return new MatchSnapshot(_end.MatchId, new SimulationTick(1), players);
    }

    private PlayerSnapshot SamplePlayer(int i, float elapsed)
    {
        if (_lead is not null && (_direct[i] || elapsed < _leadSeconds))
        {
            return _lead.SamplePlayer(i, elapsed);
        }

        float local = elapsed - _leadSeconds;
        PlayerSnapshot from = _start.Players[i];
        PlayerSnapshot to = _end.Players[i];
        FieldPoint path = to.PositionMeters - from.PositionMeters;
        // Nearby players settle first. Distant players use the full allotted walk-in.
        float travelTime = _travelTimes[i];
        float t = Math.Clamp(local / travelTime, 0, 1);
        if (t >= 1)
        {
            return to;
        }

        double travelHeading = path.LengthSquared() > 0.04f ? Math.Atan2(path.Y, path.X) : to.HeadingRadians;
        float intoStride = Mathf.SmoothStep(0, 0.20f, t);
        float intoStance = Mathf.SmoothStep(0.70f, 1, t);
        double heading = Mathf.LerpAngle((float)from.HeadingRadians, (float)travelHeading, intoStride);
        heading = FieldCoordinates.NormalizeHeadingRadians(
            Mathf.LerpAngle((float)heading, (float)to.HeadingRadians, intoStance));
        FieldPoint carry = _carry[i];
        float lead = t * (1 - t) * (1 - t);
        float along = _hurry ? HurryEase(t) : Ease(t);
        float rate = _hurry ? HurryEaseRate(t) : 6 * t * (1 - t);
        return new PlayerSnapshot(to.EntityId, to.PlayerId, to.TeamId,
            from.PositionMeters + path * along + carry * (travelTime * lead),
            path * (rate / travelTime) + carry * ((1 - t) * (1 - 3 * t)), heading);
    }

    /// <summary>A player's own progress along his current leg (0 at its start, 1 once he is on his mark).</summary>
    public float PlayerProgress(int index)
    {
        if (index < 0 || index >= _travelTimes.Length)
        {
            return 1f;
        }

        if (_lead is not null && (_direct[index] || _elapsed < _leadSeconds))
        {
            return Math.Clamp(_elapsed / _lead._travelTimes[index], 0f, 1f);
        }

        return Math.Clamp((_elapsed - _leadSeconds) / _travelTimes[index], 0f, 1f);
    }

    public static float Ease(float t) => t * t * (3 - 2 * t);

    private const float HurryRampUp = 0.2f;
    private const float HurryRampDown = 0.3f;
    private const float HurryPeak = 1f / (1f - HurryRampUp / 2f - HurryRampDown / 2f);

    /// <summary>
    /// Hurried leg profile: a quick smooth start, a steady run, and a smooth ramp-down over the last stretch so the
    /// player eases onto his mark instead of braking hard. Peak speed is 1.33 times the average (smoothstep: 1.5).
    /// </summary>
    public static float HurryEase(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        if (t < HurryRampUp)
        {
            return HurryPeak * HurryRampUp * RampIntegral(t / HurryRampUp);
        }

        if (t <= 1f - HurryRampDown)
        {
            return HurryPeak * (HurryRampUp / 2f + (t - HurryRampUp));
        }

        return 1f - HurryPeak * HurryRampDown * RampIntegral((1f - t) / HurryRampDown);
    }

    /// <summary>d(<see cref="HurryEase"/>)/dt.</summary>
    public static float HurryEaseRate(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t < HurryRampUp ? HurryPeak * Ease(t / HurryRampUp)
            : t <= 1f - HurryRampDown ? HurryPeak
            : HurryPeak * Ease((1f - t) / HurryRampDown);
    }

    private static float RampIntegral(float x) => x * x * x - 0.5f * x * x * x * x;

    public static float LineX(DownDistanceState down) =>
        (float)((down.LineOfScrimmageYardsFromOwnGoal - 50.0) * FootballUnits.MetersPerYard * down.AttackSign);

    public static MatchSnapshot Gather(MatchSnapshot roster, DownDistanceState down, bool rolesSwapped,
        float ballSpotYMeters = 0f)
    {
        int direction = down.AttackSign;
        float line = LineX(down);
        float limit = (float)FieldDimensions.Reference.EndLineXMeters - 2.5f;
        var offense = new FieldPoint(Math.Clamp(line - direction * 6.9f, -limit, limit), ballSpotYMeters, 0);
        var defense = new FieldPoint(Math.Clamp(line + direction * 5.0f, -limit, limit), ballSpotYMeters, 0);
        var players = new PlayerSnapshot[roster.Players.Count];
        int[] sources = SlotSources(roster, rolesSwapped);
        var slots = new int[sources.Length];
        for (int slot = 0; slot < sources.Length; slot++)
        {
            slots[sources[slot]] = slot;
        }

        for (int i = 0; i < players.Length; i++)
        {
            int slot = slots[i];
            bool onOffense = slot < 11;
            FieldPoint center = onOffense ? offense : defense;
            // Put the QB at the front. Spread the remaining ten players around the ring.
            float angle = slot == 0 ? 0 : onOffense ? (slot - 0.5f) * MathF.Tau / 10 : (slot - 11) * MathF.Tau / 11;
            float radius = onOffense ? 1.8f : 2.05f;
            var offset = direction * radius * new FieldPoint(MathF.Cos(angle), MathF.Sin(angle), 0);
            PlayerSnapshot player = roster.Players[i];
            players[i] = new PlayerSnapshot(player.EntityId, player.PlayerId, player.TeamId,
                center + offset, default, FieldCoordinates.NormalizeHeadingRadians(Math.Atan2(-offset.Y, -offset.X)));
        }

        return new MatchSnapshot(roster.MatchId, new SimulationTick(1), players);
    }

    public static MatchSnapshot WithFormationRoster(MatchSnapshot poses, MatchSnapshot formation, bool rolesSwapped)
    {
        var players = new PlayerSnapshot[formation.Players.Count];
        int[] sources = SlotSources(poses, rolesSwapped);
        for (int i = 0; i < players.Length; i++)
        {
            PlayerSnapshot target = formation.Players[i];
            PlayerSnapshot pose = poses.Players[sources[i]];
            players[i] = new PlayerSnapshot(target.EntityId, target.PlayerId, target.TeamId,
                pose.PositionMeters, pose.VelocityMetersPerSecond, pose.HeadingRadians);
        }

        return new MatchSnapshot(formation.MatchId, new SimulationTick(1), players);
    }

    /// <summary>
    /// Index in <paramref name="poses"/> of the player who takes formation slot i (the next offense's eleven first).
    /// TeamId 1 is the side the poses call offense, or the side that is not when <paramref name="rolesSwapped"/>.
    /// Scrimmage poses list TeamId 1 first, so this is the slot swap; live kick poses interleave the teams by id.
    /// </summary>
    public static int[] SlotSources(MatchSnapshot poses, bool rolesSwapped)
    {
        int count = poses.Players.Count;
        int offenseTeam = rolesSwapped ? 2 : 1;
        int[] byTeam = Enumerable.Range(0, count)
            .OrderBy(i => poses.Players[i].TeamId.Value == offenseTeam ? 0 : 1).ToArray();
        bool split = count == 22 && byTeam.Take(11).All(i => poses.Players[i].TeamId.Value == offenseTeam) &&
            byTeam.Skip(11).All(i => poses.Players[i].TeamId.Value != offenseTeam);
        return split ? byTeam : Enumerable.Range(0, count).Select(i => rolesSwapped ? (i + 11) % 22 : i).ToArray();
    }

    public const float BetweenPlayFovDegrees = 54f;
    public const float StandardBreakSeconds = 0.85f;
    public const float LateClockBreakSeconds = 0.35f;
    private const int LateClockThresholdSeconds = 6;

    public static float BreakDurationSeconds(PlayClockState playClock, int tickRateHz = 60) =>
        playClock.Running && playClock.RemainingTicks <= LateClockThresholdSeconds * Math.Max(1, tickRateHz)
            ? LateClockBreakSeconds
            : StandardBreakSeconds;

    /// <summary>
    /// Stable behind-offense between-play camera with zero orbit or lateral swing. With the caller sheet up
    /// (<paramref name="open"/> = 0) it frames both huddles and the line of scrimmage above the bottom panel; with no
    /// sheet (<paramref name="open"/> = 1) the same lens tilts downfield so the offense's huddle sits low, the defense
    /// mid-frame and the stadium across the top, instead of leaving the lower half of the screen empty turf. Values
    /// between ease the tilt as the sheet opens and closes.
    /// </summary>
    public static Transform3D CameraAt(DownDistanceState down, float ballSpotYMeters = 0f, float open = 0f)
    {
        int direction = down.AttackSign < 0 ? -1 : 1;
        float line = LineX(down);
        float t = Ease(Math.Clamp(open, 0f, 1f));
        // Godot Z is negative simulation Y (ADR-019), so the shot stays behind the ball on either hash.
        Vector3 panelFocus = new(line - direction * 3.8f, -1.0f, -ballSpotYMeters);
        Vector3 openFocus = new(line + direction * 4.5f, 0f, -ballSpotYMeters);
        Vector3 position = new(line - direction * 20.0f, 9.4f, -ballSpotYMeters);
        return new Transform3D(Basis.Identity, position).LookingAt(panelFocus.Lerp(openFocus, t), Vector3.Up);
    }

    /// <summary>
    /// Holds the between-play shot steady while choosing a call (<paramref name="breaking"/> = false),
    /// then smoothly transitions into the set pre-snap formation camera once the call is committed.
    /// </summary>
    public static Transform3D SampleCamera(Transform3D startCamera, Transform3D targetCamera, bool breaking, float progress) =>
        breaking ? startCamera.InterpolateWith(targetCamera, Ease(Math.Clamp(progress, 0f, 1f))) : targetCamera;
}
