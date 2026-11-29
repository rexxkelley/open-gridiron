// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// Pre-snap offense flip shortcut (#11). Keyboard <c>R</c> and gamepad right-stick click are unused before the snap
/// (reset and step both act only in other phases), so they cannot conflict with live-play camera or receiver input.
/// This is presentation input only; the authority validates and commits the flip.
/// </summary>
internal static class PlayFlipControls
{
    internal const string ShortcutLabel = "R / R3";

    internal static bool IsFlipInput(InputEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        if (!@event.IsPressed() || @event.IsEcho())
        {
            return false;
        }

        return @event switch
        {
            InputEventKey { PhysicalKeycode: Key.R } => true,
            InputEventJoypadButton { ButtonIndex: JoyButton.RightStick } => true,
            _ => false
        };
    }
}
