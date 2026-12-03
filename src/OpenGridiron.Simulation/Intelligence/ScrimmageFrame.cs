// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>
/// A play-local translation to the snapped ball (line of scrimmage, lateral ball spot) and half-turn. Only the policy
/// view uses the play frame.
/// </summary>
internal readonly record struct ScrimmageFrame(float LineOfScrimmage, int AttackSign, float BallY = 0f)
{
    internal static ScrimmageFrame For(PlayOptions options) =>
        new(options.LineOfScrimmageXMeters, options.AttackSign, options.BallSpotYMeters);

    internal Vector3 ToPlay(Vector3 point) =>
        new(AttackSign * (point.X - LineOfScrimmage), AttackSign * (point.Y - BallY), point.Z);

    internal Vector3 ToWorld(Vector3 point) =>
        new(LineOfScrimmage + AttackSign * point.X, BallY + AttackSign * point.Y, point.Z);

    internal Vector3 Direction(Vector3 direction) =>
        new(AttackSign * direction.X, AttackSign * direction.Y, direction.Z);

    internal double Heading(double heading) =>
        AttackSign > 0 ? heading : FieldCoordinates.NormalizeHeadingRadians(heading + Math.PI);

    internal PlayerSnapshot ToPlay(PlayerSnapshot player) => new(
        player.EntityId, player.PlayerId, player.TeamId, ToPlay(player.PositionMeters),
        Direction(player.VelocityMetersPerSecond), Heading(player.HeadingRadians));

    internal MoveIntent ToWorld(MoveIntent move) => move with
    {
        Longitudinal = AttackSign * move.Longitudinal,
        Lateral = AttackSign * move.Lateral
    };

    internal BallSnapshot ToPlay(BallSnapshot ball) => ball with
    {
        PositionMeters = ToPlay(ball.PositionMeters),
        VelocityMetersPerSecond = Direction(ball.VelocityMetersPerSecond),
        Orientation = AttackSign > 0 ? ball.Orientation : new Quaternion(0, 0, 1, 0) * ball.Orientation,
        AngularVelocityRadiansPerSecond = Direction(ball.AngularVelocityRadiansPerSecond)
    };

    internal BallIntent ToWorld(BallIntent ball) => ball.Kind != BallActionKind.Pass ? ball : ball with
    {
        PlacementMeters = AttackSign * ball.PlacementMeters,
        TargetMeters = ball.TargetMeters is { } target ? ClampInsideField(ToWorld(target)) : null
    };

    internal MatchSnapshot ToPlay(MatchSnapshot snapshot)
    {
        PassingSnapshot? passing = snapshot.Passing;
        if (passing is not null)
        {
            PassDiagnostics facts = passing.Diagnostics;
            if (facts.ReleaseVelocityMetersPerSecond != default)
            {
                facts = facts with
                {
                    AimMeters = ToPlay(facts.AimMeters),
                    ReleasePositionMeters = ToPlay(facts.ReleasePositionMeters),
                    ReleaseVelocityMetersPerSecond = Direction(facts.ReleaseVelocityMetersPerSecond),
                    PredictedLandingMeters = ToPlay(facts.PredictedLandingMeters)
                };
            }

            passing = passing with { Ball = ToPlay(passing.Ball), Diagnostics = facts };
        }

        return new MatchSnapshot(snapshot.MatchId, snapshot.Tick, snapshot.Players.Select(ToPlay).ToArray(),
            passing, snapshot.Contact, snapshot.Intelligence);
    }

    internal static Vector3 ClampInsideField(Vector3 point)
    {
        float end = (float)FieldDimensions.Reference.EndLineXMeters - 0.001f;
        float side = (float)FieldDimensions.Reference.SidelineYMeters - 0.001f;
        return new Vector3(Math.Clamp(point.X, -end, end), Math.Clamp(point.Y, -side, side), point.Z);
    }
}
