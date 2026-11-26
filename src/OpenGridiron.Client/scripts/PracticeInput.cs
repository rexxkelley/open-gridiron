// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

internal static class PracticeInput
{
    public const float DefaultStickDeadzone = 0.2f;

    public static MoveIntent Read(Basis camera, bool locomotion, float stickDeadzone)
    {
        var direction = new Vector2(
            Axis(Key.D, Key.Right) - Axis(Key.A, Key.Left),
            Axis(Key.W, Key.Up) - Axis(Key.S, Key.Down));
        bool sprint = Input.IsPhysicalKeyPressed(Key.Shift);
        bool keepFacing = Input.IsPhysicalKeyPressed(Key.Ctrl);
        var devices = Input.GetConnectedJoypads();
        if (devices.Count > 0)
        {
            int pad = devices[0];
            var stick = new Vector2(Input.GetJoyAxis(pad, JoyAxis.LeftX), -Input.GetJoyAxis(pad, JoyAxis.LeftY));
            direction += ApplyDeadzone(stick, stickDeadzone);
            sprint |= Input.IsJoyButtonPressed(pad, JoyButton.LeftShoulder);
            keepFacing |= Input.IsJoyButtonPressed(pad, JoyButton.LeftStick);
        }

        direction = direction.LimitLength();
        return locomotion
            ? CameraRelative(direction, camera, sprint, keepFacing)
            : new MoveIntent(direction.X, direction.Y, sprint);
    }

    internal static Vector2 ApplyDeadzone(Vector2 stick, float deadzone = DefaultStickDeadzone)
    {
        float magnitude = stick.Length();
        return !float.IsFinite(magnitude) || magnitude <= deadzone ? Vector2.Zero :
            stick / magnitude * ((Mathf.Min(magnitude, 1) - deadzone) / (1 - deadzone));
    }

    internal static MoveIntent CameraRelative(Vector2 direction, Basis camera, bool sprint, bool keepFacing)
    {
        var right = new Vector2(camera.X.X, -camera.X.Z).Normalized();
        var up = new Vector2(camera.Y.X, -camera.Y.Z).Normalized();
        Vector2 field = right * direction.X + up * direction.Y;
        return new MoveIntent(field.X, field.Y, sprint, keepFacing);
    }

    private static int Axis(Key key, Key arrow) =>
        Input.IsPhysicalKeyPressed(key) || Input.IsPhysicalKeyPressed(arrow) ? 1 : 0;
}
