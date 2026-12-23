// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using FieldPosition = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>Lab overlays (<c>--overlay contact,feet,bodies,motion,readout,duels|all</c>, or the panel's check boxes).</summary>
[Flags]
internal enum TackleOverlay { None = 0, Contact = 1, Feet = 2, Bodies = 4, Motion = 8, Readout = 16, Duels = 32, All = 63 }

/// <summary>
/// What the tackle solver is doing, drawn over the players it is doing it to. It reads
/// <see cref="ContactView.Tackle"/>, the same object gameplay runs, and never writes to it.
/// </summary>
internal sealed partial class TackleLab
{
    private static readonly Color[] BodyColors = [new("#7fd1ff"), new("#ffb36b"), new("#d59bff"), new("#9df09a")];
    private static readonly Color HeldColor = new("#4cff6a");
    private static readonly Color ReachColor = new("#ffe04c");
    private TackleOverlay _overlay;
    private ImmediateMesh? _lines;

    private void DrawOverlay()
    {
        if (_lines is null)
        {
            if (_overlay == TackleOverlay.None)
            {
                return;
            }

            _lines = new ImmediateMesh();
            AddChild(new MeshInstance3D
            {
                Name = "TackleOverlay",
                Mesh = _lines,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                ExtraCullMargin = 1000,
                MaterialOverride = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    VertexColorUseAsAlbedo = true,
                    NoDepthTest = true,
                    RenderPriority = 10
                }
            });
        }

        _lines.ClearSurfaces();
        if ((_overlay & ~TackleOverlay.Readout) == 0)
        {
            return;
        }

        _lines.SurfaceBegin(Mesh.PrimitiveType.Lines);
        if (_overlay.HasFlag(TackleOverlay.Duels))
        {
            DrawDuels();
        }

        for (int i = 0; _view.Tackle is { } tackle && i < tackle.BodyCount; i++)
        {
            TackleFollowThrough.BodyReadout body = tackle.Read(i);
            Color color = BodyColors[i % BodyColors.Length];
            if (_overlay.HasFlag(TackleOverlay.Bodies))
            {
                for (int part = 0; part < TackleFollowThrough.CapsuleCount; part++)
                {
                    (Vector3 a, Vector3 b, float radius) = tackle.Capsule(i, part);
                    DrawCapsule(a, b, radius, color);
                }
            }

            if (_overlay.HasFlag(TackleOverlay.Contact) && i > 0)
            {
                Vector3 spot = body.ContactSpot + Vector3.Up * 0.02f;
                DrawRing(spot, Vector3.Up, 0.16f, color);
                DrawHand(body.Left);
                DrawHand(body.Right);
            }

            if (_overlay.HasFlag(TackleOverlay.Feet))
            {
                foreach (Vector3? foot in new[] { body.FootL, body.FootR })
                {
                    if (foot is { } at)
                    {
                        DrawRing(at + Vector3.Up * 0.02f, Vector3.Up, 0.13f, HeldColor);
                    }
                }
            }

            if (_overlay.HasFlag(TackleOverlay.Motion))
            {
                DrawCross(body.Center, 0.09f, Colors.White);
                DrawArrow(body.Center, body.Center + body.Velocity * 0.15f, color);
            }
        }

        // An empty surface is an error in Godot; one degenerate line keeps it legal.
        Line(Vector3.Zero, Vector3.Zero, Colors.White);
        _lines.SurfaceEnd();
    }

    /// <summary>
    /// The committed contests away from a tackle: a press defender and his receiver with the side the release wants, a back
    /// and the rusher he has seen, everybody going for a loose ball with where he means to put his hands and how far they
    /// reach, and the way every man is moving.
    /// </summary>
    private void DrawDuels()
    {
        foreach (PlayerSnapshot player in _current.Players)
        {
            Vector3 at = PracticeField.Point(player.PositionMeters) + Vector3.Up * 0.05f;
            DrawArrow(at, at + PracticeField.Point(player.VelocityMetersPerSecond) * 0.2f, Colors.White);
        }

        foreach (PressSnapshot press in _current.Intelligence?.Press ?? [])
        {
            Color color = press.Edge > 0 || press.Outcome is PressOutcome.CleanRelease or PressOutcome.ReceiverLeverage or PressOutcome.Avoided or PressOutcome.Missed ? BodyColors[0]
                : press.Edge < 0 || press.Outcome is PressOutcome.Pinned or PressOutcome.Redirected ? BodyColors[1] : Colors.White;
            Vector3 receiver = Chest(press.Receiver);
            Line(Chest(press.Defender), receiver, press.Phase == PressPhase.Done ? color.Darkened(0.5f) : color);
            DrawArrow(receiver, receiver + PracticeField.Point(new FieldPosition(0f, press.ReleaseSide * 0.7f, 0f)), ReachColor);
        }

        foreach (BackReadSnapshot read in _current.Intelligence?.BackReads ?? [])
        {
            if (read.Threat is { } threat)
            {
                Line(Chest(read.Back), Chest(threat), ReachColor);
            }
        }

        foreach (RecoverySnapshot attempt in _current.Contact?.LooseBall?.Attempts ?? [])
        {
            Vector3 aim = PracticeField.Point(attempt.AimMeters);
            Color color = attempt.Phase switch { RecoveryPhase.Secured => HeldColor, RecoveryPhase.Missed => Colors.Red, _ => ReachColor };
            Line(Chest(attempt.Player), aim, color);
            DrawRing(aim + Vector3.Up * 0.02f, Vector3.Up, attempt.ReachMeters, color);
        }

        Vector3 Chest(PlayerId player) => _view.Actors[player].Root.GlobalPosition + Vector3.Up * 1.2f;
    }

    /// <summary>The same in words, for the two men the tape is about and whoever is on the ball.</summary>
    private string DuelReadout()
    {
        bool About(PlayerId player) => player == _tape.Carrier || player == _tape.Tackler;
        var text = new System.Text.StringBuilder();
        foreach (PressSnapshot press in (_current.Intelligence?.Press ?? []).Where(press => About(press.Receiver) || About(press.Defender)))
        {
            float apart = System.Numerics.Vector3.Distance(Man(press.Receiver).PositionMeters, Man(press.Defender).PositionMeters);
            text.Append(System.Globalization.CultureInfo.InvariantCulture,
                $"{press.Technique} {press.Leverage} {press.Phase} {press.Outcome} | {press.Footwork}/{press.Hands} v {press.Jam} | {apart:F1} m\n");
        }

        foreach (BackReadSnapshot read in (_current.Intelligence?.BackReads ?? []).Where(read => About(read.Back)))
        {
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"back {read.Back.Value}: {(read.Released ? "released" : read.Threat is { } threat ? $"has P{threat.Value}" : "looking")}\n");
        }

        foreach (BackBlockSnapshot block in (_current.Contact?.BackBlocks ?? []).Where(block => About(block.Back)))
        {
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"{block.Style} on P{block.Rusher.Value}: {block.Outcome}\n");
        }

        if (_current.Contact?.LooseBall is { } loose)
        {
            text.Append(string.Join(' ', loose.Attempts.Select(static attempt => $"P{attempt.Player.Value}:{attempt.Technique}:{(attempt.Miss == RecoveryMiss.None ? attempt.Phase.ToString() : attempt.Miss.ToString())}"))).Append('\n');
        }

        foreach (PlayerAssignmentSnapshot job in (_current.Intelligence?.Players ?? []).Where(job => About(job.Player)))
        {
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"P{job.Player.Value} {job.Kind} {(job.Kind == AssignmentKind.PassRoute ? $"{job.Route} {job.Move} at {job.DepthMeters:F0} m " : "")}{Man(job.Player).VelocityMetersPerSecond.Length():F1} m/s\n");
        }

        return text.ToString();

        PlayerSnapshot Man(PlayerId player) => _current.Players.First(p => p.PlayerId == player);
    }

    private void DrawHand(in TackleFollowThrough.HandReadout hand)
    {
        if (hand.Aim > 0.02f)
        {
            Color color = hand.Held ? HeldColor : ReachColor;
            DrawCross(hand.Goal, 0.05f, color);
            Line(hand.Wrist, hand.Goal, color);
        }
    }

    private void Line(Vector3 from, Vector3 to, Color color)
    {
        _lines!.SurfaceSetColor(color);
        _lines.SurfaceAddVertex(from);
        _lines.SurfaceSetColor(color);
        _lines.SurfaceAddVertex(to);
    }

    private void DrawCross(Vector3 at, float size, Color color)
    {
        Line(at - Vector3.Right * size, at + Vector3.Right * size, color);
        Line(at - Vector3.Up * size, at + Vector3.Up * size, color);
        Line(at - Vector3.Back * size, at + Vector3.Back * size, color);
    }

    private void DrawArrow(Vector3 from, Vector3 to, Color color)
    {
        Line(from, to, color);
        Vector3 along = to - from;
        if (along.Length() > 0.05f)
        {
            Vector3 side = (along.Cross(Vector3.Up) + Vector3.Up * 1e-4f).Normalized() * 0.06f;
            Vector3 neck = to - along.Normalized() * 0.1f;
            Line(to, neck + side, color);
            Line(to, neck - side, color);
        }
    }

    private void DrawRing(Vector3 center, Vector3 axis, float radius, Color color)
    {
        Vector3 u = axis.Cross(MathF.Abs(axis.Y) > 0.9f ? Vector3.Right : Vector3.Up).Normalized() * radius;
        Vector3 v = axis.Cross(u).Normalized() * radius;
        const int sides = 12;
        for (int i = 0; i < sides; i++)
        {
            float a = Mathf.Tau * i / sides;
            float b = Mathf.Tau * (i + 1) / sides;
            Line(center + u * Mathf.Cos(a) + v * Mathf.Sin(a), center + u * Mathf.Cos(b) + v * Mathf.Sin(b), color);
        }
    }

    private void DrawCapsule(Vector3 a, Vector3 b, float radius, Color color)
    {
        Vector3 axis = b - a;
        axis = axis.LengthSquared() > 1e-6f ? axis.Normalized() : Vector3.Up;
        DrawRing(a, axis, radius, color);
        DrawRing(b, axis, radius, color);
        Vector3 u = axis.Cross(MathF.Abs(axis.Y) > 0.9f ? Vector3.Right : Vector3.Up).Normalized() * radius;
        Vector3 v = axis.Cross(u).Normalized() * radius;
        Line(a + u, b + u, color);
        Line(a - u, b - u, color);
        Line(a + v, b + v, color);
        Line(a - v, b - v, color);
    }

    /// <summary>Phase, technique, outcome, clips, blend weights and grips in words.</summary>
    private string Readout()
    {
        var text = new System.Text.StringBuilder();
        ContactActor carrier = _view.Actors[_tape.Carrier];
        ContactActor tackler = _view.Actors[_tape.Tackler];
        if (_view.Tackle is not { } tackle)
        {
            return text.Append(System.Globalization.CultureInfo.InvariantCulture,
                $"phase none   ready: carrier {carrier.BodyPolish?.Brace ?? 0f:F2} tackler {tackler.BodyPolish?.Brace ?? 0f:F2}\ncommitted {_current.Contact?.Diagnostics?.LastTackleOutcome}").ToString();
        }

        TacklePlan plan = tackle.Plan;
        text.Append(System.Globalization.CultureInfo.InvariantCulture,
            $"phase {tackle.Stage}{(tackle.Settled ? " settled" : "")}{(tackle.Live ? " live" : "")}   contact {(tackle.ContactAge is { } age ? $"{age * 1000:F0} ms ago" : "not yet")}\n{plan.Family} {plan.Height} {(plan.LeftShoulder ? "left" : "right")} shoulder   hit from {plan.Direction}   intensity {plan.Intensity:F2}\ncommitted {_current.Contact?.Diagnostics?.LastTackleOutcome}   fall {tackle.Finish?.ToString() ?? "-"}\n");
        for (int i = 0; i < tackle.BodyCount; i++)
        {
            TackleFollowThrough.BodyReadout body = tackle.Read(i);
            string who = i == 0 ? "carrier" : i == 1 ? "tackler" : body.Assist?.ToString() ?? "helper";
            string grips = i == 0 ? "" : $"   hands {Grip(body.Left)}/{Grip(body.Right)}";
            text.Append(System.Globalization.CultureInfo.InvariantCulture,
                $"{who}: {body.Actor.PlayingClip}   clip legs {body.LegHold * 100:F0}% trunk {body.TrunkHold * 100:F0}% arms {body.ArmHold * 100:F0}%   physics {(1f - body.TrunkHold) * 100:F0}%   tone {body.Tone:F2}   {body.Velocity.Length():F1} m/s{grips}\n");
        }

        return text.ToString();

        static string Grip(in TackleFollowThrough.HandReadout hand) => hand.Held ? "held" : hand.Aim > 0.02f ? "reaching" : "free";
    }

    private static TackleOverlay ParseOverlay(string? list)
    {
        TackleOverlay overlay = TackleOverlay.None;
        foreach (string name in (list ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            overlay |= Enum.Parse<TackleOverlay>(name, ignoreCase: true);
        }

        return overlay;
    }
}
