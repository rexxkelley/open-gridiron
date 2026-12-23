// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using FieldDirection = System.Numerics.Vector2;

namespace OpenGridiron.Client;

internal enum PlayCommand
{
    Reset,
    Camera,
    Debug,
    Model,
    Pause,
    Step,
    FocusNext,
    PassBlockHint,
    Snap,
    SelectOffensePrev,
    SelectOffenseNext,
    SelectDefensePrev,
    SelectDefenseNext,
    TargetPrev,
    TargetNext,
    SelectTarget1,
    SelectTarget2,
    SelectTarget3,
    SelectTarget4,
    SelectTarget5,
    CyclePassStyle,
    Throwaway,
    ToggleSide,
    ReplaySamePlay,
    ToggleMute
}

/// <summary>
/// Presentation controls for the M4/M5 play. Pre-snap Enter/A snaps and the brackets or pad cycles the practice
/// selection; live, the bound quarterback may be moved and Space/A may throw at the selected target. The
/// authority still validates every command and owns all 22 participants.
/// </summary>
internal static class PlayControls
{
    internal static float? DefensiveTackleEffort(InputEvent input) =>
        !input.IsPressed() || input.IsEcho() ? null : input switch
        {
            InputEventKey { PhysicalKeycode: Key.G } or InputEventJoypadButton { ButtonIndex: JoyButton.LeftShoulder } => -0.8f,
            InputEventKey { PhysicalKeycode: Key.H } or InputEventJoypadButton { ButtonIndex: JoyButton.RightShoulder } => 0.8f,
            _ => null
        };

    public static PlayCommand? CommandFor(InputEvent @event)
    {
        if (!@event.IsPressed() || @event.IsEcho())
        {
            return null;
        }

        return @event switch
        {
            InputEventKey { PhysicalKeycode: Key.Enter } => PlayCommand.Snap,
            InputEventKey { PhysicalKeycode: Key.Space } => PlayCommand.PassBlockHint,
            InputEventKey { PhysicalKeycode: Key.Tab } => PlayCommand.FocusNext,
            InputEventKey { PhysicalKeycode: Key.R } => PlayCommand.Reset,
            InputEventKey { PhysicalKeycode: Key.C or Key.X } => PlayCommand.Camera,
            InputEventKey { PhysicalKeycode: Key.V } => PlayCommand.Debug,
            InputEventKey { PhysicalKeycode: Key.B } => PlayCommand.Model,
            InputEventKey { PhysicalKeycode: Key.P } => PlayCommand.Pause,
            InputEventKey { PhysicalKeycode: Key.Period } => PlayCommand.Step,
            InputEventKey { PhysicalKeycode: Key.Bracketleft, ShiftPressed: true } => PlayCommand.SelectDefensePrev,
            InputEventKey { PhysicalKeycode: Key.Bracketright, ShiftPressed: true } => PlayCommand.SelectDefenseNext,
            InputEventKey { PhysicalKeycode: Key.Bracketleft } => PlayCommand.SelectOffensePrev,
            InputEventKey { PhysicalKeycode: Key.Bracketright } => PlayCommand.SelectOffenseNext,
            InputEventKey { PhysicalKeycode: Key.Braceleft } => PlayCommand.SelectDefensePrev,
            InputEventKey { PhysicalKeycode: Key.Braceright } => PlayCommand.SelectDefenseNext,
            InputEventKey { PhysicalKeycode: Key.Q } => PlayCommand.TargetPrev,
            InputEventKey { PhysicalKeycode: Key.E } => PlayCommand.TargetNext,
            InputEventKey { PhysicalKeycode: Key.Key1 } => PlayCommand.SelectTarget1,
            InputEventKey { PhysicalKeycode: Key.Key2 } => PlayCommand.SelectTarget2,
            InputEventKey { PhysicalKeycode: Key.Key3 } => PlayCommand.SelectTarget3,
            InputEventKey { PhysicalKeycode: Key.Key4 } => PlayCommand.SelectTarget4,
            InputEventKey { PhysicalKeycode: Key.Key5 } => PlayCommand.SelectTarget5,
            InputEventKey { PhysicalKeycode: Key.F } => PlayCommand.CyclePassStyle,
            InputEventKey { PhysicalKeycode: Key.T } => PlayCommand.Throwaway,
            InputEventKey { PhysicalKeycode: Key.O or Key.F2 } => PlayCommand.ToggleSide,
            InputEventKey { PhysicalKeycode: Key.Backspace } => PlayCommand.ReplaySamePlay,
            InputEventKey { PhysicalKeycode: Key.M } => PlayCommand.ToggleMute,
            InputEventJoypadButton { ButtonIndex: JoyButton.A } => PlayCommand.Snap,
            InputEventJoypadButton { ButtonIndex: JoyButton.DpadUp } => PlayCommand.FocusNext,
            InputEventJoypadButton { ButtonIndex: JoyButton.DpadLeft } => PlayCommand.SelectOffensePrev,
            InputEventJoypadButton { ButtonIndex: JoyButton.DpadRight } => PlayCommand.SelectOffenseNext,
            InputEventJoypadButton { ButtonIndex: JoyButton.DpadDown } => PlayCommand.TargetNext,
            InputEventJoypadButton { ButtonIndex: JoyButton.LeftShoulder } => PlayCommand.SelectDefensePrev,
            InputEventJoypadButton { ButtonIndex: JoyButton.RightShoulder } => PlayCommand.SelectDefenseNext,
            InputEventJoypadButton { ButtonIndex: JoyButton.Back } => PlayCommand.Reset,
            InputEventJoypadButton { ButtonIndex: JoyButton.X } => PlayCommand.Camera,
            InputEventJoypadButton { ButtonIndex: JoyButton.Y } => PlayCommand.Debug,
            InputEventJoypadButton { ButtonIndex: JoyButton.B } => PlayCommand.Model,
            InputEventJoypadButton { ButtonIndex: JoyButton.Start } => PlayCommand.Pause,
            InputEventJoypadButton { ButtonIndex: JoyButton.RightStick } => PlayCommand.Step,
            _ => null
        };
    }

    /// <summary>
    /// Recognizes a direct receiver button press or release during live forward-pass-eligible play
    /// (keyboard 1-5 and gamepad A/B/X/Y/RB mapped to receiver icons 0-4).
    /// </summary>
    public static bool TryGetLivePassReceiverButton(InputEvent @event, out int iconIndex, out bool pressed)
    {
        iconIndex = -1;
        pressed = false;
        if (@event.IsEcho())
        {
            return false;
        }

        if (@event is InputEventKey key && key.PhysicalKeycode is >= Key.Key1 and <= Key.Key5)
        {
            iconIndex = (int)(key.PhysicalKeycode - Key.Key1);
            pressed = key.IsPressed();
            return true;
        }

        if (@event is InputEventJoypadButton pad)
        {
            iconIndex = pad.ButtonIndex switch
            {
                JoyButton.A => 0,
                JoyButton.B => 1,
                JoyButton.X => 2,
                JoyButton.Y => 3,
                JoyButton.RightShoulder => 4,
                _ => -1
            };
            if (iconIndex >= 0)
            {
                pressed = pad.IsPressed();
                return true;
            }
        }

        return false;
    }

    /// <summary>Recognizes a live throwaway trigger (keyboard T or gamepad Right Stick click).</summary>
    public static bool IsLiveThrowawayEvent(InputEvent @event) =>
        @event.IsPressed() && !@event.IsEcho() &&
        @event is InputEventKey { PhysicalKeycode: Key.T } or InputEventJoypadButton { ButtonIndex: JoyButton.RightStick };

    /// <summary>Recognizes a live pump fake (keyboard G or gamepad D-pad up) while the quarterback can still throw.</summary>
    public static bool IsLivePumpEvent(InputEvent @event) =>
        @event.IsPressed() && !@event.IsEcho() &&
        @event is InputEventKey { PhysicalKeycode: Key.G } or InputEventJoypadButton { ButtonIndex: JoyButton.DpadUp };

    /// <summary>Recognizes a throw release and returns its zero-based receiver icon index, when present.</summary>
    public static bool IsThrowReleaseEvent(InputEvent @event, out int? iconIndex)
    {
        iconIndex = null;
        if (@event.IsPressed() || @event.IsEcho())
        {
            return false;
        }

        if (@event is InputEventKey key)
        {
            if (key.PhysicalKeycode is >= Key.Key1 and <= Key.Key5)
            {
                iconIndex = (int)(key.PhysicalKeycode - Key.Key1);
                return true;
            }

            return key.PhysicalKeycode == Key.Space;
        }

        if (@event is InputEventJoypadButton pad)
        {
            int padIndex = pad.ButtonIndex switch
            {
                JoyButton.A => 0,
                JoyButton.B => 1,
                JoyButton.X => 2,
                JoyButton.Y => 3,
                JoyButton.RightShoulder => 4,
                _ => -1
            };
            if (padIndex >= 0)
            {
                iconIndex = padIndex;
                return true;
            }
        }

        return false;
    }

    /// <summary>Compact overhead prompt label for zero-based receiver icon index (0..4).</summary>
    public static string ReceiverBadgeLabel(int zeroBasedIndex, bool gamepadConnected)
    {
        if (!gamepadConnected)
        {
            return (zeroBasedIndex + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return zeroBasedIndex switch
        {
            0 => "A",
            1 => "B",
            2 => "X",
            3 => "Y",
            4 => "RB",
            _ => (zeroBasedIndex + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
    }

    public static string Describe(PlayCommand command) => command switch
    {
        PlayCommand.Reset => "Next selected play",
        PlayCommand.Camera => "Camera",
        PlayCommand.Debug => "Debug page",
        PlayCommand.Model => "Model",
        PlayCommand.Pause => "Pause",
        PlayCommand.Step => "Step",
        PlayCommand.FocusNext => "Film focus",
        PlayCommand.PassBlockHint => "Throw or tackle",
        PlayCommand.Snap => "Snap",
        PlayCommand.SelectOffensePrev => "Previous offense",
        PlayCommand.SelectOffenseNext => "Next offense",
        PlayCommand.SelectDefensePrev => "Previous defense",
        PlayCommand.SelectDefenseNext => "Next defense",
        PlayCommand.TargetPrev => "Previous target",
        PlayCommand.TargetNext => "Next target",
        PlayCommand.SelectTarget1 => "Target 1",
        PlayCommand.SelectTarget2 => "Target 2",
        PlayCommand.SelectTarget3 => "Target 3",
        PlayCommand.SelectTarget4 => "Target 4",
        PlayCommand.SelectTarget5 => "Target 5",
        PlayCommand.CyclePassStyle => "Pass style",
        PlayCommand.Throwaway => "Throwaway",
        PlayCommand.ToggleSide => "Switch sides",
        PlayCommand.ReplaySamePlay => "Replay same play",
        PlayCommand.ToggleMute => "Toggle mute",
        _ => throw new ArgumentOutOfRangeException(nameof(command))
    };
}

internal sealed class DefensivePlayInput
{
    private int _ticks;
    private float _tackleEffort;

    public void Queue(int ticks, float tackleEffort = 0f)
    {
        _ticks = ticks;
        _tackleEffort = tackleEffort;
    }

    public void Clear() => _ticks = 0;

    public static string RushLeverage(MatchSnapshot snapshot, PlayerId defender)
    {
        if (snapshot.Contact is { } contact)
        {
            foreach (EngagementSnapshot engagement in contact.Engagements)
            {
                if (engagement.Defender == defender)
                {
                    return engagement.Leverage switch
                    {
                        EngagementLeverage.BlockerAdvantage => "Blocker has leverage",
                        EngagementLeverage.DefenderAdvantage => "You have leverage",
                        _ => "Even leverage"
                    };
                }
            }
        }

        return string.Empty;
    }

    public (BallIntent Ball, ContactIntent Contact) Read(
        MatchSnapshot snapshot, PlayerId defender, MoveIntent move, int? attackSign)
    {
        if (_ticks <= 0)
        {
            return default;
        }

        _ticks--;
        if (DefensiveControl.CanAttemptInterception(snapshot.Passing, attackSign))
        {
            // The wrap/power buttons track the receiver until they are a legal carrier.
            return _tackleEffort == 0f ? (BallIntent.Catch, default) : default;
        }

        if (snapshot.Contact is { } contact)
        {
            foreach (EngagementSnapshot engagement in contact.Engagements)
            {
                if (engagement.Defender == defender)
                {
                    Clear();
                    return (default, ContactIntent.Shed(ShedEffort(snapshot, defender, engagement.Blocker, move)));
                }
            }
        }

        return snapshot.Passing?.Ball.Phase switch
        {
            BallPhase.Loose or BallPhase.Grounded => (default, ContactIntent.Recover()),
            BallPhase.Possessed or BallPhase.Preparing =>
                (default, ContactIntent.Tackle(_tackleEffort == 0f && move.Sprint ? 0.25f : _tackleEffort)),
            _ => default
        };
    }

    public MoveIntent WithCoverageFacing(MatchSnapshot snapshot, PlayerId defender, MoveIntent move)
    {
        if (_ticks > 0 && _tackleEffort != 0f && snapshot.Passing?.Ball.Phase == BallPhase.InFlight)
        {
            return move with { Sprint = false, KeepFacing = true };
        }

        if (!move.Sprint &&
            (snapshot.Passing?.Ball is { Phase: BallPhase.InFlight } or { Owner.Value: 1 }) &&
            snapshot.Intelligence is { } intelligence)
        {
            foreach (PlayerAssignmentSnapshot assignment in intelligence.Players)
            {
                if (assignment.Player == defender &&
                    assignment.Kind is AssignmentKind.ManCover or AssignmentKind.ZoneCover)
                {
                    return move with { KeepFacing = true };
                }
            }
        }

        return move;
    }

    private static float ShedEffort(MatchSnapshot snapshot, PlayerId defender, PlayerId blocker, MoveIntent move)
    {
        var difference = snapshot.Players[blocker.Value - 1].PositionMeters -
            snapshot.Players[defender.Value - 1].PositionMeters;
        var line = new FieldDirection(difference.X, difference.Y);
        if (line.LengthSquared() < 0.0001f)
        {
            return 0f;
        }

        FieldDirection forward = FieldDirection.Normalize(line);
        var direction = new FieldDirection(move.Longitudinal, move.Lateral);
        float toward = FieldDirection.Dot(direction, forward);
        float lateral = MathF.Abs(FieldDirection.Dot(direction, new FieldDirection(-forward.Y, forward.X)));
        return toward >= 0.35f && toward >= lateral ? -0.8f : lateral >= 0.65f ? 0.85f : 0f;
    }
}
