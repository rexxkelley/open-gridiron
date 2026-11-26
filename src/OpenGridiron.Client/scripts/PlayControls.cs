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
    PassBlockHint
}

/// <summary>
/// Presentation controls for the committed M4 play. The authority owns all 22 participants; the shared
/// Space binding reports that pass/block cannot be submitted, while Tab still switches the film focus.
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
            InputEventKey { PhysicalKeycode: Key.Space } => PlayCommand.PassBlockHint,
            InputEventKey { PhysicalKeycode: Key.Tab } => PlayCommand.FocusNext,
            InputEventKey { PhysicalKeycode: Key.R } => PlayCommand.Reset,
            InputEventKey { PhysicalKeycode: Key.C } => PlayCommand.Camera,
            InputEventKey { PhysicalKeycode: Key.V } => PlayCommand.Debug,
            InputEventKey { PhysicalKeycode: Key.B } => PlayCommand.Model,
            InputEventKey { PhysicalKeycode: Key.P } => PlayCommand.Pause,
            InputEventKey { PhysicalKeycode: Key.Period } => PlayCommand.Step,
            InputEventJoypadButton { ButtonIndex: JoyButton.A } => PlayCommand.PassBlockHint,
            InputEventJoypadButton { ButtonIndex: JoyButton.DpadUp } => PlayCommand.FocusNext,
            InputEventJoypadButton { ButtonIndex: JoyButton.Back } => PlayCommand.Reset,
            InputEventJoypadButton { ButtonIndex: JoyButton.X } => PlayCommand.Camera,
            InputEventJoypadButton { ButtonIndex: JoyButton.RightStick } => PlayCommand.Debug,
            InputEventJoypadButton { ButtonIndex: JoyButton.B } => PlayCommand.Model,
            InputEventJoypadButton { ButtonIndex: JoyButton.Start } => PlayCommand.Pause,
            InputEventJoypadButton { ButtonIndex: JoyButton.RightShoulder } => PlayCommand.Step,
            _ => null
        };
    }

    public static string Describe(PlayCommand command) => command switch
    {
        PlayCommand.Reset => "Replay",
        PlayCommand.Camera => "Camera",
        PlayCommand.Debug => "Debug page",
        PlayCommand.Model => "Model",
        PlayCommand.Pause => "Pause",
        PlayCommand.Step => "Step",
        PlayCommand.FocusNext => "Film focus",
        PlayCommand.PassBlockHint => "Pass/block is authority-owned",
        _ => throw new ArgumentOutOfRangeException(nameof(command))
    };
}
