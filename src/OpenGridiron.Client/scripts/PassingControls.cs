// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using NumericsVector2 = System.Numerics.Vector2;

namespace OpenGridiron.Client;

internal enum PassingCameraMode
{
    Follow,
    Overhead,
    Ball
}

internal enum PassingDebug
{
    Off,
    Route,
    Ball,
    Reach,
    All
}

internal enum PassingCommand
{
    SnapOrThrow,
    Receiver1,
    Receiver2,
    Receiver3,
    Receiver4,
    Receiver5,
    PreviousReceiver,
    NextReceiver,
    CycleStyle,
    PlacementLeft,
    PlacementRight,
    PlacementUp,
    PlacementDown,
    ResetPlacement,
    CycleRoute,
    ToggleSnapStyle,
    Reset,
    Camera,
    Debug,
    Model,
    Pause,
    Step
}

internal static class PassingControls
{
    public const int MaximumReceivers = 5;
    public const int FirstReceiverPlayerId = 3;

    public static IReadOnlyList<PlayerId> Receivers(int playerCount)
    {
        int count = Math.Clamp(playerCount - FirstReceiverPlayerId + 1, 0, MaximumReceivers);
        var receivers = new PlayerId[count];
        for (int index = 0; index < count; index++)
        {
            receivers[index] = ReceiverAtSlot(index + 1);
        }

        return receivers;
    }

    public static PlayerId ReceiverAtSlot(int slot) => new(FirstReceiverPlayerId + Math.Clamp(slot, 1, MaximumReceivers) - 1);

    public static int SlotOf(PlayerId receiver) => receiver.Value - FirstReceiverPlayerId + 1;

    public static PassingCameraMode NextCamera(PassingCameraMode mode) => mode switch
    {
        PassingCameraMode.Follow => PassingCameraMode.Overhead,
        PassingCameraMode.Overhead => PassingCameraMode.Ball,
        PassingCameraMode.Ball => PassingCameraMode.Follow,
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public static PassingDebug NextDebug(PassingDebug mode) => mode switch
    {
        PassingDebug.Off => PassingDebug.Route,
        PassingDebug.Route => PassingDebug.Ball,
        PassingDebug.Ball => PassingDebug.Reach,
        PassingDebug.Reach => PassingDebug.All,
        PassingDebug.All => PassingDebug.Off,
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public static NumericsVector2 AdjustPlacement(NumericsVector2 placement, float x, float y) =>
        PassingOptionsParser.ClampPlacement(placement + new NumericsVector2(x, y));

    public static NumericsVector2 PlacementFromStick(NumericsVector2 stick, float deadzone, float maximumMeters)
    {
        Vector2 filtered = PracticeInput.ApplyDeadzone(new Vector2(stick.X, stick.Y), deadzone);
        return PassingOptionsParser.ClampPlacement(new NumericsVector2(filtered.X, filtered.Y) * maximumMeters);
    }

    public static PassingCommand? CommandFor(InputEvent @event)
    {
        if (!@event.IsPressed() || @event.IsEcho())
        {
            return null;
        }

        return @event switch
        {
            InputEventKey { PhysicalKeycode: Key.Space } => PassingCommand.SnapOrThrow,
            InputEventKey { PhysicalKeycode: Key.Key1 } => PassingCommand.Receiver1,
            InputEventKey { PhysicalKeycode: Key.Key2 } => PassingCommand.Receiver2,
            InputEventKey { PhysicalKeycode: Key.Key3 } => PassingCommand.Receiver3,
            InputEventKey { PhysicalKeycode: Key.Key4 } => PassingCommand.Receiver4,
            InputEventKey { PhysicalKeycode: Key.Key5 } => PassingCommand.Receiver5,
            InputEventKey { PhysicalKeycode: Key.Q } => PassingCommand.PreviousReceiver,
            InputEventKey { PhysicalKeycode: Key.E } => PassingCommand.NextReceiver,
            InputEventKey { PhysicalKeycode: Key.F } => PassingCommand.CycleStyle,
            InputEventKey { PhysicalKeycode: Key.J } => PassingCommand.PlacementLeft,
            InputEventKey { PhysicalKeycode: Key.L } => PassingCommand.PlacementRight,
            InputEventKey { PhysicalKeycode: Key.I } => PassingCommand.PlacementUp,
            InputEventKey { PhysicalKeycode: Key.K } => PassingCommand.PlacementDown,
            InputEventKey { PhysicalKeycode: Key.N } => PassingCommand.ResetPlacement,
            InputEventKey { PhysicalKeycode: Key.T } => PassingCommand.CycleRoute,
            InputEventKey { PhysicalKeycode: Key.G } => PassingCommand.ToggleSnapStyle,
            InputEventKey { PhysicalKeycode: Key.R } => PassingCommand.Reset,
            InputEventKey { PhysicalKeycode: Key.C } => PassingCommand.Camera,
            InputEventKey { PhysicalKeycode: Key.V } => PassingCommand.Debug,
            InputEventKey { PhysicalKeycode: Key.B } => PassingCommand.Model,
            InputEventKey { PhysicalKeycode: Key.P } => PassingCommand.Pause,
            InputEventKey { PhysicalKeycode: Key.Period } => PassingCommand.Step,
            InputEventJoypadButton { ButtonIndex: JoyButton.A } => PassingCommand.SnapOrThrow,
            InputEventJoypadButton { ButtonIndex: JoyButton.DpadLeft } => PassingCommand.PreviousReceiver,
            InputEventJoypadButton { ButtonIndex: JoyButton.DpadRight } => PassingCommand.NextReceiver,
            InputEventJoypadButton { ButtonIndex: JoyButton.DpadUp } => PassingCommand.CycleRoute,
            InputEventJoypadButton { ButtonIndex: JoyButton.DpadDown } => PassingCommand.ToggleSnapStyle,
            InputEventJoypadButton { ButtonIndex: JoyButton.Y } => PassingCommand.CycleStyle,
            InputEventJoypadButton { ButtonIndex: JoyButton.X } => PassingCommand.Camera,
            InputEventJoypadButton { ButtonIndex: JoyButton.RightStick } => PassingCommand.Debug,
            InputEventJoypadButton { ButtonIndex: JoyButton.B } => PassingCommand.Model,
            InputEventJoypadButton { ButtonIndex: JoyButton.Start } => PassingCommand.Pause,
            InputEventJoypadButton { ButtonIndex: JoyButton.RightShoulder } => PassingCommand.Step,
            InputEventJoypadButton { ButtonIndex: JoyButton.Back } => PassingCommand.Reset,
            _ => null
        };
    }

    public static int ReceiverSlot(PassingCommand command) => command switch
    {
        PassingCommand.Receiver1 => 1,
        PassingCommand.Receiver2 => 2,
        PassingCommand.Receiver3 => 3,
        PassingCommand.Receiver4 => 4,
        PassingCommand.Receiver5 => 5,
        _ => 0
    };
}
