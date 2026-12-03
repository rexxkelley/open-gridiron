// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using static OpenGridiron.Simulation.Intelligence.Coverage.CoverageFormation;

namespace OpenGridiron.Simulation.Intelligence.Coverage;

internal sealed partial class CoveragePlanner
{
    private readonly record struct Aim(
        Vector2 Point, RuleDecision Rule, int? Target = null, ContactRequest? Contact = null,
        bool Sprint = false, bool Square = true);

    private DefenderDecision Decision(in Tick t, int slot)
    {
        int player = DefenderPlayer(slot);
        CoveragePlayer pose = t.Players[player];
        Aim aim = !t.Live(player) ? new Aim(pose.Position, new(CoverageRule.Inactive)) :
            t.Mode == Mode.Suspended ? new Aim(pose.Position, new(CoverageRule.Suspended)) :
            BreakOnBall(t, slot) is { } point ? new Aim(point, new(CoverageRule.BreakOnBall), Sprint: true, Square: false) :
            JobAim(t, slot, pose);
        Vector2 clamped = _field.Clamp(aim.Point);
        return new DefenderDecision(slot, pose.Snapshot.EntityId,
            aim.Target is { } target ? _formation.Receivers[target].Id : null,
            aim.Target is { } receiver ? Owner(receiver) : null, aim.Rule, clamped,
            aim.Rule.Kind is CoverageRule.Inactive or CoverageRule.Suspended
                ? default : Movement(pose.Position, clamped, aim.Sprint, aim.Square), aim.Contact);
    }

    private Vector2? BreakOnBall(in Tick t, int slot)
    {
        if (t.Mode != Mode.Flight || _defenders[slot].GreenDog || JobAt(slot) is not (ZoneJob or ManJob)) return null;
        BallSnapshot ball = t.Signals.Ball;
        var position = new Vector2(ball.PositionMeters.X, ball.PositionMeters.Y);
        var velocity = new Vector2(ball.VelocityMetersPerSecond.X, ball.VelocityMetersPerSecond.Y);
        Vector2 point = _field.Clamp(position + velocity * 0.15f);
        return ball.PositionMeters.Z <= 3 && InReach(t, slot, point, 0.45f) ? point : null;
    }

    private Aim JobAim(in Tick t, int slot, CoveragePlayer pose)
    {
        if (_defenders[slot].Claim is { } claim) return OwnAim(t, slot, pose, claim);
        switch (JobAt(slot))
        {
            case ManJob { GreenDog: { } dog } when _defenders[slot].GreenDog:
                return RushAim(t, slot, pose.Position, dog, new(CoverageRule.GreenDog));
            case ManJob:
                var point = new Vector2(pose.Position.X, (pose.Position.Y + t.Qb.Position.Y) * 0.5f);
                return _notes[slot] is { } note ? new Aim(point, note.Rule, note.Target) :
                    new Aim(point, new(CoverageRule.Landmark));
            case ZoneJob zone:
                return ZoneAim(t, slot, zone);
            case RushLane rush:
                foreach (Stunt stunt in _check.Stunts.AsSpan())
                {
                    if (stunt.LooperSlot != slot) continue;
                    var looping = new RuleDecision(CoverageRule.Rush, RelatedSlot: stunt.PenetratorSlot, Gap: rush.Gap,
                        Contain: rush.Contain);
                    // Hold the jab until the penetrator has crossed his face, then loop behind him.
                    return t.Elapsed < stunt.DelayTicks
                        ? new Aim(_field.Landmark(rush.Path[0], false), looping, Sprint: true, Square: false)
                        : RushAim(t, slot, pose.Position, rush, looping);
                }
                return RushAim(t, slot, pose.Position, rush, new(CoverageRule.Rush, Gap: rush.Gap, Contain: rush.Contain));
            case SpyJob spy:
                if (t.Signals.Read == PlayRead.Scramble)
                    return new Aim(t.Qb.Position, new(CoverageRule.Scramble), Sprint: true, Square: false);
                Vector2 spot = _field.Landmark(spy.Landmark, true);
                float width = (float)spy.HalfWidthMeters;
                return new Aim(new Vector2(spot.X, Math.Clamp(t.Qb.Position.Y, spot.Y - width, spot.Y + width)),
                    new(CoverageRule.Spy));
            default:
                throw new InvalidOperationException("Unknown coverage job.");
        }
    }

    private Aim OwnAim(in Tick t, int slot, CoveragePlayer pose, Claim claim)
    {
        RouteRecognition route = _recognition[claim.Target];
        CoveragePlayer target = Target(t, claim.Target);
        var tracking = route.Track(target, t.Elapsed, _formation.Defenders[slot].Reaction, Dt);
        ManJob? man = JobAt(slot) as ManJob;
        RuleDecision rule = man is not null ? new(CoverageRule.Man, Technique: man.Technique) :
            claim.Source is { } source ? new(CoverageRule.Match, source.Ordinal, source.Action) : new(CoverageRule.Own);

        Vector2 aim = LeverageAim(t, claim.Target, tracking.Position, claim.Leverage);
        if (!route.Released)
        {
            float depth = _field.Depth(aim);
            float start = _field.Depth(tracking.Position) + (float)(man?.CushionMeters ?? 0);
            float extra = man?.Technique switch
            {
                ManTechnique.Bail => MathF.Max(start, _field.Depth(pose.Position) + 0.75f * Yard),
                ManTechnique.Off or ManTechnique.Press => MathF.Max(depth, start),
                _ => depth
            };
            aim = _field.AtDepth(extra, aim.Y);
        }
        else
        {
            var lead = new Vector2(0.25f * Yard);
            aim += Vector2.Clamp(tracking.Velocity * 0.08f, -lead, lead);
        }

        bool press = man?.Technique == ManTechnique.Press && _field.Depth(target.Position) <= 5 * Yard &&
            route.BreakTick is null && CanContact(t, slot, target.Position);
        return new Aim(aim, _notes[slot]?.Rule ?? rule, claim.Target, press ? ContactRequest.Press : null,
            route.Released, !route.Released && man?.Technique != ManTechnique.Bail);
    }

    private Vector2 LeverageAim(in Tick t, int target, Vector2 point, Leverage leverage)
    {
        OffenseSide side = _recognition[target].Side(_formation.Receivers[target].Side, _field, Target(t, target).Position);
        var (width, depth) = leverage.Position switch
        {
            LeveragePosition.Inside => (-1f, 0.15f),
            LeveragePosition.Outside => (1f, 0.15f),
            LeveragePosition.HeadUp => (0f, 0.15f),
            LeveragePosition.Trail => (0f, -1f),
            LeveragePosition.InsideTrail => (-1f, -1f),
            LeveragePosition.OutsideTrail => (1f, -1f),
            LeveragePosition.InsideTop => (-1f, 1f),
            LeveragePosition.OutsideTop => (1f, 1f),
            LeveragePosition.InsideLow => (-1f, -0.75f),
            LeveragePosition.OutsideLow => (1f, -0.75f),
            _ => throw new ArgumentOutOfRangeException(nameof(leverage))
        };
        if (leverage.HelpSlot is { } helper && !HelpAvailable(t, helper, target)) depth = MathF.Max(depth, 1);
        return _field.AtDepth(_field.Depth(point) + depth * Yard,
            point.Y + width * _field.SideSign(side) * 0.75f * Yard);
    }

    private bool HelpAvailable(in Tick t, int slot, int target)
    {
        int player = DefenderPlayer(slot);
        if (JobAt(slot) is not ZoneJob zone || !t.Live(player) ||
            _defenders[slot].Claim is { } claim && claim.Target != target ||
            _selected[slot] is { Action: Drive or Carry } pick && pick.Target != target)
            return false;

        Vector2 receiver = Target(t, target).Position;
        return _field.Depth(t.Players[player].Position) >= _field.Depth(receiver) - Yard &&
            (zone.DeepLane.HasValue ? MathF.Abs(receiver.Y - _field.LaneClamp(zone, receiver.Y)) <= 8 * Yard :
            _field.UnderneathWindow(zone, receiver));
    }

    private Aim ZoneAim(in Tick t, int slot, ZoneJob zone)
    {
        if (_notes[slot] is { } note)
        {
            Vector2 point = note.Rule.Kind == CoverageRule.ShortStopSwitch ? Target(t, note.Target).Position :
                ZoneFallback(t, slot, zone).Point;
            return new Aim(point, note.Rule, note.Target);
        }
        if (_selected[slot] is { } pick && TransientAim(t, slot, zone, pick) is { } aim) return aim;

        if (t.Mode == Mode.Read && t.Elapsed <= _settings.EarlyReadTicks)
        {
            foreach (PressureReplacement replacement in _check.PressureReplacements.AsSpan())
            {
                if (replacement.DropperSlot != slot) continue;
                var blitz = (RushLane)JobAt(replacement.BlitzerSlot);
                int hot = Index(replacement.HotRead);
                Vector2 target = Target(t, hot).Position;
                Vector2 seam = _field.Landmark(blitz.Path[0], false);
                Vector2 spot = _field.ZoneSpot(zone);
                float blend = (float)t.Elapsed / _settings.EarlyReadTicks;
                Vector2 opening = Vector2.Lerp(seam, spot, blend);
                opening.X = spot.X;
                if (t.Live(ReceiverPlayer(hot)) && _field.UnderneathWindow(zone, target))
                    opening.Y = (opening.Y + target.Y) * 0.5f;
                return new Aim(opening, new(CoverageRule.PressureReplacement, RelatedSlot: replacement.BlitzerSlot), hot);
            }
        }
        return ZoneFallback(t, slot, zone);
    }

    private Aim? TransientAim(in Tick t, int slot, ZoneJob zone, RuleMatch pick)
    {
        Vector2 p = Target(t, pick.Target).Position;
        Vector2 spot = _field.ZoneSpot(zone);
        var rule = new RuleDecision(CoverageRule.Match, pick.Ordinal, pick.Action);
        switch (pick.Action)
        {
            case Cap cap:
                Vector2 top = LeverageAim(t, pick.Target, p, cap.Leverage);
                return new Aim(_field.ZoneAim(zone, _field.CapDepth(zone, p), top.Y), rule, pick.Target);
            case Support support when Owner(pick.Target).HasValue || _field.UnderneathWindow(zone, p):
                Vector2 hip = LeverageAim(t, pick.Target, p, support.Leverage);
                return new Aim(_field.ZoneAim(zone, _field.Depth(hip), hip.Y), rule, pick.Target);
            case Wall when _field.Depth(p) <= _field.Depth(spot) + 1.5f * Yard &&
                MathF.Abs(p.Y - spot.Y) <= (float)zone.HalfWidthMeters + Yard &&
                InReach(t, slot, p, UnderneathReachSeconds):
                float width = (float)zone.HalfWidthMeters;
                Vector2 wall = _field.ZoneAim(zone, MathF.Max(_field.Depth(p) + 0.5f * Yard, 0),
                    Math.Clamp(p.Y, spot.Y - width, spot.Y + width));
                return new Aim(wall, rule, pick.Target, CanContact(t, slot, p) ? ContactRequest.Wall : null);
            case Drive drive when zone.Eyes != ZoneEyes.Quarterback || QbKeys(t, p):
                if (UnderneathRead(t, slot, zone, drive.Receiver, pick.Target) is not { } target) return null;
                return new Aim(_field.ZoneAim(zone, _field.Depth(target) + 0.5f * Yard, target.Y),
                    rule, pick.Target, Sprint: true, Square: false);
            default:
                return null;
        }
    }

    private bool CanContact(in Tick t, int slot, Vector2 point)
    {
        int player = DefenderPlayer(slot);
        const float range = 1.5f * Yard;
        return t.Mode == Mode.Read && Flag(t.Signals.ContactPermitted, player) &&
            Vector2.DistanceSquared(t.Players[player].Position, point) <= range * range;
    }

    private static bool QbKeys(in Tick t, Vector2 target)
    {
        Vector2 offset = target - t.Qb.Position;
        return Vector2.Dot(t.QbEyes, offset) >= 0.85f * offset.Length();
    }

    private Aim ZoneFallback(in Tick t, int slot, ZoneJob zone)
    {
        Vector2 spot = _field.ZoneSpot(zone);
        var rule = new RuleDecision(CoverageRule.Landmark);
        if (t.Mode == Mode.Flight) return new Aim(spot, rule);

        if (zone.Eyes == ZoneEyes.RunPass && t.Signals.Read == PlayRead.Undeclared &&
            t.Signals.Ball.Phase != BallPhase.Preparing && _field.OffenseVector(t.Qb.Velocity).X > -1)
        {
            bool released = false;
            foreach (RouteRecognition route in _recognition) released |= route.Released;
            if (!released)
                return new Aim(_field.ZoneAim(zone, MathF.Min(_field.Depth(spot), 8 * Yard), spot.Y), rule);
        }

        if (zone.DeepLane.HasValue) return new Aim(DeepAim(t, zone, spot), rule);
        if (zone.Eyes != ZoneEyes.Quarterback)
        {
            foreach (ReceiverKey key in zone.Reads.AsSpan())
            {
                int index = Index(key);
                Vector2 p = Target(t, index).Position;
                if (_recognition[index].Released && t.Live(ReceiverPlayer(index)) &&
                    _field.UnderneathWindow(zone, p) && InReach(t, slot, p, 1))
                    return new Aim(new Vector2(spot.X, (spot.Y + p.Y) * 0.5f), rule);
            }
        }
        return new Aim(spot, rule);
    }

    private Vector2 DeepAim(in Tick t, ZoneJob zone, Vector2 spot)
    {
        (float Score, Vector2 Point)? first = null, second = null;
        for (int index = 0; index < _recognition.Length; index++)
        {
            if (!t.Live(ReceiverPlayer(index)) || !_recognition[index].Released) continue;
            CoveragePlayer target = Target(t, index);
            float depth = _field.Depth(target.Position);
            Vector2 v = _field.OffenseVector(target.Velocity);
            if (!_field.DeepWindow(zone, target.Position) ||
                (v.X < (float)_settings.DirectionMinMetersPerSecond || v.X < MathF.Abs(v.Y)) &&
                depth < _field.Depth(spot) - 5 * Yard)
                continue;

            float score = depth + (zone.Eyes == ZoneEyes.Quarterback && QbKeys(t, target.Position) ? Yard : 0);
            if (first is null || score > first.Value.Score)
            {
                second = first;
                first = (score, target.Position);
            }
            else if (second is null || score > second.Value.Score)
            {
                second = (score, target.Position);
            }
        }

        if (first is not { } primary) return spot;
        float cap = _field.CapDepth(zone, primary.Point);
        return second is { } other
            ? _field.ZoneAim(zone, MathF.Max(cap, _field.CapDepth(zone, other.Point)), (primary.Point.Y + other.Point.Y) * 0.5f)
            : _field.ZoneAim(zone, cap, primary.Point.Y);
    }

    private Aim RushAim(in Tick t, int slot, Vector2 position, RushLane lane, RuleDecision rule)
    {
        ref int next = ref _defenders[slot].Waypoint;
        const float reach = 1.25f * Yard;
        while (next < lane.Path.Length)
        {
            Vector2 waypoint = _field.Landmark(lane.Path[next], false);
            if (Vector2.DistanceSquared(waypoint, position) > reach * reach)
                return new Aim(waypoint, rule, Sprint: true, Square: false);
            next++;
        }

        Vector2 point = t.Qb.Position;
        if (lane.Contain && _field.Depth(position) > _field.Depth(point))
        {
            int side = _field.CalledSign(lane.Side);
            Vector2 entry = _field.Landmark(lane.Path[^1], false);
            point.Y = side * MathF.Max(side * entry.Y, side * point.Y + reach);
        }
        return new Aim(point, rule, Sprint: true, Square: false);
    }

    private static MoveIntent Movement(Vector2 position, Vector2 aim, bool sprint, bool square)
    {
        Vector2 delta = aim - position;
        float scale = MathF.Max(MathF.Max(MathF.Abs(delta.X), MathF.Abs(delta.Y)), 1);
        Vector2 scaled = delta / scale;
        float length = scaled.Length();
        float distance = length * scale;
        Vector2 direction = distance <= 0.15f ? default : scaled * (MathF.Min(distance, 1) / length);
        return new MoveIntent(direction.X + 0f, direction.Y + 0f, sprint && distance > 2 * Yard, square);
    }
}
