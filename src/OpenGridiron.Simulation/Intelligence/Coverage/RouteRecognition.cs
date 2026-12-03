// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.IO;

namespace OpenGridiron.Simulation.Intelligence.Coverage;

internal struct RouteRecognition
{
    private enum Stem { Still, Forward, Outward, Inward, Backward }
    private Stem _candidate, _confirmed;
    private OffenseSide? _candidateLateral, _releaseSide;
    private int _dwell, _breakDwell, _verticalDwell, _flatDwell;
    private (Vector2 Position, Vector2 Velocity) _candidateOrigin, _lastConfirmedPose, _breakOrigin;
    private bool _earlyFlat, _seenFlat, _wheel, _settledShort;
    private float _depth;

    internal long? BreakTick { get; private set; }
    internal bool Released { get; private set; }
    internal bool Moving { get; private set; }

    internal void Observe(CoverageField field, Recognition settings, OffenseSide? side,
        Vector2 position, Vector2 worldVelocity, long elapsed, bool protection)
    {
        _depth = field.Depth(position);
        Vector2 velocity = field.OffenseVector(worldVelocity);
        float minimum = (float)settings.DirectionMinMetersPerSecond;
        bool block = protection && (side.HasValue || CoverageFormation.InBackfield(_depth, position.Y, field.Snap));
        OffenseSide? lateral = null;
        Stem raw;
        if (block || MathF.Abs(velocity.X) < minimum && MathF.Abs(velocity.Y) < minimum)
        {
            raw = Stem.Still;
        }
        else if (MathF.Abs(velocity.X) >= MathF.Abs(velocity.Y))
        {
            raw = velocity.X > 0 ? Stem.Forward : Stem.Backward;
        }
        else
        {
            lateral = velocity.Y > 0 ? OffenseSide.Left : OffenseSide.Right;
            OffenseSide? reference = side ?? _releaseSide;
            raw = reference is null || reference == lateral ? Stem.Outward : Stem.Inward;
        }

        Moving = raw != Stem.Still;
        if (raw != _candidate || lateral != _candidateLateral)
        {
            _candidate = raw;
            _candidateLateral = lateral;
            _dwell = 0;
            _flatDwell = 0;
            _candidateOrigin = _lastConfirmedPose;
        }

        bool shallow = _depth <= (float)settings.ShortDepthMeters;
        _verticalDwell = Count(_verticalDwell, raw == Stem.Forward && _depth >= field.VerticalDepth);
        _flatDwell = Count(_flatDwell, raw == Stem.Outward && shallow);
        if (_flatDwell == settings.ConfirmTicks)
        {
            _seenFlat = true;
            _earlyFlat = elapsed <= settings.EarlyReadTicks;
        }
        else if (_flatDwell == 0)
        {
            _earlyFlat = false;
        }

        _dwell = Count(_dwell, true);
        if (_dwell == settings.ConfirmTicks && raw != _confirmed)
        {
            if (Released)
            {
                BreakTick = elapsed;
                _breakOrigin = _candidateOrigin;
                _breakDwell = _dwell;
            }
            _confirmed = raw;
            _wheel = raw == Stem.Forward && _seenFlat;
            if (raw is Stem.Forward or Stem.Inward or Stem.Backward ||
                raw == Stem.Outward && _flatDwell < settings.ConfirmTicks)
            {
                _seenFlat = false;
            }
            if (!side.HasValue) _releaseSide ??= lateral;
            _settledShort = Released && raw == Stem.Still && !block && elapsed <= settings.EarlyReadTicks && shallow;
            Released |= Moving;
        }
        if (raw == _confirmed) _lastConfirmedPose = (position, worldVelocity);
    }

    internal OffenseSide Side(OffenseSide? side, CoverageField field, Vector2 position) =>
        side ?? _releaseSide ?? field.SideOfBall(position);

    private bool Ready(long elapsed, int reaction) =>
        _candidate == _confirmed && (BreakTick is not { } tick || elapsed - tick >= reaction);

    internal bool Recognizes(RouteCue cue, Recognition settings, long elapsed, int reaction)
    {
        if (cue == RouteCue.Release) return Released;
        if (!Ready(elapsed, reaction)) return false;
        bool shallow = _depth <= (float)settings.ShortDepthMeters;
        return cue switch
        {
            RouteCue.VerticalStem => _confirmed == Stem.Forward,
            RouteCue.Vertical => _verticalDwell >= settings.ConfirmTicks,
            RouteCue.Out => _confirmed == Stem.Outward && !shallow,
            RouteCue.In => _confirmed == Stem.Inward && !shallow,
            RouteCue.Under => _confirmed == Stem.Inward && shallow,
            RouteCue.Flat => _flatDwell >= settings.ConfirmTicks,
            RouteCue.EarlyFlat => _earlyFlat,
            RouteCue.SettledShort => _settledShort && shallow,
            RouteCue.Wheel => _wheel,
            _ => false
        };
    }

    internal (Vector2 Position, Vector2 Velocity) Track(CoveragePlayer pose, long elapsed, int reaction, float dt)
    {
        if (!Released || Ready(elapsed, reaction)) return (pose.Position, pose.Velocity);
        var prior = _candidate != _confirmed ? _candidateOrigin : _breakOrigin;
        long ticks = _candidate != _confirmed ? _dwell : elapsed - BreakTick!.Value + _breakDwell;
        return (prior.Position + prior.Velocity * (ticks * dt), prior.Velocity);
    }

    private static int Count(int count, bool condition) => condition ? Math.Min(count + 1, ushort.MaxValue) : 0;

    internal readonly void WriteState(BinaryWriter writer)
    {
        writer.Write((int)_candidate);
        writer.Write((int)_confirmed);
        writer.Write((int?)_candidateLateral ?? 0);
        writer.Write((int?)_releaseSide ?? 0);
        writer.Write(_dwell);
        writer.Write(_breakDwell);
        writer.Write(_verticalDwell);
        writer.Write(_flatDwell);
        writer.Write(BreakTick ?? -1);
        writer.Write(_earlyFlat);
        writer.Write(_seenFlat);
        writer.Write(_wheel);
        writer.Write(_settledShort);
        writer.Write(Released);
        writer.Write(Moving);
        writer.Write(_depth);
        WritePose(writer, _candidateOrigin);
        WritePose(writer, _lastConfirmedPose);
        WritePose(writer, _breakOrigin);
    }

    private static void WritePose(BinaryWriter writer, (Vector2 Position, Vector2 Velocity) pose)
    {
        writer.Write(pose.Position.X);
        writer.Write(pose.Position.Y);
        writer.Write(pose.Velocity.X);
        writer.Write(pose.Velocity.Y);
    }
}
