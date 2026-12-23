// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Passing;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>Selects a target from committed play state for the existing team-bound defender controller.</summary>
public static class DefensiveControl
{
    public static bool CanAttemptInterception(PassingSnapshot? passing, int? attackSign = null) =>
        passing is { Ball.Phase: BallPhase.InFlight } && !IsBackwardPass(passing.Diagnostics, attackSign);

    internal static bool IsBackwardPass(PassDiagnostics pass, int? attackSign) =>
        attackSign is { } sign && pass.ReleaseVelocityMetersPerSecond != default &&
        pass.ReleaseVelocityMetersPerSecond.X * sign <= 0;

    public static PlayerId? Select(MatchSnapshot snapshot, TeamId defense, PlayerId? current = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Passing is not { } passing || snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
        {
            return null;
        }

        BallSnapshot ball = passing.Ball;
        Vector2 aim = Planar(ball.PositionMeters);
        Vector2 carrierVelocity = default;
        if (ball.Owner is { } owner)
        {
            foreach (PlayerSnapshot player in snapshot.Players)
            {
                if (player.PlayerId == owner)
                {
                    if (player.TeamId == defense)
                    {
                        return owner;
                    }

                    carrierVelocity = Planar(player.VelocityMetersPerSecond);
                    aim = Planar(player.PositionMeters) + 0.28f * carrierVelocity;
                    break;
                }
            }
        }
        else if (ball.Phase == BallPhase.InFlight)
        {
            aim = ProjectCatchPoint(ball);
        }

        PlayerId? best = null;
        float bestScore = float.PositiveInfinity;
        foreach (PlayerSnapshot player in snapshot.Players)
        {
            if (player.TeamId != defense || player.PlayerId == current)
            {
                continue;
            }

            PlayerContactSnapshot? status = ContactStatusOf(snapshot.Contact, player.PlayerId);
            if (status?.Status == ContactStatus.Downed)
            {
                continue;
            }

            Vector2 position = Planar(player.PositionMeters);
            float score = Vector2.Distance(aim, position + 0.20f * Planar(player.VelocityMetersPerSecond));
            if (Vector2.Dot(position - aim, carrierVelocity) < 0)
            {
                score += 1.25f;
            }

            score += status?.Status switch
            {
                ContactStatus.Engaged => 2.5f,
                ContactStatus.Stumbled => 3.0f,
                ContactStatus.Floored => 12.0f,
                _ => 0f
            };
            if (score < bestScore || (score == bestScore && player.PlayerId.Value < best?.Value))
            {
                bestScore = score;
                best = player.PlayerId;
            }
        }

        return best;
    }

    private static Vector2 ProjectCatchPoint(BallSnapshot ball)
    {
        // Sample the existing flight integrator once over a bounded horizon. A flat or descending
        // pass uses chest height; an already-low pass uses its next live point.
        const float dt = 1f / 60f;
        var bounds = new Vector2((float)FieldDimensions.Reference.EndLineXMeters,
            (float)FieldDimensions.Reference.SidelineYMeters);
        for (int i = 0; i < 150; i++)
        {
            BallStep step = FootballPhysics.Step(ball, FootballProperties.Reference, bounds, dt);
            if (step.GroundContact || step.OutOfBounds || (i >= 5 &&
                step.Ball.PositionMeters.Z <= 1.45f && step.Ball.VelocityMetersPerSecond.Z <= 0))
            {
                return Planar(step.SweepEnd);
            }

            ball = step.Ball;
        }

        return Planar(ball.PositionMeters);
    }

    private static PlayerContactSnapshot? ContactStatusOf(ContactSnapshot? contact, PlayerId id)
    {
        if (contact is not null)
        {
            foreach (PlayerContactSnapshot player in contact.Players)
            {
                if (player.Player == id)
                {
                    return player;
                }
            }
        }

        return null;
    }

    private static Vector2 Planar(Vector3 vector) => new(vector.X, vector.Y);
}
