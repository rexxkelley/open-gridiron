// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>
/// What a quarterback with nobody to throw to does besides wait, run or take the sack: throws it away when the rules
/// let him, or pumps it to move a defender. Only for plays with <see cref="PlayOptions.SkilledMovement"/>.
/// </summary>
internal static class PocketPlay
{
    /// <summary>From the start of a pump fake until the ball is back in both hands and he can throw.</summary>
    internal const int PumpTicks = 16;

    /// <summary>He does not show the same thing twice in a row.</summary>
    internal const int PumpCooldownTicks = 45;

    // The coverage sees the arm come through for this long.
    private const int BiteTicks = 11;
    private const float ThrowawayPressureMeters = 2.1f;
    private const float PumpRoomMeters = 4.2f;
    private const ulong PumpChancePercent = 16;

    internal static BallIntent Decide(PlayOptions options, PlayState state, MatchSnapshot world, DecisionTrace decision, long tick)
    {
        if (decision is not (DecisionTrace.Read or DecisionTrace.Scramble) || options.Offense.Kind != PlayKind.Pass ||
            state.QuarterbackCrossedLineOfScrimmage || state.ForwardPassThrown)
        {
            return default;
        }

        PlayerSnapshot passer = world.Players[0];
        float rush = float.MaxValue;
        for (int slot = options.Offense.Slots.Count; slot < world.Players.Count; slot++)
        {
            Vector3 gap = world.Players[slot].PositionMeters - passer.PositionMeters;
            // Somebody already behind a scrambler is not going to stop him.
            if (decision == DecisionTrace.Read || gap.X * options.AttackSign > -0.5f)
            {
                rush = MathF.Min(rush, new Vector2(gap.X, gap.Y).Length());
            }
        }

        // On a boot he has only just turned round to look.
        int looked = options.Offense.Concept == PlayConcept.Bootleg ? PlayActionFake.SellTicks(options.Offense) + 80 : 75;
        if (tick >= looked && rush < ThrowawayPressureMeters &&
            ForwardPassEligibility.BuildThrowawayIntent(options, world) is { } away &&
            ForwardPassEligibility.EvaluateThrowawayAuthoritative(options, world, away, false, false) == ThrowawayLegality.LegalOutsideTackleBox)
        {
            return away;
        }

        int first = options.Offense.Shotgun ? 62 : 84;
        return decision == DecisionTrace.Read && state.PumpTick < 0 && tick >= first && rush > PumpRoomMeters &&
            new SplitMix64(options.Seed ^ 0x9D5C7E21UL).Next() % 100UL < PumpChancePercent
            ? BallIntent.PumpFake
            : default;
    }

    /// <summary>A coverage defender who believes the pump: he comes up a step on the throw that never leaves.</summary>
    internal static MoveIntent? Bite(PlayOptions options, long deadline, long tick, int slot, float awareness)
    {
        if (deadline - tick > BiteTicks)
        {
            return null;
        }

        ulong roll = new SplitMix64(options.Seed ^ ((ulong)deadline << 8) ^ (ulong)slot).Next() % 1000UL;
        return roll < 850f - 550f * awareness ? new MoveIntent(-0.45f, 0f, Sprint: false, KeepFacing: true) : null;
    }
}
