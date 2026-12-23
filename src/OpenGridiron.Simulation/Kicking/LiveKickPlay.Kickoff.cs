// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Rules;

namespace OpenGridiron.Simulation.Kicking;

public sealed partial class LiveKickPlay
{
    private static readonly float[] CoverageWidths = [-23, -20.4f, -13, -9, -2.1f, 2.1f, 9, 13, 20.4f, 23];
    private static readonly float[] BlockerWidths = [-22, -13, -8.5f, 0, 8.5f, 13, 22, -17, 0, 17];
    private int _kickoffReleasedTick = -1;
    private float _kickoffReturnLandmark;

    internal static KickIntent PlanDynamicKickoff(KickerAttributes kicker, RulesetDefinition rules, ref SplitMix64 random)
    {
        const float elevation = 0.76f;
        int lane = (int)(random.Next(DrawSite.LiveKickoff, -1) % 3) - 1;
        float aim = lane * 0.16f + (Unit(ref random) - 0.5f) * 0.045f;
        float target = ScrimmageSpots.WorldX(rules.KickoffLandingZoneEndYards *
            (0.40f + Unit(ref random) * 0.20f), -1);
        float origin = ScrimmageSpots.WorldX(rules.KickoffSpotYards, 1);
        float maxSpeed = 22f + 14f * kicker.LegStrength + 0.5f * (kicker.Technique - 0.8f);
        float lift = elevation + 0.08f * (kicker.Technique - 0.8f);
        var launch = new Vector3(MathF.Cos(aim) * MathF.Cos(lift), MathF.Sin(aim) * MathF.Cos(lift), MathF.Sin(lift));
        float low = 0.5f;
        float high = 1f;
        for (int iteration = 0; iteration < 10; iteration++)
        {
            float power = (low + high) * 0.5f;
            var (landing, _, _) = PredictFlight(new Vector3(origin, 0, 0.24f), launch * (maxSpeed * power));
            if (landing.X < target)
            {
                low = power;
            }
            else
            {
                high = power;
            }
        }

        return new KickIntent(KickKind.Kickoff, (low + high) * 0.5f, aim, elevation);
    }

    /// <summary>Opening kickoff position for the kicker, coverage, blockers and returner, in that order.</summary>
    public static Vector2 DynamicKickoffAlignment(int slot, float teeX, int direction)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(slot, 21);
        if (slot == 0)
        {
            return new Vector2(teeX - direction * 1.6f, 0);
        }

        if (slot <= 10)
        {
            return new Vector2(ScrimmageSpots.WorldX(40, -direction) - direction * 0.23f,
                direction * CoverageWidths[slot - 1]);
        }

        if (slot == 21)
        {
            return new Vector2(ScrimmageSpots.WorldX(3.5f, -direction), 0);
        }

        int blocker = slot - 11;
        float depth = blocker < 7 ? 35 : blocker == 8 ? 31 : 33.5f;
        return new Vector2(ScrimmageSpots.WorldX(depth, -direction) + direction * 0.23f,
            direction * BlockerWidths[blocker]);
    }

    private void MoveDynamicKickoff()
    {
        bool released = _kickoffReleasedTick >= 0;
        if (released && _elapsedTicks == _kickoffReleasedTick + 1)
        {
            AssignKickoffBlocks();
        }

        if (_carrierIndex >= 0 && _elapsedTicks >= _nextLaneDecisionTick)
        {
            ChooseKickoffSeam(_actors[_carrierIndex]);
            _nextLaneDecisionTick = _elapsedTicks + 12;
        }

        Vector2 ball = _carrierIndex >= 0 ? Ground(_actors[_carrierIndex]) : XY(_ballPosition);
        Vector2 runnerVelocity = _carrierIndex >= 0 ? XY(_actors[_carrierIndex].Velocity) : Vector2.Zero;
        (int force, int support) = SelectKickoffPursuit(ball, runnerVelocity);
        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor actor = _actors[index];
            if (!released && actor.Role is not (LiveRole.KickoffKicker or LiveRole.KickoffReturner))
            {
                continue;
            }

            if (HasMovementControl(index) && actor.Role != LiveRole.KickoffKicker)
            {
                MoveControlled(actor);
                if (!released)
                {
                    float limit = ScrimmageSpots.WorldX(30, -_start.KickingAttackSign);
                    if ((actor.Position.X - limit) * _start.KickingAttackSign < 0)
                    {
                        actor.Position = actor.Position with { X = limit };
                        actor.Velocity = actor.Velocity with { X = 0 };
                    }
                }

                ApplyControlledContact(actor);
                continue;
            }

            if (index == _carrierIndex)
            {
                Steer(actor, new Vector2(ball.X - _start.KickingAttackSign * 5f, _returnTargetY),
                    actor.SprintSpeed * (Skilled ? BallSpeedShare : 1f), braking: false);
            }
            else if (Skilled && IsReturner(actor) && _carrierIndex < 0)
            {
                MoveReturnerUnderKick(actor);
            }
            else if (Skilled && _touched && _carrierIndex < 0 && !_ballInFlight && actor.EngagedWith < 0 &&
                Vector2.Distance(Ground(actor), ball) < 9f)
            {
                Steer(actor, XY(_ballPosition + _ballVelocity * 0.1f), actor.SprintSpeed, braking: false);
            }
            else if (IsReturner(actor) && _carrierIndex < 0)
            {
                Steer(actor, CatchTarget(actor), actor.SprintSpeed, braking: true);
            }
            else if (actor.Role == LiveRole.KickoffKicker)
            {
                if (released)
                {
                    MoveLastLineDefender(actor, ball, runnerVelocity, -8.75f);
                }
                else
                {
                    Steer(actor, new Vector2(-_start.KickingAttackSign * 0.45f,
                        Math.Clamp(_predictedLanding.Y, -Sideline + 4f, Sideline - 4f)), actor.MaxSpeed, braking: true);
                }
            }
            else if (index == force || index == support)
            {
                float lateralLeverage = index == support ? Math.Clamp(actor.Lane - ball.Y, -1.6f, 1.6f) : 0;
                DriveAtRunner(actor, ball + new Vector2(0, lateralLeverage), runnerVelocity);
            }
            else if (Skilled && actor.KickingTeam && _carrierIndex >= 0 && Vector2.Distance(Ground(actor), ball) < 8f)
            {
                DriveAtRunner(actor, ball, runnerVelocity);
            }
            else if (actor.KickingTeam)
            {
                Steer(actor, KickoffCoverageTarget(actor, ball, runnerVelocity), actor.SprintSpeed, braking: false);
            }
            else
            {
                Steer(actor, KickoffBlockTarget(actor, ball), actor.MaxSpeed, braking: false);
            }
        }
    }

    private (int Force, int Support) SelectKickoffPursuit(Vector2 runner, Vector2 runnerVelocity)
    {
        if (_carrierIndex < 0 || _elapsedTicks - _kickoffReleasedTick < 42)
        {
            return (-1, -1);
        }

        int force = -1;
        int support = -1;
        float first = 13f * 13f;
        float second = first;
        Vector2 intercept = runner + runnerVelocity * 0.24f;
        for (int i = 0; i < _actors.Length; i++)
        {
            LiveActor cover = _actors[i];
            if (cover.Role is not (LiveRole.KickoffCoverage or LiveRole.KickoffSafety) ||
                cover.EngagedWith >= 0 || _elapsedTicks < cover.MissedTackleUntilTick)
            {
                continue;
            }

            float cost = Vector2.DistanceSquared(intercept, Ground(cover));
            if (cost < first)
            {
                support = force;
                second = first;
                force = i;
                first = cost;
            }
            else if (cost < second)
            {
                support = i;
                second = cost;
            }
        }

        return (force, support);
    }

    private void AssignKickoffBlocks()
    {
        Span<bool> claimed = stackalloc bool[_actors.Length];
        claimed.Clear();
        // Set the front first, then let the off-line blockers account for the remaining lanes.
        for (int row = 0; row < 2; row++)
        {
            foreach (LiveActor blocker in _actors)
            {
                if (blocker.Role != LiveRole.KickoffBlocker || (blocker.SelectionOrder >= 18 ? 1 : 0) != row)
                {
                    continue;
                }

                float best = float.PositiveInfinity;
                for (int i = 0; i < _actors.Length; i++)
                {
                    LiveActor cover = _actors[i];
                    if (claimed[i] || cover.Role is not (LiveRole.KickoffCoverage or LiveRole.KickoffSafety))
                    {
                        continue;
                    }

                    float cost = MathF.Abs(blocker.Lane - cover.Lane) + (cover.IsSafety ? 3.5f : 0f);
                    if (cost < best)
                    {
                        best = cost;
                        blocker.KickoffAssignment = i;
                    }
                }

                if (blocker.KickoffAssignment >= 0)
                {
                    claimed[blocker.KickoffAssignment] = true;
                }
            }
        }
    }

    private Vector2 KickoffBlockTarget(LiveActor blocker, Vector2 ball)
    {
        float direction = _start.KickingAttackSign;
        float seam = _carrierIndex >= 0 ? _returnTargetY : _kickoffReturnLandmark;
        if (blocker.KickoffAssignment >= 0)
        {
            LiveActor opponent = _actors[blocker.KickoffAssignment];
            float depth = (opponent.Position.X - blocker.Position.X) * direction;
            if (depth <= 0.6f && (opponent.Position.X - ball.X) * direction <= 0.8f &&
                blocker.ReleasedOpponent != blocker.KickoffAssignment)
            {
                // Meet the defender on the ball side, with the inside shoulder protecting the return lane.
                float shoulder = Math.Clamp(seam - opponent.Position.Y, -1.15f, 1.15f);
                return Ground(opponent) + XY(opponent.Velocity) * 0.12f + new Vector2(direction * 0.62f, shoulder);
            }
        }

        // Climb in the original lane for the next level. Never chase a defender past the runner.
        float y = Math.Clamp(blocker.Lane * 0.55f + seam * 0.45f, -Sideline + 1.1f, Sideline - 1.1f);
        float x = direction * MathF.Min(ball.X * direction - 4f, blocker.Position.X * direction - 2f);
        return new Vector2(x, y);
    }

    private Vector2 KickoffCoverageTarget(LiveActor cover, Vector2 ball, Vector2 runnerVelocity)
    {
        float direction = _start.KickingAttackSign;
        float elapsed = (_elapsedTicks - _kickoffReleasedTick) * TickSeconds;
        float depth = (ball.X - cover.Position.X) * direction;
        bool edge = MathF.Abs(cover.Lane) >= 19f;
        float lateralLead = ball.Y + Math.Clamp(runnerVelocity.Y * 0.30f, -2f, 2f);
        float fit = Math.Clamp(cover.Lane * (edge ? 0.45f : 0.25f), -9.5f, 9.5f);
        if (depth < 4.0f && MathF.Abs(cover.Position.Y - ball.Y) < (edge ? 4f : 5.5f))
        {
            // Close the last few yards on the runner's hip. Recompute if they cut or run past.
            float time = Math.Clamp((Vector2.Distance(Ground(cover), ball) - 1f) /
                (cover.SprintSpeed + 2f), 0, 0.44f);
            return ball + runnerVelocity * time;
        }

        float release = Math.Clamp(elapsed * (edge ? 0.72f : 1.1f), 0, 1);
        float y = Math.Clamp(cover.Lane + (lateralLead + fit - cover.Lane) * release,
            -Sideline + 0.9f, Sideline - 0.9f);
        float x = ball.X + runnerVelocity.X * 0.24f + direction * (cover.IsSafety ? -1.5f : edge ? 0.7f : 0.15f);
        return new Vector2(x, y);
    }

    private void MoveLastLineDefender(LiveActor defender, Vector2 runner, Vector2 runnerVelocity, float depthLandmark)
    {
        float direction = _start.KickingAttackSign;
        Vector2 offset = runner - Ground(defender);
        float depth = offset.X * direction;
        if (_carrierIndex >= 0 && depth < 5.5f)
        {
            // Meet the carrier from depth. Keep the last defender on the runner's upfield side
            // until they are close enough to close, including on a cut to the sideline.
            DriveAtRunner(defender, runner, runnerVelocity);
            return;
        }

        float lateral = runner.Y + Math.Clamp(runnerVelocity.Y * 0.35f, -2f, 2f);
        float x = MathF.Min(depthLandmark, runner.X * direction - 6f) * direction;
        Steer(defender, new Vector2(x, Math.Clamp(lateral, -Sideline + 0.9f, Sideline - 0.9f)),
            defender.SprintSpeed, braking: true);
    }

    private void DriveAtRunner(LiveActor defender, Vector2 runner, Vector2 runnerVelocity)
    {
        Vector2 offset = runner - Ground(defender);
        float distance = offset.Length();
        if (distance < 0.01f)
        {
            return;
        }

        float awaySpeed = Vector2.Dot(runnerVelocity, offset / distance);
        float closing = MathF.Max(3f, defender.SprintSpeed - awaySpeed);
        float arrival = Math.Clamp((distance - defender.TackleReach) / closing, 0, 0.75f);
        if (Skilled)
        {
            // The angle, not the man: where the two of them can meet. A runner still getting going will be further on
            // than his speed says.
            float speed = runnerVelocity.Length();
            runnerVelocity *= speed > 1f ? 1f + Math.Clamp((8f - speed) / speed, 0f, 1.2f) * MathF.Min(arrival * 1.4f, 0.8f) : 1f;
            for (int pass = 0; pass < 4; pass++)
            {
                arrival = Math.Clamp((Vector2.Distance(runner + runnerVelocity * arrival, Ground(defender)) - 0.6f) / defender.SprintSpeed, 0f, 2.4f);
            }
        }

        Vector2 intercept = runner + runnerVelocity * arrival;
        intercept.X = Math.Clamp(intercept.X, -Goal, Goal);
        intercept.Y = Math.Clamp(intercept.Y, -Sideline, Sideline);
        Vector2 aim = intercept - Ground(defender);
        if (aim.LengthSquared() > 0.01f)
        {
            SteerDirection(defender, Vector2.Normalize(aim), defender.SprintSpeed);
        }
    }

    private void ChooseKickoffSeam(LiveActor carrier)
    {
        Vector2 runner = Ground(carrier);
        float best = float.NegativeInfinity;
        float chosen = _returnTargetY;
        float direction = _start.KickingAttackSign;
        for (int cut = -2; cut <= 2; cut++)
        {
            float y = Math.Clamp(runner.Y + cut * 2.65f, -Sideline + 1.5f, Sideline - 1.5f);
            float clearance = 6f;
            foreach (LiveActor cover in _actors)
            {
                float depth = (runner.X - cover.Position.X) * direction;
                if (!cover.KickingTeam || depth < -0.7f || depth > 14f)
                {
                    continue;
                }

                float closing = MathF.Max(carrier.SprintSpeed * 0.5f,
                    carrier.SprintSpeed + cover.Velocity.X * direction);
                float meetingTime = Math.Clamp(depth / closing, 0.15f, 0.75f);
                float runnerY = runner.Y + (y - runner.Y) * Math.Clamp(meetingTime / 0.60f, 0.25f, 1f);
                float coverY = cover.Position.Y + cover.Velocity.Y * meetingTime;
                float distance = MathF.Abs(coverY - runnerY) + MathF.Max(0, depth - 8f) * 0.20f;
                if (cover.EngagedWith >= 0)
                {
                    LiveActor blocker = _actors[cover.EngagedWith];
                    distance += blocker.BlockLeverage switch
                    {
                        EngagementLeverage.BlockerAdvantage => 2.9f,
                        EngagementLeverage.Neutral => 1.8f,
                        _ => 0.65f
                    };
                }

                clearance = MathF.Min(clearance, distance);
            }

            // Stay north-south unless the path through the next level is genuinely cleaner. A committed
            // return call pulls the seam toward the called lane without overriding open-field clearance.
            float score = clearance - MathF.Abs(y - runner.Y) * 0.16f -
                MathF.Abs(y - _returnTargetY) * 0.09f - MathF.Abs(y - _kickoffReturnLandmark) * 0.06f;
            if (_returnLanePreference is { } preferred)
            {
                score -= MathF.Abs(y - preferred) * 0.22f;
            }

            if (score > best)
            {
                best = score;
                chosen = y;
            }
        }

        _returnTargetY = chosen;
    }

    private void ReleaseKickoffUnits()
    {
        if (_start.Kind != KickKind.Kickoff || _kickoffReleasedTick >= 0)
        {
            return;
        }

        _kickoffReleasedTick = _elapsedTicks;
        _kickoffReturnLandmark = Math.Clamp(_ballPosition.Y, -Sideline + 4f, Sideline - 4f);
    }

    private static Vector2 Ground(LiveActor actor) => XY(actor.Position);
    private static Vector2 XY(Vector3 value) => new(value.X, value.Y);
}
