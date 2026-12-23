// SPDX-License-Identifier: GPL-3.0-only

namespace OpenGridiron.Client;

/// <summary>The posture a player holds in line play, how fast it works, and what his feet do under it.</summary>
internal readonly record struct LinePose(string Clip, float Speed = 1f, FootworkStyle? Feet = null);
