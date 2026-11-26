// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using OpenGridiron.Contracts;

namespace OpenGridiron.Cli;

internal static class RecordingComparison
{
    internal static CommandEnvelope ToCommand(RecordedCommand command) => new(
        command.SchemaVersion,
        new MatchId(command.MatchId),
        new ControllerId(command.ControllerId),
        command.Sequence,
        new SimulationTick(command.IntendedTick),
        new PlayerId(command.PlayerId),
        new MoveIntent(command.Intent.Longitudinal, command.Intent.Lateral, command.Intent.Sprint, command.Intent.KeepFacing));

    internal static string? Commands(
        IReadOnlyList<RecordedCommand> expected, IReadOnlyList<CommandEnvelope> actual)
    {
        if (expected.Count != actual.Count)
        {
            return $"applied command count expected {expected.Count}, actual {actual.Count}";
        }

        for (int i = 0; i < expected.Count; i++)
        {
            RecordedCommand left = expected[i];
            CommandEnvelope right = actual[i];
            if (left.SchemaVersion != right.SchemaVersion ||
                left.MatchId != right.MatchId.Value ||
                left.ControllerId != right.ControllerId.Value ||
                left.Sequence != right.Sequence ||
                left.IntendedTick != right.IntendedTick.Value ||
                left.PlayerId != right.PlayerId.Value ||
                left.Intent.Sprint != right.Intent.Sprint ||
                left.Intent.KeepFacing != right.Intent.KeepFacing ||
                BitConverter.SingleToInt32Bits(left.Intent.Longitudinal) !=
                BitConverter.SingleToInt32Bits(right.Intent.Longitudinal) ||
                BitConverter.SingleToInt32Bits(left.Intent.Lateral) !=
                BitConverter.SingleToInt32Bits(right.Intent.Lateral))
            {
                return $"applied command {i} expected {Describe(left)}, actual {Describe(right)}";
            }
        }

        return null;
    }

    internal static string? Events(
        IReadOnlyList<RecordedEvent> expected, IReadOnlyList<SimulationEvent> actual)
    {
        if (expected.Count != actual.Count)
        {
            return $"event count expected {expected.Count}, actual {actual.Count}";
        }

        for (int i = 0; i < expected.Count; i++)
        {
            RecordedEvent left = expected[i];
            SimulationEvent right = actual[i];
            if (left.Tick != right.Tick.Value || left.Ordinal != right.Ordinal ||
                left.PlayerId != right.PlayerId.Value ||
                !string.Equals(left.Kind, right.Kind.ToString(), StringComparison.Ordinal))
            {
                return $"event {i} expected tick={left.Tick} ordinal={left.Ordinal} kind={left.Kind} " +
                    $"player={left.PlayerId}, actual tick={right.Tick.Value} ordinal={right.Ordinal} " +
                    $"kind={right.Kind} player={right.PlayerId.Value}";
            }
        }

        return null;
    }

    internal static string? Snapshot(RecordedSnapshot expected, MatchSnapshot actual, string label)
    {
        if (expected.MatchId != actual.MatchId.Value || expected.Tick != actual.Tick.Value ||
            expected.Players.Count != actual.Players.Count)
        {
            return $"{label} header expected match={expected.MatchId} tick={expected.Tick} " +
                $"players={expected.Players.Count}, actual match={actual.MatchId.Value} tick={actual.Tick.Value} " +
                $"players={actual.Players.Count}";
        }

        for (int i = 0; i < expected.Players.Count; i++)
        {
            RecordedPlayer left = expected.Players[i];
            PlayerSnapshot right = actual.Players[i];
            if (left.EntityId != right.EntityId.Value || left.PlayerId != right.PlayerId.Value ||
                left.TeamId != right.TeamId.Value)
            {
                return $"{label} player {i} identity expected entity={left.EntityId} player={left.PlayerId} " +
                    $"team={left.TeamId}, actual entity={right.EntityId.Value} player={right.PlayerId.Value} " +
                    $"team={right.TeamId.Value}";
            }

            if (!VectorEquals(left.PositionMeters, right.PositionMeters))
            {
                return $"{label} player {left.PlayerId} position expected {Describe(left.PositionMeters)}, " +
                    $"actual {Describe(right.PositionMeters)}";
            }

            if (!VectorEquals(left.VelocityMetersPerSecond, right.VelocityMetersPerSecond))
            {
                return $"{label} player {left.PlayerId} velocity expected {Describe(left.VelocityMetersPerSecond)}, " +
                    $"actual {Describe(right.VelocityMetersPerSecond)}";
            }

            if (BitConverter.DoubleToInt64Bits(left.HeadingRadians) !=
                BitConverter.DoubleToInt64Bits(right.HeadingRadians))
            {
                return $"{label} player {left.PlayerId} heading expected {Format(left.HeadingRadians)}, " +
                    $"actual {Format(right.HeadingRadians)}";
            }
        }

        return null;
    }

    private static bool VectorEquals(RecordedVector left, System.Numerics.Vector3 right) =>
        BitConverter.SingleToInt32Bits(left.X) == BitConverter.SingleToInt32Bits(right.X) &&
        BitConverter.SingleToInt32Bits(left.Y) == BitConverter.SingleToInt32Bits(right.Y) &&
        BitConverter.SingleToInt32Bits(left.Z) == BitConverter.SingleToInt32Bits(right.Z);

    private static string Describe(RecordedCommand command) =>
        $"controller={command.ControllerId} sequence={command.Sequence} tick={command.IntendedTick} " +
        $"player={command.PlayerId} intent=({Format(command.Intent.Longitudinal)},{Format(command.Intent.Lateral)}," +
        $"sprint={command.Intent.Sprint}, keepFacing={command.Intent.KeepFacing})";

    private static string Describe(CommandEnvelope command) =>
        $"controller={command.ControllerId.Value} sequence={command.Sequence} tick={command.IntendedTick.Value} " +
        $"player={command.PlayerId.Value} intent=({Format(command.Intent.Longitudinal)},{Format(command.Intent.Lateral)}," +
        $"sprint={command.Intent.Sprint}, keepFacing={command.Intent.KeepFacing})";

    private static string Describe(RecordedVector vector) =>
        $"({Format(vector.X)},{Format(vector.Y)},{Format(vector.Z)})";

    private static string Describe(System.Numerics.Vector3 vector) =>
        $"({Format(vector.X)},{Format(vector.Y)},{Format(vector.Z)})";

    private static string Format(float value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
