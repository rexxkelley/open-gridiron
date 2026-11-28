// SPDX-License-Identifier: Apache-2.0

namespace OpenGridiron.Contracts;

/// <summary>
/// Offense-relative formation side. Per ADR-019, play-frame lateral <c>+Y</c> is the offense's left, so
/// <see cref="Left"/> is <c>+Y</c> and <see cref="Right"/> is <c>−Y</c>.
/// </summary>
public enum StrengthSide { Left, Right }

/// <summary>Which ordered rule decided the offensive strength call.</summary>
public enum StrengthReason
{
    /// <summary>More detached or attached receivers to one side of the ball.</summary>
    ReceiverCount,

    /// <summary>Receiver counts tie; the side with more tight ends (inline or wing) is strong.</summary>
    TightEnd,

    /// <summary>Receivers and tight ends tie; an offset fullback declares the strength.</summary>
    OffsetFullback,

    /// <summary>A fully balanced set falls back to the defense's authored side (<see cref="StrengthSide.Left"/>).</summary>
    Balanced
}

/// <summary>Defensive strength call submitted with a play. Flip mirrors the automatic call.</summary>
public enum DefensiveStrengthCall { Auto, Flip }

/// <summary>
/// Authoritative strength alignment resolved for one scrimmage play. Detected is read from the observable offensive
/// formation; Applied is the side the defense actually set to after the user's call. Mirrored reports whether the
/// authored defense was reflected; Eligible is false for calls (e.g. special teams) that never mirror.
/// </summary>
public sealed record DefensiveStrengthState(
    StrengthSide Detected, StrengthReason Reason, DefensiveStrengthCall Call, StrengthSide Applied,
    bool Mirrored, bool Eligible);
