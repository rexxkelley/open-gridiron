// SPDX-License-Identifier: GPL-3.0-only

using Godot;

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
    TargetNext
}

/// <summary>
/// Presentation controls for the M4/M5 play. Pre-snap Enter/A snaps and the brackets or pad cycles the practice
/// selection; live, the bound quarterback may be moved and Space/A may throw at the selected target. The
/// authority still validates every command and owns all 22 participants.
/// </summary>
internal static class PlayControls
{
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
            InputEventKey { PhysicalKeycode: Key.C } => PlayCommand.Camera,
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

    public static string Describe(PlayCommand command) => command switch
    {
        PlayCommand.Reset => "Next selected play",
        PlayCommand.Camera => "Camera",
        PlayCommand.Debug => "Debug page",
        PlayCommand.Model => "Model",
        PlayCommand.Pause => "Pause",
        PlayCommand.Step => "Step",
        PlayCommand.FocusNext => "Film focus",
        PlayCommand.PassBlockHint => "Pass/block is authority-owned",
        PlayCommand.Snap => "Snap",
        PlayCommand.SelectOffensePrev => "Previous offense",
        PlayCommand.SelectOffenseNext => "Next offense",
        PlayCommand.SelectDefensePrev => "Previous defense",
        PlayCommand.SelectDefenseNext => "Next defense",
        PlayCommand.TargetPrev => "Previous target",
        PlayCommand.TargetNext => "Next target",
        _ => throw new ArgumentOutOfRangeException(nameof(command))
    };
}
