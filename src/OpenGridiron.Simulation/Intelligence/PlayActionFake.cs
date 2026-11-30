// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>
/// The back's half of a play-action or boot fake. On a pass play the back's authored <c>Carry</c> is a fake: he
/// runs the same path through the exchange mesh that the run would, carries the fake downhill toward the line,
/// then picks up a free rusher or, with nobody to block, checks into the flat. The mesh is a fixed landmark taken
/// from the authored alignment, so the back never chases a quarterback who has already pulled the ball. Every
/// branch is a pure function of the play definition, the tick and committed geometry; the ball never changes
/// hands (the quarterback never issues a handoff on a pass play).
/// </summary>
internal static class PlayActionFake
{
    /// <summary>Shortest sell: a gun back already offset beside the quarterback.</summary>
    internal const int MinimumSellTicks = 30;

    /// <summary>Longest sell: a deep I or pistol back that has to run up to the mesh.</summary>
    internal const int MaximumSellTicks = 54;

    // The sell lasts as long as the back needs to reach the mesh from his authored alignment.
    private const float SellBaseTicks = 18f;
    private const float SellTicksPerMeter = 12f;

    // After the sell, the back keeps carrying the fake toward the line before he turns into a protector.
    internal const int CarryOutTicks = 36;
    private const float CarryOutDepthMeters = -0.9f;
    private const float MeshArrivalMeters = 0.45f;
    private const float MeshLateralMeters = 0.9f;
    private const float MeshExitMeters = 0.5f;
    private const float RusherScanMeters = 7.5f;
    private const float PickupReachMeters = 5.5f;
    private const float BlockContactMeters = 2.5f;
    private const float PickupEffort = -0.75f;

    /// <summary>True when the assignment is a pass play's fake carry rather than a designed handoff.</summary>
    internal static bool IsFakeCarry(PlayDefinition offense, PlayAssignment assignment) =>
        offense.Kind == PlayKind.Pass && assignment.Kind == AssignmentKind.Carry && assignment.Slot > 0;

    /// <summary>
    /// The quarterback's sell window for an authored play-action or boot pass: long enough for the back to reach
    /// the fixed mesh point from his alignment, so the fake always shows a ride before the quarterback pulls it.
    /// </summary>
    internal static int SellTicks(PlayDefinition offense)
    {
        PlaySlot? back = FindSlot(offense, 1);
        if (back is null)
        {
            return MinimumSellTicks;
        }

        float distance = Vector2.Distance(back.AlignmentMeters, MeshPoint(offense));
        return Math.Clamp((int)MathF.Round(SellBaseTicks + SellTicksPerMeter * distance), MinimumSellTicks, MaximumSellTicks);
    }

    /// <summary>
    /// The quarterback's exchange landmark: the same point <c>OffenseCoordination.QuarterbackExchangeMove</c>
    /// steers to on a pass play (no receiver exchange), so the fake and the real handoff share one look.
    /// </summary>
    internal static Vector2 QuarterbackLandmark(PlayDefinition offense)
    {
        Vector2 start = Slot(offense, 0).AlignmentMeters;
        float side = RunSide(offense);
        return start + (offense.Shotgun
            ? new Vector2(-0.12f, -side * 0.38f)
            : new Vector2(-1.72f, side * 0.38f));
    }

    /// <summary>
    /// The fixed point the back runs through: just beside the quarterback's landmark on the back's own side (an
    /// offset back) or on the run side (a back aligned straight behind the quarterback), so the quarterback can
    /// extend the ball into his pocket without the two bodies running through each other.
    /// </summary>
    internal static Vector2 MeshPoint(PlayDefinition offense)
    {
        Vector2 landmark = QuarterbackLandmark(offense);
        float backY = FindSlot(offense, 1)?.AlignmentMeters.Y ?? 0f;
        float offset = backY - Slot(offense, 0).AlignmentMeters.Y;
        float side = MathF.Abs(offset) > 0.05f ? MathF.Sign(offset) : RunSide(offense);
        return new Vector2(landmark.X - 0.15f, landmark.Y + side * MeshLateralMeters);
    }

    /// <summary>Plans the fake back for one tick.</summary>
    internal static PlayIntent PlanBack(
        PlayDefinition offense,
        MatchSnapshot previous,
        PlayerSnapshot back,
        int tick,
        out DecisionReason reason,
        out Vector2 aim)
    {
        Vector2 position = Planar(back);
        Vector2 mesh = MeshPoint(offense);
        Vector2 lane = OffensePolicy.GetRunLane(offense);
        Vector2 hole = new(CarryOutDepthMeters, lane.Y);
        Vector2 through = hole - mesh;
        through = through.LengthSquared() > 0.0001f ? Vector2.Normalize(through) : Vector2.UnitX;
        int sell = SellTicks(offense);

        // 1. Ride the mesh: run through the exchange point beside the quarterback, as the handoff would.
        Vector2 meshExit = mesh + through * MeshExitMeters;
        bool pastMesh = Vector2.Dot(position - meshExit, through) >= 0f ||
            Vector2.Distance(position, meshExit) <= MeshArrivalMeters;
        if (!pastMesh && tick < sell + CarryOutTicks)
        {
            aim = meshExit;
            reason = DecisionReason.HandoffMesh;
            return new PlayIntent(Steer(position, aim, sprint: !offense.Shotgun), default);
        }

        // 2. Carry out the fake: keep running downhill toward the hole, without the ball.
        if (tick < sell + CarryOutTicks && position.X < CarryOutDepthMeters)
        {
            aim = hole;
            reason = DecisionReason.RunLaneCommit;
            return new PlayIntent(Steer(position, aim, sprint: false), default);
        }

        // 3. Protect: pick up the nearest unblocked rusher threatening the quarterback.
        Vector2 passer = Planar(Quarterback(previous));
        PlayerSnapshot? rusher = FreeRusher(previous, back, position, passer);
        if (rusher is not null)
        {
            aim = Planar(rusher);
            reason = DecisionReason.BlitzPickup;
            ContactIntent block = Vector2.Distance(position, aim) <= BlockContactMeters
                ? ContactIntent.Block(rusher.PlayerId, PickupEffort)
                : default;
            return new PlayIntent(Steer(position, aim, sprint: false), block);
        }

        // 4. Nobody to block: check into the flat on the fake side as an outlet.
        float side = lane.Y == 0f ? MathF.Sign(position.Y == 0f ? 1f : position.Y) : MathF.Sign(lane.Y);
        aim = new Vector2(2.5f, side * 7.5f);
        reason = DecisionReason.CheckReleaseFlat;
        return new PlayIntent(Steer(position, aim, sprint: true), default);
    }

    /// <summary>
    /// True once the fake back has carried out his fake and is an eligible outlet: past the sell and the carry-out,
    /// not locked on a blocker, and clear of the pocket.
    /// </summary>
    internal static bool IsReleasedOutlet(PlayDefinition offense, int tick) =>
        tick >= SellTicks(offense) + CarryOutTicks;

    private static PlayerSnapshot? FreeRusher(
        MatchSnapshot previous, PlayerSnapshot back, Vector2 position, Vector2 passer)
    {
        PlayerSnapshot? best = null;
        float bestDistance = float.MaxValue;
        foreach (PlayerSnapshot candidate in previous.Players)
        {
            if (candidate.TeamId == back.TeamId || IsEngagedDefender(previous, candidate.PlayerId))
            {
                continue;
            }

            Vector2 at = Planar(candidate);
            float toPasser = Vector2.Distance(at, passer);
            float distance = Vector2.Distance(at, position);
            if (toPasser > RusherScanMeters || distance > PickupReachMeters || at.X > 2.5f)
            {
                continue;
            }

            if (distance < bestDistance ||
                (distance == bestDistance && best is not null && candidate.PlayerId.Value < best.PlayerId.Value))
            {
                best = candidate;
                bestDistance = distance;
            }
        }

        return best;
    }

    private static PlayerSnapshot Quarterback(MatchSnapshot previous)
    {
        foreach (PlayerSnapshot player in previous.Players)
        {
            if (player.PlayerId.Value == 1)
            {
                return player;
            }
        }

        throw new ArgumentException("The snapshot has no quarterback.", nameof(previous));
    }

    private static bool IsEngagedDefender(MatchSnapshot previous, PlayerId defender)
    {
        if (previous.Contact is { } contact)
        {
            foreach (EngagementSnapshot engagement in contact.Engagements)
            {
                if (engagement.Defender == defender)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static MoveIntent Steer(Vector2 from, Vector2 target, bool sprint)
    {
        Vector2 delta = target - from;
        float distance = delta.Length();
        if (distance <= 0.3f)
        {
            return default;
        }

        Vector2 direction = delta / distance;
        float throttle = Math.Clamp(distance / 1.25f, 0.55f, 1f);
        return new MoveIntent(Axis(direction.X * throttle), Axis(direction.Y * throttle), Sprint: sprint);
    }

    // Mirrors OffenseCoordination.RunSide so the fake and the designed handoff open to the same side.
    private static float RunSide(PlayDefinition offense)
    {
        Vector2 lane = OffensePolicy.GetRunLane(offense);
        return lane.Y == 0f
            ? MathF.CopySign(1f, -(FindSlot(offense, 1)?.AlignmentMeters.Y ?? 0f))
            : MathF.Sign(lane.Y);
    }

    private static PlaySlot Slot(PlayDefinition offense, int slot) =>
        FindSlot(offense, slot) ?? throw new ArgumentException("The play has no quarterback slot.", nameof(offense));

    private static PlaySlot? FindSlot(PlayDefinition offense, int slot)
    {
        foreach (PlaySlot candidate in offense.Slots)
        {
            if (candidate.Slot == slot)
            {
                return candidate;
            }
        }

        return null;
    }

    private static Vector2 Planar(PlayerSnapshot player) =>
        new(player.PositionMeters.X, player.PositionMeters.Y);

    private static float Axis(float value) => value == 0f ? 0f : Math.Clamp(value, -1f, 1f);
}
