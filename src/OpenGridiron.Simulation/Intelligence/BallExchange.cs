// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>Where the quarterback and the back meet, in play coordinates. Presentation reads it to face the exchange.</summary>
/// <param name="Quarterback">Where the quarterback stands to give the ball.</param>
/// <param name="Back">The point the back runs through, beside or in front of him.</param>
/// <param name="Side">+1 when the run goes to the offense's left, -1 to its right.</param>
/// <param name="Crosses">The back crosses in front of a quarterback who faces the line; otherwise he runs past his side.</param>
/// <param name="Counter">The back shows the other side first.</param>
public readonly record struct ExchangeMesh(Vector2 Quarterback, Vector2 Back, float Side, bool Crosses, bool Counter);

/// <summary>
/// The exchanges between a quarterback and a back: where they meet, when the ball changes hands, and the option, toss
/// and draw concepts. The ball changes hands as the two pass each other, never across open grass. Positions are play
/// coordinates (+X toward the defense, +Y left).
/// </summary>
public static class BallExchange
{
    /// <summary>From the start of a pitch until the ball leaves his hands.</summary>
    internal const int PitchTicks = 9;

    /// <summary>The draw shows a pass for this long before he turns to the back.</summary>
    internal const int DrawSellTicks = 26;

    private const float GapMeters = 0.66f;
    private const float TouchMeters = 0.74f;
    private const float CloseMeters = 1f;
    private const float MeshReadMeters = 1f;
    private const float CounterTicks = 15;
    private const float PitchBallSpeed = 8.6f;
    private const float PitchBackSpeed = 7f;
    private const float PitchHeightMeters = 1.08f;
    private const float KeepRoomMeters = 2.5f;

    /// <summary>True when the ball goes to the back through the air: a toss sweep or the pitch of a speed option.</summary>
    public static bool Pitches(PlayDefinition offense) => offense.Concept is PlayConcept.Toss or PlayConcept.SpeedOption;

    /// <summary>True for the calls on which the quarterback decides whether to keep it.</summary>
    public static bool IsOption(PlayDefinition offense) =>
        offense.Concept is PlayConcept.ReadOption or PlayConcept.SpeedOption or PlayConcept.RunPassOption;

    /// <summary>The slot of the back who takes the ball, or is faked to; -1 when the call has none.</summary>
    public static int BackSlot(PlayDefinition offense)
    {
        foreach (PlayAssignment assignment in offense.Assignments)
        {
            if (assignment.Kind == AssignmentKind.Carry && assignment.Slot > 0)
            {
                return assignment.Slot;
            }
        }

        return -1;
    }

    /// <summary>The meeting point of a call with a back to give to or fake to.</summary>
    public static ExchangeMesh Mesh(PlayDefinition offense)
    {
        ArgumentNullException.ThrowIfNull(offense);
        int slot = BackSlot(offense);
        Vector2 start = Align(offense, 0), back = Align(offense, slot), lane = OffensePolicy.GetRunLane(offense);
        float side = lane.Y == 0f ? MathF.CopySign(1f, -back.Y) : MathF.Sign(lane.Y);
        float offset = back.Y - start.Y;
        if (offense.Concept == PlayConcept.Toss)
        {
            Vector2 opened = start + new Vector2(-1f, side * 0.2f);
            return new ExchangeMesh(opened, new Vector2(back.X + 0.4f, back.Y + side * 3.2f), side, false, false);
        }

        if (offense.Concept == PlayConcept.SpeedOption)
        {
            return new ExchangeMesh(start, back, side, false, false);
        }

        float depth = offense.Concept == PlayConcept.Draw ? -0.75f : -0.12f;
        if (offense.Shotgun && (slot > 1 || MathF.Abs(offset) > 0.5f && back.X > start.X - 1.2f))
        {
            Vector2 stand = start + new Vector2(depth, 0f);
            // A back going to the other side runs across his face; one going to his own side runs past his hip.
            bool crosses = slot > 1 || MathF.Sign(offset) != side;
            return new ExchangeMesh(stand,
                stand + (crosses ? new Vector2(GapMeters, 0f) : new Vector2(0.1f, MathF.Sign(offset) * GapMeters)),
                side, crosses, false);
        }

        if (slot > 1)
        {
            // An end around comes behind him.
            Vector2 stand = start + new Vector2(-1f, -side * 0.75f);
            return new ExchangeMesh(stand, stand + new Vector2(-GapMeters, 0f), side, false, false);
        }

        float x = start.X - (offense.Shotgun ? 0.12f : 1.72f);
        float path = back.Y + (lane.Y - back.Y) * Math.Clamp((x - back.X) / MathF.Max(0.5f, lane.X - back.X), 0f, 1f);
        // Behind a fullback there is another man to let by first.
        float room = side * (offense.Slots.Any(static slot => slot.Role == PositionRole.Fullback) ? GapMeters + 0.45f : GapMeters);
        var place = new Vector2(x, Math.Clamp(path - room, start.Y - 0.8f, start.Y + 0.8f));
        return new ExchangeMesh(place, place + new Vector2(0f, side * GapMeters), side, false,
            MathF.Sign(offset) == -side && MathF.Abs(offset) > 0.4f);
    }

    internal static MoveIntent QuarterbackMove(PlayDefinition offense, Vector2 position)
    {
        Vector2 delta = (Mesh(offense).Quarterback - position) * 1.3f;
        return new MoveIntent(Axis(delta.X), Axis(delta.Y), Sprint: false, KeepFacing: offense.Shotgun);
    }

    /// <summary>
    /// The back without the ball: through the meeting point and on into his lane at a run, whether he is to get it or
    /// only to look like it. He waits for a quarterback who is still after a bad snap.
    /// </summary>
    internal static PlayIntent PlanBack(PlayDefinition offense, MatchSnapshot previous, PlayerSnapshot back, int tick,
        int readyTick, out DecisionReason reason, out Vector2 aim)
    {
        ExchangeMesh mesh = Mesh(offense);
        Vector2 lane = OffensePolicy.GetRunLane(offense), position = Planar(back), passer = Planar(previous.Players[0]);
        Vector2 start = Align(offense, BackSlot(offense));
        reason = DecisionReason.HandoffMesh;
        if (offense.Concept == PlayConcept.SpeedOption)
        {
            // A step behind the ball and far enough outside it that one man cannot take them both.
            aim = new Vector2(MathF.Min(passer.X - 1.4f, -1.2f), passer.Y + mesh.Side * 4.2f);
            Vector2 pace = (PlanarVelocity(previous.Players[0]) + (aim - position) * 1.7f) / PitchBackSpeed;
            float over = MathF.Max(1f, pace.Length());
            return new PlayIntent(new MoveIntent(Axis(pace.X / over), Axis(pace.Y / over), Sprint: false), default);
        }

        if (offense.Concept == PlayConcept.Draw && tick < DrawSellTicks - 4)
        {
            aim = start + new Vector2(0.35f, 0f);
            reason = DecisionReason.PassSetAnchor;
            return new PlayIntent(new MoveIntent(Axis((aim.X - position.X) * 0.7f), 0f, Sprint: false, KeepFacing: true), default);
        }

        if (mesh.Counter && tick < CounterTicks)
        {
            aim = start + new Vector2(0.5f, -mesh.Side * 1.1f);
            return Run(position, aim, sprint: false);
        }

        Vector2 point = offense.Concept == PlayConcept.Toss ? mesh.Back : passer + (mesh.Back - mesh.Quarterback);
        Vector2 through = Vector2.Normalize(point - start);
        bool held = previous.Passing?.Ball.Owner == previous.Players[0].PlayerId;
        if (Vector2.Dot(position - point, through) < -0.3f && (held || offense.Kind == PlayKind.Pass))
        {
            aim = point;
            float gap = Vector2.Distance(position, point);
            if (tick < readyTick - 4 && gap < 1.3f)
            {
                return new PlayIntent(new MoveIntent(Axis((point.X - position.X) * 0.3f), Axis((point.Y - position.Y) * 0.3f), false), default);
            }

            // Aim past the point, so he does not slow down for it.
            return Run(position, point + through * 0.8f, sprint: !offense.Shotgun || BackSlot(offense) > 1);
        }

        aim = new Vector2(MathF.Max(lane.X, position.X + 2f), lane.Y);
        reason = DecisionReason.RunLaneCommit;
        return Run(position, aim, sprint: !offense.Shotgun || BackSlot(offense) > 1);
    }

    /// <summary>True while a back on his way has yet to reach a quarterback who decides at the mesh.</summary>
    internal static bool StillMeshing(PlayDefinition offense, MatchSnapshot previous)
    {
        int slot = BackSlot(offense);
        return slot > 0 &&
            Vector2.Distance(Planar(previous.Players[0]), Planar(previous.Players[slot])) > MeshReadMeters &&
            !Past(previous.Players[0], previous.Players[slot]);
    }

    /// <summary>
    /// The tick the ball changes hands: as they pass, or as soon as they start to part. Until then he goes on holding
    /// it out to him.
    /// </summary>
    internal static bool Meets(PlayerSnapshot passerBefore, PlayerSnapshot backBefore,
        PlayerSnapshot passer, PlayerSnapshot back)
    {
        float before = Vector2.Distance(Planar(passerBefore), Planar(backBefore));
        float now = Vector2.Distance(Planar(passer), Planar(back));
        return now <= TouchMeters || now >= before && now <= CloseMeters || Past(passer, back);
    }

    /// <summary>The concepts this class plans for the quarterback, as opposed to only shaping the exchange.</summary>
    internal static bool Plans(PlayDefinition offense) =>
        offense.Concept is PlayConcept.Toss or PlayConcept.Draw or PlayConcept.ReadOption or PlayConcept.SpeedOption;

    internal static PlayIntent PlanQuarterback(PlayDefinition offense, MatchSnapshot previous, int tick,
        PlayerIntelligenceProfile profile, bool kept, out DecisionTrace decision, out PlayerDecisionDiagnostic diagnostic,
        out bool keeps)
    {
        PlayerSnapshot passer = previous.Players[0], back = previous.Players[BackSlot(offense)];
        Vector2 position = Planar(passer), at = Planar(back);
        ExchangeMesh mesh = Mesh(offense);
        keeps = kept;
        decision = DecisionTrace.Handoff;
        diagnostic = new PlayerDecisionDiagnostic(passer.PlayerId, DecisionReason.HandoffMesh, back.PlayerId, at);
        if (!kept && tick <= OffenseCoordination.ExchangeEnd(offense))
        {
            bool open = OffenseCoordination.IsExchangeOpen(offense, tick);
            switch (offense.Concept)
            {
                case PlayConcept.Draw when tick < DrawSellTicks:
                    decision = DecisionTrace.Dropback;
                    diagnostic = new PlayerDecisionDiagnostic(passer.PlayerId, DecisionReason.DropbackTiming, null, position);
                    return new PlayIntent(new MoveIntent(position.X > mesh.Quarterback.X ? -0.45f : 0f, 0f, false, KeepFacing: true), default);
                case PlayConcept.Toss:
                case PlayConcept.Draw:
                    return new PlayIntent(QuarterbackMove(offense, position), default,
                        open && (offense.Concept == PlayConcept.Draw || CanPitch(position, at)) ? BallIntent.Handoff(back.PlayerId) : default);
                case PlayConcept.ReadOption:
                    if (StillMeshing(offense, previous) || !Crashes(offense, previous, mesh, ReadKey(offense, previous)))
                    {
                        return new PlayIntent(QuarterbackMove(offense, position), default,
                            open && !StillMeshing(offense, previous) ? BallIntent.Handoff(back.PlayerId) : default);
                    }

                    break;
                case PlayConcept.SpeedOption:
                    int key = ReadKey(offense, previous);
                    Vector2 man = key < 0 ? new Vector2(8f, 0f) : Planar(previous.Players[key]);
                    // Where he will be when the ball is out of the hand.
                    Vector2 closing = key < 0 ? default : PlanarVelocity(previous.Players[key]) - PlanarVelocity(passer);
                    float room = Vector2.Distance(man + closing * 0.32f, position);
                    bool committed = room < 2.1f && Vector2.Distance(man, position) < Vector2.Distance(man, at);
                    if (open && committed && CanPitch(position, at))
                    {
                        return new PlayIntent(Seek(position, position + new Vector2(0.5f, mesh.Side)), default, BallIntent.Handoff(back.PlayerId));
                    }

                    // At him until he takes the pitch away or the corner is there.
                    if (position.X < -0.9f && MathF.Abs(position.Y) < 7.5f)
                    {
                        decision = DecisionTrace.Read;
                        var corner = new Vector2(-0.6f, mesh.Side * MathF.Max(4.8f, key < 0 ? 0f : mesh.Side * man.Y + 0.4f));
                        return new PlayIntent(Seek(position, corner) with { Sprint = tick > 18 }, default);
                    }

                    break;
            }
        }

        keeps = true;
        decision = DecisionTrace.Carry;
        float outside = offense.Concept == PlayConcept.ReadOption ? -mesh.Side * 5.4f : mesh.Side * 1f;
        var target = new Vector2(position.X + 9f, offense.Concept is PlayConcept.ReadOption && position.X < 0f
            ? outside : position.Y + (offense.Concept == PlayConcept.SpeedOption ? outside : 0f));
        MoveIntent run = OffenseCoordination.PlanBallCarrier(offense, previous, passer, target, profile, out DecisionReason why, out Vector2 aim);
        if (offense.Concept == PlayConcept.ReadOption && position.X < -1.5f && MathF.Abs(position.Y) < 4.2f)
        {
            // Around the man he read, not into him.
            aim = new Vector2(-1f, outside);
            run = Seek(position, aim) with { Sprint = true };
        }

        diagnostic = new PlayerDecisionDiagnostic(passer.PlayerId, why, null, aim);
        return new PlayIntent(run, default);
    }

    /// <summary>After giving it he carries out the fake: away from the run, looking like he has it.</summary>
    internal static MoveIntent CarryOut(PlayDefinition offense, long since) => since > 55 ? default :
        new MoveIntent(offense.Concept == PlayConcept.Toss ? 0.1f : -0.12f,
            Axis((offense.Concept == PlayConcept.Toss ? 0.4f : since < 12 ? -0.3f : -0.62f) * Mesh(offense).Side), Sprint: false);

    /// <summary>
    /// The defender an option leaves unblocked for the quarterback to read: the end man on the side he would keep to, or
    /// on the play side of a speed option. Index into the players, or -1.
    /// </summary>
    internal static int ReadKey(PlayDefinition offense, MatchSnapshot previous)
    {
        if (offense.Concept is not (PlayConcept.ReadOption or PlayConcept.SpeedOption))
        {
            return -1;
        }

        float side = offense.Concept == PlayConcept.SpeedOption ? Mesh(offense).Side : -Mesh(offense).Side;
        int best = -1;
        float width = 1.6f;
        for (int slot = offense.Slots.Count; slot < previous.Players.Count; slot++)
        {
            Vector2 at = Planar(previous.Players[slot]);
            // Rushing past does not take him out of the read.
            if (at.X < 2.2f && at.X > -8f && at.Y * side > width && at.Y * side < 6.5f)
            {
                width = at.Y * side;
                best = slot;
            }
        }

        return best;
    }

    /// <summary>He has come down inside after the back, so there is nobody outside: keep it.</summary>
    private static bool Crashes(PlayDefinition offense, MatchSnapshot previous, ExchangeMesh mesh, int key)
    {
        if (key < 0)
        {
            return true;
        }

        Vector2 passer = Planar(previous.Players[0]);
        PlayerSnapshot man = previous.Players[key];
        Vector2 soon = Planar(man) + PlanarVelocity(man) * 0.3f;
        // The way round him: out to the edge, then up.
        Vector2 turn = new(passer.X + 2f, passer.Y - mesh.Side * 4.4f);
        return Vector2.Distance(soon, turn) > KeepRoomMeters && (soon.Y - passer.Y) * -mesh.Side < 3f;
    }

    private static bool CanPitch(Vector2 passer, Vector2 back) =>
        Vector2.Distance(passer, back) is > 2.2f and < 8f && back.X < passer.X + 0.1f;

    /// <summary>Whether a pitch may start: a teammate level with or behind him, near enough to reach.</summary>
    internal static bool CanPitch(PlayerSnapshot passer, PlayerSnapshot back, int attackSign) =>
        CanPitch(Planar(passer) * attackSign, Planar(back) * attackSign);

    /// <summary>The velocity that puts the ball in the back's hands where he will be; never forward.</summary>
    internal static Vector3 PitchVelocity(Vector3 origin, PlayerSnapshot passer, PlayerSnapshot back, float pressure, int attackSign, ref SplitMix64 rng,
        out Vector3 aim)
    {
        Vector3 at = back.PositionMeters, going = back.VelocityMetersPerSecond;
        // Thrown on the run it has his own speed behind it.
        float ballSpeed = PitchBallSpeed + 0.8f * PlanarVelocity(passer).Length();
        float pace = MathF.Max(1f, going.Length()), seconds = 0.4f;
        aim = default;
        for (int pass = 0; pass < 3; pass++)
        {
            // He is still getting up to speed.
            going = back.VelocityMetersPerSecond * (MathF.Min(MathF.Max(pace, 5.6f), pace + 2.4f * seconds) / pace);
            aim = new Vector3(at.X + going.X * seconds, at.Y + going.Y * seconds, PitchHeightMeters);
            seconds = Math.Clamp(Vector2.Distance(new Vector2(aim.X, aim.Y), new Vector2(origin.X, origin.Y)) / ballSpeed, 0.26f, 0.75f);
        }

        float error = 0.09f + 0.26f * pressure;
        aim.X += Wander(ref rng);
        aim.Y += Wander(ref rng);
        aim.Z += Wander(ref rng) * 0.8f;
        Vector3 velocity = (aim - origin) / seconds + new Vector3(0f, 0f, 0.5f * 9.81f * seconds);
        velocity.X = attackSign * MathF.Min(-0.05f, velocity.X * attackSign);
        return velocity;

        float Wander(ref SplitMix64 draws) =>
            (float)(draws.NextUnitInterval(DrawSite.BallExchange, back.PlayerId.Value) - 0.5) * 2f * error;
    }

    /// <summary>The back runs onto a pitch in the air, to be where it comes down when it does.</summary>
    internal static MoveIntent TrackPitch(PlayerSnapshot back, BallSnapshot ball, Vector3 aim, PlayerPhysicalProperties physical)
    {
        Vector2 going = PlanarVelocity(back), landing = new(aim.X, aim.Y);
        float left = Vector2.Distance(landing, new Vector2(ball.PositionMeters.X, ball.PositionMeters.Y)) /
            MathF.Max(1f, new Vector2(ball.VelocityMetersPerSecond.X, ball.VelocityMetersPerSecond.Y).Length());
        float pace = left < 0.12f ? going.Length() : Math.Clamp(Vector2.Distance(landing, Planar(back)) / left, 1f, 9f);
        Vector2 toward = landing + going * 0.4f - Planar(back);
        bool sprint = pace > physical.MaxSpeedMetersPerSecond;
        Vector2 axis = toward.LengthSquared() < 0.01f ? default : Vector2.Normalize(toward) *
            Math.Clamp(pace / (sprint ? physical.MaxSprintSpeedMetersPerSecond : physical.MaxSpeedMetersPerSecond), 0f, 1f);
        return new MoveIntent(Axis(axis.X), Axis(axis.Y), sprint);
    }

    /// <summary>Chance that the ball is on the ground instead of in the back's arms: mostly when somebody is in the mesh.</summary>
    internal static float MuffChance(float nearestDefenderMeters, bool held) => held ? 0.12f : nearestDefenderMeters < 1.1f ? 0.07f : 0.003f;

    private static bool Past(PlayerSnapshot passer, PlayerSnapshot back)
    {
        // Runs mirror with the direction of attack, and distance does not: measured along the back's own path.
        Vector2 going = PlanarVelocity(back);
        return going.LengthSquared() > 1f && Vector2.Dot(Planar(back) - Planar(passer), going) > 0f &&
            Vector2.Distance(Planar(back), Planar(passer)) < OffenseCoordination.HandoffReachMeters;
    }

    private static PlayIntent Run(Vector2 from, Vector2 to, bool sprint) => new(Seek(from, to) with { Sprint = sprint }, default);

    private static MoveIntent Seek(Vector2 from, Vector2 to)
    {
        Vector2 delta = to - from;
        float distance = delta.Length();
        if (distance < 0.15f)
        {
            return default;
        }

        Vector2 axis = delta / distance * Math.Clamp(distance / 1.1f, 0.3f, 1f);
        return new MoveIntent(Axis(axis.X), Axis(axis.Y), Sprint: false);
    }

    private static Vector2 Align(PlayDefinition offense, int slot)
    {
        foreach (PlaySlot candidate in offense.Slots)
        {
            if (candidate.Slot == slot)
            {
                return candidate.AlignmentMeters;
            }
        }

        throw new ArgumentException("The call has no quarterback or no back to give the ball to.", nameof(offense));
    }

    private static Vector2 Planar(PlayerSnapshot player) => new(player.PositionMeters.X, player.PositionMeters.Y);

    private static Vector2 PlanarVelocity(PlayerSnapshot player) => new(player.VelocityMetersPerSecond.X, player.VelocityMetersPerSecond.Y);

    private static float Axis(float value) => value == 0f ? 0f : Math.Clamp(value, -1f, 1f);
}
