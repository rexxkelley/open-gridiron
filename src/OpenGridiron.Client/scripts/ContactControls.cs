// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

internal enum ContactCameraMode
{
    Follow,
    Overhead,
    Ball
}

internal enum ContactCommand
{
    Tackle,
    Block,
    Shed,
    ProtectBall,
    Recover,
    PassBall,
    Primary,
    SwitchController,
    CycleTarget,
    Reset,
    Camera,
    Debug,
    Model,
    Pause,
    Step
}

/// <summary>Keyboard and gamepad bindings for the M3 contact drills.</summary>
internal static class ContactControls
{
    public static ContactCameraMode NextCamera(ContactCameraMode mode) => mode switch
    {
        ContactCameraMode.Follow => ContactCameraMode.Overhead,
        ContactCameraMode.Overhead => ContactCameraMode.Ball,
        ContactCameraMode.Ball => ContactCameraMode.Follow,
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public static ContactCommand? CommandFor(InputEvent @event)
    {
        if (!@event.IsPressed() || @event.IsEcho())
        {
            return null;
        }

        return @event switch
        {
            InputEventKey { PhysicalKeycode: Key.Space } => ContactCommand.PassBall,
            InputEventKey { PhysicalKeycode: Key.E } => ContactCommand.Tackle,
            InputEventKey { PhysicalKeycode: Key.Q } => ContactCommand.Block,
            InputEventKey { PhysicalKeycode: Key.F } => ContactCommand.Shed,
            InputEventKey { PhysicalKeycode: Key.X } => ContactCommand.ProtectBall,
            InputEventKey { PhysicalKeycode: Key.G } => ContactCommand.Recover,
            InputEventKey { PhysicalKeycode: Key.Tab } => ContactCommand.SwitchController,
            InputEventKey { PhysicalKeycode: Key.Z } => ContactCommand.CycleTarget,
            InputEventKey { PhysicalKeycode: Key.R } => ContactCommand.Reset,
            InputEventKey { PhysicalKeycode: Key.C } => ContactCommand.Camera,
            InputEventKey { PhysicalKeycode: Key.V } => ContactCommand.Debug,
            InputEventKey { PhysicalKeycode: Key.B } => ContactCommand.Model,
            InputEventKey { PhysicalKeycode: Key.P } => ContactCommand.Pause,
            InputEventKey { PhysicalKeycode: Key.Period } => ContactCommand.Step,
            InputEventJoypadButton { ButtonIndex: JoyButton.A } => ContactCommand.Primary,
            InputEventJoypadButton { ButtonIndex: JoyButton.Y } => ContactCommand.Tackle,
            InputEventJoypadButton { ButtonIndex: JoyButton.DpadDown } => ContactCommand.Recover,
            InputEventJoypadButton { ButtonIndex: JoyButton.DpadRight } => ContactCommand.Shed,
            InputEventJoypadButton { ButtonIndex: JoyButton.DpadLeft } => ContactCommand.ProtectBall,
            InputEventJoypadButton { ButtonIndex: JoyButton.DpadUp } => ContactCommand.SwitchController,
            InputEventJoypadButton { ButtonIndex: JoyButton.X } => ContactCommand.Camera,
            InputEventJoypadButton { ButtonIndex: JoyButton.RightStick } => ContactCommand.Debug,
            InputEventJoypadButton { ButtonIndex: JoyButton.B } => ContactCommand.Model,
            InputEventJoypadButton { ButtonIndex: JoyButton.Start } => ContactCommand.Pause,
            InputEventJoypadButton { ButtonIndex: JoyButton.RightShoulder } => ContactCommand.Step,
            InputEventJoypadButton { ButtonIndex: JoyButton.Back } => ContactCommand.Reset,
            _ => null
        };
    }

    public static string Describe(ContactCommand command) => command switch
    {
        ContactCommand.Tackle => "Tackle",
        ContactCommand.Block => "Block",
        ContactCommand.Shed => "Shed",
        ContactCommand.ProtectBall => "Protect ball",
        ContactCommand.Recover => "Recover",
        ContactCommand.PassBall => "Pass",
        ContactCommand.Primary => "Primary action",
        ContactCommand.SwitchController => "Switch controller",
        ContactCommand.CycleTarget => "Cycle block target",
        ContactCommand.Reset => "Reset",
        ContactCommand.Camera => "Camera",
        ContactCommand.Debug => "Debug",
        ContactCommand.Model => "Model",
        ContactCommand.Pause => "Pause",
        ContactCommand.Step => "Step",
        _ => throw new ArgumentOutOfRangeException(nameof(command))
    };
}
