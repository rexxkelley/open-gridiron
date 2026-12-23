// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// Buffers ball-carrier move presses and submits them as typed contact intents once the authority publishes the
/// move as available. Keyboard: J/L juke left/right, K spin, I stiff-arm, U truck, H hurdle, Y dive, N quarterback slide;
/// Shift (or LB/RT) is sprint/burst. Gamepad: right stick flick left/right juke, flick up truck, flick down slide,
/// B spin, Y stiff-arm, X dive, A hurdle. Gamepad moves apply only when the carrier cannot throw a forward pass, so the
/// receiver buttons and right-stick pass lead keep priority in the pocket. The authority decides whether any
/// move happens.
/// </summary>
internal sealed class CarrierMoveInput
{
    private const float FlickThreshold = 0.75f;
    private const float RearmThreshold = 0.35f;

    private ContactActionKind _queued;
    private float _side;
    private int _ticks;
    private bool _stickArmed = true;

    public ContactActionKind Queued => _ticks > 0 ? _queued : ContactActionKind.None;

    /// <summary>Records a move press. Returns true when the event was a carrier move and should be consumed.</summary>
    public bool Capture(InputEvent @event, bool passEligible, int bufferTicks)
    {
        if (MoveFor(@event, passEligible, ref _stickArmed) is not { } move)
        {
            return false;
        }

        _queued = move.Kind;
        _side = move.Side;
        _ticks = Math.Max(1, bufferTicks);
        return true;
    }

    /// <summary>
    /// Returns the queued move intent while it is published as available to <paramref name="carrier"/>; otherwise
    /// keeps the press buffered until it expires. Call once per submitted tick.
    /// </summary>
    public ContactIntent? Take(MatchSnapshot snapshot, PlayerId carrier)
    {
        if (_ticks <= 0)
        {
            return null;
        }

        _ticks--;
        if (snapshot.Contact?.CarrierMove is not { } move || move.Carrier != carrier ||
            (move.Available & Flag(_queued)) == 0)
        {
            return null;
        }

        ContactActionKind kind = _queued;
        float side = _side;
        Clear();
        return kind switch
        {
            ContactActionKind.Juke => ContactIntent.Juke(side),
            ContactActionKind.Spin => ContactIntent.Spin(side),
            ContactActionKind.StiffArm => ContactIntent.StiffArm(),
            ContactActionKind.Truck => ContactIntent.Truck(),
            ContactActionKind.Dive => ContactIntent.Dive(),
            ContactActionKind.Slide => ContactIntent.Slide(),
            ContactActionKind.Hurdle => ContactIntent.Hurdle(),
            _ => null
        };
    }

    public void Clear()
    {
        _queued = ContactActionKind.None;
        _side = 0;
        _ticks = 0;
    }

    internal static CarrierMoveAvailability Flag(ContactActionKind kind) => kind switch
    {
        ContactActionKind.Juke => CarrierMoveAvailability.Juke,
        ContactActionKind.Spin => CarrierMoveAvailability.Spin,
        ContactActionKind.StiffArm => CarrierMoveAvailability.StiffArm,
        ContactActionKind.Truck => CarrierMoveAvailability.Truck,
        ContactActionKind.Dive => CarrierMoveAvailability.Dive,
        ContactActionKind.Slide => CarrierMoveAvailability.Slide,
        ContactActionKind.Hurdle => CarrierMoveAvailability.Hurdle,
        _ => CarrierMoveAvailability.None
    };

    /// <summary>Pure mapping from one input event to a carrier move and side (-1 left, +1 right, 0 automatic).</summary>
    internal static (ContactActionKind Kind, float Side)? MoveFor(InputEvent @event, bool passEligible,
        ref bool stickArmed)
    {
        if (@event is InputEventJoypadMotion { Axis: JoyAxis.RightX or JoyAxis.RightY } motion)
        {
            if (passEligible)
            {
                // In the pocket the right stick aims the pass lead; flicks are moves only for a runner.
                stickArmed = MathF.Abs(motion.AxisValue) < RearmThreshold;
                return null;
            }

            float value = motion.AxisValue;
            if (MathF.Abs(value) < RearmThreshold)
            {
                stickArmed = true;
                return null;
            }

            if (!stickArmed || MathF.Abs(value) < FlickThreshold)
            {
                return null;
            }

            stickArmed = false;
            return motion.Axis == JoyAxis.RightX
                ? (ContactActionKind.Juke, value < 0 ? -1 : 1)
                : value < 0 ? (ContactActionKind.Truck, 0) : (ContactActionKind.Slide, 0);
        }

        if (!@event.IsPressed() || @event.IsEcho())
        {
            return null;
        }

        return @event switch
        {
            InputEventKey { PhysicalKeycode: Key.J } => (ContactActionKind.Juke, -1),
            InputEventKey { PhysicalKeycode: Key.L } => (ContactActionKind.Juke, 1),
            InputEventKey { PhysicalKeycode: Key.K } => (ContactActionKind.Spin, 0),
            InputEventKey { PhysicalKeycode: Key.I } => (ContactActionKind.StiffArm, 0),
            InputEventKey { PhysicalKeycode: Key.U } => (ContactActionKind.Truck, 0),
            InputEventKey { PhysicalKeycode: Key.H } => (ContactActionKind.Hurdle, 0),
            InputEventKey { PhysicalKeycode: Key.Y } => (ContactActionKind.Dive, 0),
            InputEventKey { PhysicalKeycode: Key.N } => (ContactActionKind.Slide, 0),
            InputEventJoypadButton { ButtonIndex: JoyButton.B } when !passEligible => (ContactActionKind.Spin, 0),
            InputEventJoypadButton { ButtonIndex: JoyButton.Y } when !passEligible => (ContactActionKind.StiffArm, 0),
            InputEventJoypadButton { ButtonIndex: JoyButton.X } when !passEligible => (ContactActionKind.Dive, 0),
            InputEventJoypadButton { ButtonIndex: JoyButton.A } when !passEligible => (ContactActionKind.Hurdle, 0),
            _ => null
        };
    }

    /// <summary>Compact HUD tag: stamina and the latest move outcome for the controlled carrier.</summary>
    internal static string HudTag(MatchSnapshot snapshot, PlayerId carrier)
    {
        if (snapshot.Contact?.CarrierMove is not { } move || move.Carrier != carrier)
        {
            return string.Empty;
        }

        string outcome = move.Outcome switch
        {
            CarrierMoveOutcome.Active => $" {MoveLabel(move.Move)}",
            CarrierMoveOutcome.Evaded or CarrierMoveOutcome.Broke => $" {MoveLabel(move.Move)} WON",
            CarrierMoveOutcome.Failed => $" {MoveLabel(move.Move)} STUFFED",
            _ => string.Empty
        };
        string tired = (move.Available & CarrierMoveAvailability.Burst) == 0 ? " TIRED" : string.Empty;
        return FormattableString.Invariant($"  ·  STA {move.Stamina * 100:0}%{tired}{outcome}");
    }

    private static string MoveLabel(ContactActionKind kind) => kind switch
    {
        ContactActionKind.StiffArm => "STIFF-ARM",
        _ => kind.ToString().ToUpperInvariant()
    };
}
