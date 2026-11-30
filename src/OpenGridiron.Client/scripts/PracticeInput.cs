// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// Camera orientation state for resolving camera-relative movement smoothly across live turnover swings.
/// Presentation-only; carries no simulation state.
/// </summary>
internal readonly record struct CameraInputFrame(
    Basis LiveBasis,
    Basis PreSwingBasis,
    Basis SettledBasis,
    bool SwingActive,
    float SwingProgress);

/// <summary>
/// Preserves camera-relative stick/key movement continuity across live 180-degree turnover camera swings
/// so a held direction never inverts or veers sideways mid-hold, then cleanly adopts the new return-direction
/// basis once the player releases to neutral or deliberately redirects input.
/// </summary>
internal sealed class CameraRelativeInputStabilizer
{
    private const float ActiveInputThresholdSq = 0.04f * 0.04f;
    private const float RedirectDotThreshold = 0.5f;

    private bool _latched;
    private Basis _latchedBasis = Basis.Identity;
    private Vector2 _latchedStickDir;
    private bool _wasSwinging;
    private bool _hadPreviousBasis;
    private Basis _previousStableBasis = Basis.Identity;

    public bool IsLatched => _latched;
    public Basis EffectiveBasis => _latched ? _latchedBasis : _previousStableBasis;

    public void Reset()
    {
        _latched = false;
        _latchedBasis = Basis.Identity;
        _latchedStickDir = Vector2.Zero;
        _wasSwinging = false;
        _hadPreviousBasis = false;
        _previousStableBasis = Basis.Identity;
    }

    public MoveIntent Resolve(Vector2 rawDirection, in CameraInputFrame camera, bool sprint, bool keepFacing)
    {
        Basis basis = ResolveBasis(rawDirection, camera);
        return PracticeInput.CameraRelative(rawDirection, basis, sprint, keepFacing);
    }

    public Basis ResolveBasis(Vector2 rawDirection, in CameraInputFrame camera)
    {
        float lenSq = rawDirection.LengthSquared();
        bool hasInput = float.IsFinite(lenSq) && lenSq > ActiveInputThresholdSq;
        Vector2 stickDir = hasInput ? rawDirection / MathF.Sqrt(lenSq) : Vector2.Zero;

        if (camera.SwingActive && !_wasSwinging && hasInput)
        {
            _latched = true;
            _latchedBasis = _hadPreviousBasis ? _previousStableBasis : camera.PreSwingBasis;
            _latchedStickDir = stickDir;
        }

        _wasSwinging = camera.SwingActive;

        if (_latched)
        {
            if (!hasInput)
            {
                _latched = false;
            }
            else if ((!camera.SwingActive || camera.SwingProgress >= 0.5f) &&
                     stickDir.Dot(_latchedStickDir) < RedirectDotThreshold)
            {
                _latched = false;
                if (camera.SwingActive)
                {
                    _latched = true;
                    _latchedBasis = camera.SettledBasis;
                    _latchedStickDir = stickDir;
                }
            }
        }
        else if (camera.SwingActive && hasInput)
        {
            _latched = true;
            _latchedBasis = camera.SwingProgress < 0.5f ? camera.PreSwingBasis : camera.SettledBasis;
            _latchedStickDir = stickDir;
        }

        if (!camera.SwingActive)
        {
            _previousStableBasis = camera.LiveBasis;
            _hadPreviousBasis = true;
        }

        return _latched
            ? _latchedBasis
            : camera.SwingActive
                ? (camera.SwingProgress < 0.5f ? camera.PreSwingBasis : camera.SettledBasis)
                : camera.LiveBasis;
    }
}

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
        (Vector2 direction, bool sprint, bool keepFacing) = ReadRawFeelInput(feel);
        return locomotion
            ? CameraRelative(direction, camera, sprint, keepFacing)
            : new MoveIntent(direction.X, direction.Y, sprint);
    }

    public static MoveIntent Read(in CameraInputFrame camera, CameraRelativeInputStabilizer stabilizer,
        bool locomotion, GameplayFeelConfig feel)
    {
        ArgumentNullException.ThrowIfNull(stabilizer);
        (Vector2 direction, bool sprint, bool keepFacing) = ReadRawFeelInput(feel);
        return locomotion
            ? stabilizer.Resolve(direction, camera, sprint, keepFacing)
            : new MoveIntent(direction.X, direction.Y, sprint);
    }

    private static (Vector2 Direction, bool Sprint, bool KeepFacing) ReadRawFeelInput(GameplayFeelConfig feel)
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

        return (direction.LimitLength(), sprint, keepFacing);
    }

    internal static bool? ReceiverPromptDevice(InputEvent @event) => @event switch
    {
        InputEventKey { Pressed: true, Echo: false } => false,
        InputEventJoypadButton { Pressed: true } => true,
        InputEventJoypadMotion { AxisValue: > 0.5f or < -0.5f } => true,
        _ => null
    };

    public static bool IsJoypadConnected => ActiveJoypad.Device.HasValue;

    /// <summary>
    /// Reads bounded directional pass lead at release. Dedicated lead input (I/J/K/L or Right Stick) takes
    /// precedence, falling back to active directional movement input (WASD / Arrow keys / Left Stick).
    /// </summary>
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

        // Fall back to directional stick/WASD movement input at release when no dedicated lead input is held.
        if (direction.LengthSquared() <= 0.0001f)
        {
            (Vector2 moveDir, _, _) = ReadRawFeelInput(feel);
            direction = moveDir;
        }

        return ComputePassLead(direction, camera, feel.PassLeadMaxMeters);
    }

    internal static System.Numerics.Vector2 ComputePassLead(Vector2 rawDirection, Basis camera, float maxMeters)
    {
        if (!float.IsFinite(rawDirection.X) || !float.IsFinite(rawDirection.Y) ||
            !float.IsFinite(maxMeters) || maxMeters <= 0f)
        {
            return System.Numerics.Vector2.Zero;
        }

        float boundedMax = Math.Clamp(maxMeters, 0f, 3.5f);
        MoveIntent field = CameraRelative(rawDirection.LimitLength(), camera, sprint: false, keepFacing: false);
        Vector2 lead = new Vector2(field.Longitudinal, field.Lateral).LimitLength() * boundedMax;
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
        (Vector2 right, Vector2 up) = CameraFieldAxes(camera);
        Vector2 field = right * direction.X + up * direction.Y;
        return new MoveIntent(field.X, field.Y, sprint, keepFacing);
    }

    /// <summary>
    /// Field-plane screen axes of a roll-free camera: screen-right and "away from the camera". Forward is derived
    /// from the horizontal right vector, so a level or slightly upward camera (the low special-teams views) still
    /// maps stick-up away from the lens. Projecting the camera's up vector instead shrinks to zero at a level
    /// pitch and points back toward the lens once the camera tilts up.
    /// </summary>
    internal static (Vector2 Right, Vector2 Up) CameraFieldAxes(Basis camera)
    {
        var right = new Vector2(camera.X.X, -camera.X.Z);
        if (right.LengthSquared() < 1e-6f)
        {
            // A camera rolled onto its side has no horizontal right axis; fall back to the projected up vector.
            var projectedUp = new Vector2(camera.Y.X, -camera.Y.Z).Normalized();
            return (new Vector2(projectedUp.Y, -projectedUp.X), projectedUp);
        }

        right = right.Normalized();
        // Godot +Z maps to field -Y, so a quarter turn counter-clockwise of field-right is the view direction.
        return (right, new Vector2(-right.Y, right.X));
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
