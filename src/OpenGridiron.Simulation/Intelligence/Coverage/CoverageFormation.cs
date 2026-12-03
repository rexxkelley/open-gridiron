// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Intelligence.Coverage;

internal enum OffenseSide { Left = 1, Right = -1 }
internal enum AttackDirection { PositiveX = 1, NegativeX = -1 }
internal readonly record struct EligibleReceiver(EntityId Id, bool OnLine, PositionRole Role);
internal readonly record struct DefenderBinding(EntityId Id, float Awareness);
internal readonly record struct CoveragePlayer(PlayerSnapshot Snapshot, float SprintSpeed)
{
    internal Vector2 Position => new(Snapshot.PositionMeters.X, Snapshot.PositionMeters.Y);
    internal Vector2 Velocity => new(Snapshot.VelocityMetersPerSecond.X, Snapshot.VelocityMetersPerSecond.Y);
}

internal readonly record struct SnapGeometry(
    float LineOfScrimmage, float BallY, float TackleLow, float TackleHigh, AttackDirection Attack);

internal sealed class CoverageFormation
{
    internal const float Yard = (float)FootballUnits.MetersPerYard;
    internal readonly record struct Receiver(int Player, EntityId Id, OffenseSide? Side);
    internal readonly record struct Defender(int Player, int Reaction);

    internal required Receiver[] Receivers { get; init; }
    internal required Defender[] Defenders { get; init; }
    internal required EntityId[] Roster { get; init; }
    internal required TeamId[] Teams { get; init; }
    internal required int[] Bunch { get; init; }
    internal required ReceiverKey[] Keys { get; init; }
    internal required int Quarterback { get; init; }
    internal required OffenseSide Call { get; init; }
    internal required OffenseSide Field { get; init; }
    internal required OffenseSide Strength { get; init; }
    internal required StrengthReason StrengthReason { get; init; }
    internal required Distribution Distribution { get; init; }

    internal static CoverageFormation Bind(CoverageDocument document, SnapGeometry snap,
        ReadOnlySpan<CoveragePlayer> players, EntityId quarterback, ReadOnlySpan<EligibleReceiver> eligibles,
        ReadOnlySpan<DefenderBinding> bindings, bool flip = false)
    {
        CoverageRuleset field = document.Applicability.Ruleset;
        float sideline = (float)field.Sideline;
        float end = (float)field.EndLine;
        int sign = (int)snap.Attack;
        if (!Enum.IsDefined(snap.Attack) || !(MathF.Abs(snap.LineOfScrimmage) < end &&
            -sideline <= snap.TackleLow && snap.TackleLow < snap.TackleHigh && snap.TackleHigh <= sideline &&
            snap.TackleLow <= snap.BallY && snap.BallY <= snap.TackleHigh))
        {
            throw new ArgumentException("Invalid coverage snap geometry.", nameof(snap));
        }

        int size = field.PlayersPerSide;
        if (players.Length != size * 2 || bindings.Length != size || eligibles.IsEmpty || eligibles.Length >= size)
        {
            throw new ArgumentException("Invalid coverage roster size.");
        }

        var ids = new EntityId[players.Length];
        var teams = new TeamId[players.Length];
        for (int i = 0; i < players.Length; i++)
        {
            if (!Valid(players[i])) throw new ArgumentException("Invalid coverage player.");
            ids[i] = players[i].Snapshot.EntityId;
            teams[i] = players[i].Snapshot.TeamId;
        }
        if (ids.Distinct().Count() != ids.Length) throw new ArgumentException("Duplicate coverage player.");
        int Find(EntityId id)
        {
            int index = Array.IndexOf(ids, id);
            return index >= 0 ? index : throw new ArgumentException("Missing coverage player binding.");
        }

        int qb = Find(quarterback);
        TeamId offense = teams[qb];
        TeamId defense = teams[Find(bindings[0].Id)];
        if (offense == defense || teams.Any(team => team != offense && team != defense))
        {
            throw new ArgumentException("Invalid coverage team binding.");
        }

        int seen = 1 << qb;
        var defenders = new Defender[size];
        for (int slot = 0; slot < size; slot++)
        {
            DefenderBinding binding = bindings[slot];
            int player = Find(binding.Id);
            if (teams[player] != defense || Flag(seen, player) || !(binding.Awareness is >= 0 and <= 1))
            {
                throw new ArgumentException("Invalid defender binding.");
            }
            seen |= 1 << player;
            defenders[slot] = new Defender(player, 6 + (int)Math.Round((1 - (double)binding.Awareness) * 6));
        }

        var receivers = new Receiver[eligibles.Length];
        var points = new Vector2[players.Length];
        int left = 0, right = 0, attachedLeft = 0, attachedRight = 0;
        for (int i = 0; i < eligibles.Length; i++)
        {
            EligibleReceiver binding = eligibles[i];
            int player = Find(binding.Id);
            if (teams[player] != offense || Flag(seen, player))
            {
                throw new ArgumentException("Invalid eligible receiver binding.");
            }
            seen |= 1 << player;
            Vector2 p = points[player] = players[player].Position;
            OffenseSide? side = null;
            if (!InBackfield((p.X - snap.LineOfScrimmage) * sign, p.Y, snap))
            {
                side = (p.Y - snap.BallY) * sign >= 0 ? OffenseSide.Left : OffenseSide.Right;
                int lateral = sign * (int)side.Value;
                float shoulder = lateral > 0 ? snap.TackleHigh : snap.TackleLow;
                bool attached = binding.Role == PositionRole.TightEnd && binding.OnLine &&
                    (p.Y - shoulder) * lateral is >= 0 and <= 1.5f * Yard;
                if (side == OffenseSide.Left)
                {
                    left++;
                    if (attached) attachedLeft++;
                }
                else
                {
                    right++;
                    if (attached) attachedRight++;
                }
            }
            receivers[i] = new Receiver(player, binding.Id, side);
        }

        OffenseSide fieldSide = snap.BallY * sign < 0 ? OffenseSide.Left : OffenseSide.Right;
        int advantage = (left, attachedLeft).CompareTo((right, attachedRight));
        OffenseSide strength = advantage > 0 ? OffenseSide.Left : advantage < 0 ? OffenseSide.Right : fieldSide;
        OffenseSide call = document.OrientBy switch
        {
            Orientation.Field => fieldSide,
            Orientation.Boundary => (OffenseSide)(-(int)fieldSide),
            _ => strength
        };
        if (flip) call = (OffenseSide)(-(int)call);
        var dist = new Distribution((byte)(call == OffenseSide.Left ? left : right),
            (byte)(call == OffenseSide.Left ? right : left), (byte)(eligibles.Length - left - right));
        int Group(Receiver r) => r.Side == call ? 0 : r.Side.HasValue ? 1 : 2;
        Array.Sort(receivers, (a, b) =>
        {
            int group = Group(a).CompareTo(Group(b));
            if (group != 0) return group;
            Vector2 pa = points[a.Player], pb = points[b.Player];
            int width = MathF.Abs(pb.Y - snap.BallY).CompareTo(MathF.Abs(pa.Y - snap.BallY));
            int depth = MathF.Abs(pa.X - snap.LineOfScrimmage).CompareTo(MathF.Abs(pb.X - snap.LineOfScrimmage));
            int order = a.Side.HasValue ? (width, depth).CompareTo((0, 0)) : (depth, width).CompareTo((0, 0));
            return order != 0 ? order : a.Id.Value.CompareTo(b.Id.Value);
        });

        var bunch = new int[receivers.Length];
        bool Close(int a, int b)
        {
            Vector2 delta = points[receivers[a].Player] - points[receivers[b].Player];
            return MathF.Abs(delta.X) <= 2 * Yard && MathF.Abs(delta.Y) <= 3 * Yard;
        }
        for (int a = 0; a < receivers.Length; a++)
        for (int b = a + 1; b < receivers.Length; b++)
        for (int c = b + 1; c < receivers.Length; c++)
        {
            if (receivers[a].Side is { } side && receivers[b].Side == side && receivers[c].Side == side &&
                Close(a, b) && Close(a, c) && Close(b, c))
            {
                bunch[a] |= (1 << b) | (1 << c);
                bunch[b] |= (1 << a) | (1 << c);
                bunch[c] |= (1 << a) | (1 << b);
            }
        }

        return new CoverageFormation
        {
            Receivers = receivers, Defenders = defenders, Roster = ids, Teams = teams, Bunch = bunch,
            Keys = Enumerable.Range(0, dist.Count).Select(dist.Key).ToArray(),
            Quarterback = qb, Call = call, Field = fieldSide, Strength = strength, Distribution = dist,
            StrengthReason = left != right ? StrengthReason.ReceiverCount :
                attachedLeft != attachedRight ? StrengthReason.TightEnd : StrengthReason.Balanced
        };
    }

    internal static bool Valid(CoveragePlayer player) =>
        player.Snapshot is not null && float.IsFinite(player.SprintSpeed) && player.SprintSpeed > 0;

    internal static bool Flag(int mask, int index) => (mask & (1 << index)) != 0;

    internal static bool InBackfield(float depth, float y, SnapGeometry snap) =>
        depth <= -2 * Yard && y >= snap.TackleLow && y <= snap.TackleHigh;
}

internal sealed class CoverageField(CoverageDocument document, SnapGeometry snap, OffenseSide call)
{
    private readonly float _half = (float)document.Applicability.Ruleset.Sideline;
    private readonly float _end = (float)document.Applicability.Ruleset.EndLine;
    private readonly double _available = document.Applicability.Ruleset.EndLine - (int)snap.Attack * (double)snap.LineOfScrimmage;
    private readonly float _hash = (float)(document.Applicability.Ruleset.Sideline -
        document.Applicability.Ruleset.HashInsetFromSidelineMeters);
    private readonly float _numbers = (float)(document.Applicability.Ruleset.Sideline -
        document.Applicability.NumbersInsetFromSidelineMeters);

    internal float VerticalDepth => (float)Math.Min(document.Recognition.VerticalDepthMeters, _available * 0.6);
    internal SnapGeometry Snap => snap;
    internal float Depth(Vector2 p) => (p.X - snap.LineOfScrimmage) * (int)snap.Attack;
    internal Vector2 AtDepth(float depth, float y) => new(snap.LineOfScrimmage + depth * (int)snap.Attack, y);
    internal Vector2 OffenseVector(Vector2 v) => v * (int)snap.Attack;
    internal OffenseSide SideOfBall(Vector2 p) =>
        (p.Y - snap.BallY) * (int)snap.Attack >= 0 ? OffenseSide.Left : OffenseSide.Right;
    internal int SideSign(OffenseSide side) => (int)side * (int)snap.Attack;
    internal int CalledSign(CoverageSide side) => SideSign(call) * (side == CoverageSide.Call ? 1 : -1);
    internal Vector2 Clamp(Vector2 p) =>
        Vector2.Clamp(p, new Vector2(-_end, -_half), new Vector2(_end, _half));

    internal Vector2 Landmark(Landmark p, bool drop)
    {
        int sign = CalledSign(p.Side);
        float anchor = p.Anchor switch
        {
            LateralAnchor.Ball => snap.BallY,
            LateralAnchor.Middle => 0,
            LateralAnchor.Hash => sign * _hash,
            LateralAnchor.Numbers => sign * _numbers,
            LateralAnchor.Sideline => sign * _half,
            _ => throw new ArgumentOutOfRangeException(nameof(p))
        };
        float depth = (float)p.DepthMeters;
        if (drop) depth = MathF.Min(depth, (float)(_available - FootballUnits.MetersPerYard));
        return Clamp(AtDepth(depth, anchor + sign * (float)p.OffsetOutwardMeters));
    }

    internal float LaneClamp(ZoneJob zone, float y)
    {
        if (zone.DeepLane is not { } lane) return y;
        var (lo, hi) = CoverageLoader.LaneBounds(lane);
        int sign = SideSign(call);
        return sign * Math.Clamp(sign * y, (lo / 6f - 1) * _half, (hi / 6f - 1) * _half);
    }

    internal Vector2 ZoneSpot(ZoneJob zone)
    {
        Vector2 aim = Landmark(zone.Landmark, true);
        return new Vector2(aim.X, LaneClamp(zone, aim.Y));
    }

    internal bool UnderneathWindow(ZoneJob zone, Vector2 target)
    {
        Vector2 spot = ZoneSpot(zone);
        float depth = Depth(target), drop = Depth(spot);
        return MathF.Abs(spot.Y - target.Y) <= (float)zone.HalfWidthMeters &&
            depth >= MathF.Min(-5 * CoverageFormation.Yard, drop - 8 * CoverageFormation.Yard) &&
            depth <= drop + 5 * CoverageFormation.Yard;
    }

    internal bool DeepWindow(ZoneJob zone, Vector2 target) =>
        MathF.Abs(target.Y - LaneClamp(zone, target.Y)) <= 2 * CoverageFormation.Yard;
    internal Vector2 ZoneAim(ZoneJob zone, float depth, float y) => Clamp(AtDepth(depth, LaneClamp(zone, y)));
    internal float CapDepth(ZoneJob zone, Vector2 target) =>
        MathF.Max(Depth(ZoneSpot(zone)), Depth(target) + CoverageFormation.Yard);
}
