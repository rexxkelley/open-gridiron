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

    public static MoveIntent Read(Basis camera, bool locomotion, GameplayFeelConfig feel)
    {
        int right = Axis(Key.D, Key.Right);
        int left = Axis(Key.A, Key.Left);
        int up = Axis(Key.W, Key.Up);
        int down = Axis(Key.S, Key.Down);
        var direction = new Vector2(right - left, up - down);
        bool sprint = Input.IsPhysicalKeyPressed(Key.Shift);
        bool keepFacing = Input.IsPhysicalKeyPressed(Key.Ctrl);
        if (ActiveJoypad.Device is { } pad)
        {
            if (right + left + up + down == 0)
            {
                direction = ReadStick(pad, JoyAxis.LeftX, JoyAxis.LeftY, feel);
            }

            sprint |= Input.IsJoyButtonPressed(pad, JoyButton.LeftShoulder) ||
                Input.GetJoyAxis(pad, JoyAxis.TriggerRight) >= feel.SprintTriggerThreshold;
            keepFacing |= Input.IsJoyButtonPressed(pad, JoyButton.LeftStick);
        }

        direction = direction.LimitLength();
        return locomotion
            ? CameraRelative(direction, camera, sprint, keepFacing)
            : new MoveIntent(direction.X, direction.Y, sprint);
    }

    public static System.Numerics.Vector2 ReadPassLead(Basis camera, GameplayFeelConfig feel)
    {
        bool right = Input.IsPhysicalKeyPressed(Key.L);
        bool left = Input.IsPhysicalKeyPressed(Key.J);
        bool up = Input.IsPhysicalKeyPressed(Key.I);
        bool down = Input.IsPhysicalKeyPressed(Key.K);
        var direction = new Vector2((right ? 1 : 0) - (left ? 1 : 0), (up ? 1 : 0) - (down ? 1 : 0));
        if (!(right || left || up || down) && ActiveJoypad.Device is { } pad)
        {
            direction = ReadStick(pad, JoyAxis.RightX, JoyAxis.RightY, feel);
        }

        MoveIntent field = CameraRelative(direction.LimitLength(), camera, sprint: false, keepFacing: false);
        Vector2 lead = new Vector2(field.Longitudinal, field.Lateral).LimitLength() * feel.PassLeadMaxMeters;
        return new System.Numerics.Vector2(lead.X, lead.Y);
    }

    public static bool IsProtectBallHeld() => Input.IsPhysicalKeyPressed(Key.X) ||
        (ActiveJoypad.Device is { } pad && Input.IsJoyButtonPressed(pad, JoyButton.RightShoulder));

    public static bool IsPlayArtInspectHeld() => Input.IsPhysicalKeyPressed(Key.Z) ||
        Input.IsPhysicalKeyPressed(Key.Alt) ||
        (ActiveJoypad.Device is { } pad && Input.GetJoyAxis(pad, JoyAxis.TriggerLeft) >= 0.35f);

    private static Vector2 ReadStick(int pad, JoyAxis x, JoyAxis y, GameplayFeelConfig feel)
    {
        var stick = new Vector2(Input.GetJoyAxis(pad, x), -Input.GetJoyAxis(pad, y));
        Vector2 scaled = ApplyDeadzone(stick, feel.StickDeadzone);
        float magnitude = scaled.Length();
        return magnitude > 0 ? scaled / magnitude * MathF.Pow(magnitude, feel.StickResponseExponent) : Vector2.Zero;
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

    // Keep the selected controller until it disconnects. Enumerate devices only at startup or on failover.
    private static class ActiveJoypad
    {
        static ActiveJoypad()
        {
            Device = FirstConnected();
            Input.JoyConnectionChanged += ConnectionChanged;
        }

        public static int? Device { get; private set; }

        private static void ConnectionChanged(long device, bool connected)
        {
            if (connected)
            {
                Device ??= (int)device;
            }
            else if (Device == device)
            {
                Device = FirstConnected();
            }
        }

        private static int? FirstConnected()
        {
            var devices = Input.GetConnectedJoypads();
            return devices.Count > 0 ? devices[0] : null;
        }
    }
}
