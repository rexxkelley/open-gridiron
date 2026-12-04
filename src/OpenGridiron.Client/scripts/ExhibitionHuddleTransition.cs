// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using FieldPoint = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>Samples an independent set of actor poses between two formations.</summary>
/// <param name="carryStartVelocity">Each player leaves <paramref name="start"/> at his published velocity (a
/// Hermite start tangent) instead of from rest, so an after-play walk flows into the huddle jog.</param>
internal sealed class ExhibitionHuddleTransition(MatchSnapshot start, MatchSnapshot end, float duration,
    Transform3D startCamera, bool breaking, bool carryStartVelocity = false)
{
    private float _elapsed;

    public bool Breaking { get; } = breaking;
    public float Progress => Math.Clamp(_elapsed / duration, 0, 1);
    public bool Complete => Progress >= 1;
    public Transform3D StartCamera { get; } = startCamera;

    public void Advance(double seconds) => _elapsed += (float)seconds;

    public MatchSnapshot Sample()
    {
        var players = new PlayerSnapshot[end.Players.Count];
        for (int i = 0; i < players.Length; i++)
        {
            PlayerSnapshot from = start.Players[i];
            PlayerSnapshot to = end.Players[i];
            FieldPoint path = to.PositionMeters - from.PositionMeters;
            // Nearby players settle first. Distant players use the full allotted walk-in.
            float travelTime = Breaking ? duration : Math.Clamp(path.Length() / 5f + 0.35f, 0.55f, duration);
            float t = Math.Clamp(_elapsed / travelTime, 0, 1);
            if (t >= 1)
            {
                players[i] = to;
                continue;
            }

            double travelHeading = path.LengthSquared() > 0.04f ? Math.Atan2(path.Y, path.X) : to.HeadingRadians;
            float intoStride = Mathf.SmoothStep(0, 0.20f, t);
            float intoStance = Mathf.SmoothStep(0.70f, 1, t);
            double heading = Mathf.LerpAngle((float)from.HeadingRadians, (float)travelHeading, intoStride);
            heading = FieldCoordinates.NormalizeHeadingRadians(
                Mathf.LerpAngle((float)heading, (float)to.HeadingRadians, intoStance));
            FieldPoint carry = carryStartVelocity ? from.VelocityMetersPerSecond with { Z = 0 } : FieldPoint.Zero;
            float lead = t * (1 - t) * (1 - t);
            players[i] = new PlayerSnapshot(to.EntityId, to.PlayerId, to.TeamId,
                from.PositionMeters + path * Ease(t) + carry * (travelTime * lead),
                path * (6 * t * (1 - t) / travelTime) + carry * ((1 - t) * (1 - 3 * t)), heading);
        }

        // A nonzero visual tick avoids the practice view's tick-zero line stance during the jog.
        return new MatchSnapshot(end.MatchId, new SimulationTick(1), players);
    }

    public static float Ease(float t) => t * t * (3 - 2 * t);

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
    /// Stable behind-offense between-play camera framing both huddles and the line of scrimmage cleanly
    /// above the bottom play-caller panel with zero orbit or lateral swing.
    /// </summary>
    public static Transform3D CameraAt(DownDistanceState down, float ballSpotYMeters = 0f)
    {
        int direction = down.AttackSign < 0 ? -1 : 1;
        float line = LineX(down);
        // Godot Z is negative simulation Y (ADR-019), so the shot stays behind the ball on either hash.
        Vector3 focus = new(line - direction * 3.8f, -1.0f, -ballSpotYMeters);
        Vector3 position = new(line - direction * 20.0f, 9.4f, -ballSpotYMeters);
        return new Transform3D(Basis.Identity, position).LookingAt(focus, Vector3.Up);
    }

    /// <summary>
    /// Holds the between-play shot steady while choosing a call (<paramref name="breaking"/> = false),
    /// then smoothly transitions into the set pre-snap formation camera once the call is committed.
    /// </summary>
    public static Transform3D SampleCamera(Transform3D startCamera, Transform3D targetCamera, bool breaking, float progress) =>
        breaking ? startCamera.InterpolateWith(targetCamera, Ease(Math.Clamp(progress, 0f, 1f))) : targetCamera;
}
