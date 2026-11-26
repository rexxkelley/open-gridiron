// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;

namespace OpenGridiron.Contracts;

/// <summary>Requested field-relative planar movement, sprint and optional facing lock.</summary>
[method: JsonConstructor]
public readonly record struct MoveIntent(
    float Longitudinal, float Lateral, bool Sprint,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool KeepFacing = false)
{
    public MoveIntent(float Longitudinal, float Lateral, bool Sprint) : this(Longitudinal, Lateral, Sprint, false)
    {
    }

    public void Deconstruct(out float longitudinal, out float lateral, out bool sprint) =>
        (longitudinal, lateral, sprint) = (Longitudinal, Lateral, Sprint);
}

/// <summary>Untrusted, tick-addressed input. Admission validates the envelope and clamps finite axes.</summary>
[method: JsonConstructor]
public readonly record struct CommandEnvelope(
    int SchemaVersion,
    MatchId MatchId,
    ControllerId ControllerId,
    long Sequence,
    SimulationTick IntendedTick,
    PlayerId PlayerId,
    MoveIntent Intent,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] BallIntent Ball = default,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ContactIntent Contact = default)
{
    public CommandEnvelope(int schemaVersion, MatchId matchId, ControllerId controllerId, long sequence,
        SimulationTick intendedTick, PlayerId playerId, MoveIntent intent)
        : this(schemaVersion, matchId, controllerId, sequence, intendedTick, playerId, intent, default, default)
    {
    }

    public CommandEnvelope(int schemaVersion, MatchId matchId, ControllerId controllerId, long sequence,
        SimulationTick intendedTick, PlayerId playerId, MoveIntent intent, BallIntent ball)
        : this(schemaVersion, matchId, controllerId, sequence, intendedTick, playerId, intent, ball, default)
    {
    }

    public void Deconstruct(out int schemaVersion, out MatchId matchId, out ControllerId controllerId, out long sequence,
        out SimulationTick intendedTick, out PlayerId playerId, out MoveIntent intent) =>
        (schemaVersion, matchId, controllerId, sequence, intendedTick, playerId, intent) =
        (SchemaVersion, MatchId, ControllerId, Sequence, IntendedTick, PlayerId, Intent);
}

/// <summary>Authoritative binding for an existing player. A null controller means unassigned.</summary>
public readonly record struct PlayerControl(PlayerId PlayerId, ControllerId? ControllerId);

public enum CommandRejection
{
    Malformed,
    None,
    UnsupportedVersion,
    WrongMatch,
    UnauthorizedController,
    StaleTick,
    FutureTick,
    NonIncreasingSequence,
    UnknownPlayer,
    NonfiniteIntent,
    WrongExecutionTick,
    DisallowedPhase
}

/// <summary>An admission result. A scheduled command still has to pass execution checks.</summary>
public readonly record struct CommandReceipt(CommandRejection Rejection)
{
    public bool IsScheduled => Rejection == CommandRejection.None;
}

/// <summary>Pure validation shared by hosts. Queue, sequence and control state belong to authority.</summary>
public static class CommandValidation
{
    public const int MaximumInputLeadTicks = 8;

    /// <param name="lastScheduledSequence">Highest sequence admitted for this controller, or zero.</param>
    /// <param name="control">Authority's binding for the target, or null if the player is unknown.</param>
    public static CommandReceipt ValidateAdmission(
        in CommandEnvelope command,
        MatchId matchId,
        SimulationTick currentTick,
        ControllerId submittingController,
        long lastScheduledSequence,
        PlayerControl? control,
        out CommandEnvelope scheduledCommand)
    {
        scheduledCommand = default;
        CommandRejection header = ValidateHeader(command, matchId);
        if (header != CommandRejection.None)
        {
            return new(header);
        }

        if (command.ControllerId != submittingController)
        {
            return new(CommandRejection.UnauthorizedController);
        }

        long leadTicks = command.IntendedTick.Value - currentTick.Value;
        if (leadTicks <= 0)
        {
            return new(CommandRejection.StaleTick);
        }

        if (leadTicks > MaximumInputLeadTicks)
        {
            return new(CommandRejection.FutureTick);
        }

        if (command.Sequence <= lastScheduledSequence)
        {
            return new(CommandRejection.NonIncreasingSequence);
        }

        CommandRejection ownership = ValidateOwnership(command, control);
        if (ownership != CommandRejection.None)
        {
            return new(ownership);
        }

        if (!float.IsFinite(command.Intent.Longitudinal) || !float.IsFinite(command.Intent.Lateral))
        {
            return new(CommandRejection.NonfiniteIntent);
        }

        if (!command.Ball.IsCanonical())
        {
            return new(CommandRejection.Malformed);
        }

        if (!command.Contact.IsCanonical())
        {
            return new(CommandRejection.Malformed);
        }

        scheduledCommand = command with
        {
            Intent = new MoveIntent(
                ClampAxis(command.Intent.Longitudinal), ClampAxis(command.Intent.Lateral),
                command.Intent.Sprint, command.Intent.KeepFacing)
        };
        return new(CommandRejection.None);
    }

    /// <summary>Validates a normalized command against the executing tick and authority's current state.</summary>
    public static CommandRejection ValidateExecution(
        in CommandEnvelope scheduledCommand,
        MatchId matchId,
        SimulationTick executingTick,
        PlayerControl? control,
        bool movementAllowed)
    {
        CommandRejection canonical = ValidateCanonical(scheduledCommand, matchId);
        if (canonical != CommandRejection.None)
        {
            return canonical;
        }

        if (executingTick.Value == 0 || scheduledCommand.IntendedTick != executingTick)
        {
            return CommandRejection.WrongExecutionTick;
        }

        CommandRejection ownership = ValidateOwnership(scheduledCommand, control);
        if (ownership != CommandRejection.None)
        {
            return ownership;
        }

        return movementAllowed ? CommandRejection.None : CommandRejection.DisallowedPhase;
    }

    internal static CommandRejection ValidateCanonical(in CommandEnvelope command, MatchId matchId)
    {
        CommandRejection header = ValidateHeader(command, matchId);
        if (header != CommandRejection.None)
        {
            return header;
        }

        MoveIntent intent = command.Intent;
        if (!float.IsFinite(intent.Longitudinal) || !float.IsFinite(intent.Lateral))
        {
            return CommandRejection.NonfiniteIntent;
        }

        return IsCanonicalAxis(intent.Longitudinal) && IsCanonicalAxis(intent.Lateral) &&
            command.Ball.IsCanonical() && command.Contact.IsCanonical()
            ? CommandRejection.None
            : CommandRejection.Malformed;
    }

    private static CommandRejection ValidateHeader(in CommandEnvelope command, MatchId matchId)
    {
        if (command.MatchId.Value <= 0 || command.ControllerId.Value <= 0 || command.PlayerId.Value <= 0 ||
            command.Sequence <= 0)
        {
            return CommandRejection.Malformed;
        }

        if (command.SchemaVersion != ContractVersion.Current)
        {
            return CommandRejection.UnsupportedVersion;
        }

        return command.MatchId == matchId ? CommandRejection.None : CommandRejection.WrongMatch;
    }

    private static CommandRejection ValidateOwnership(in CommandEnvelope command, PlayerControl? control)
    {
        if (control is not { } binding || binding.PlayerId != command.PlayerId)
        {
            return CommandRejection.UnknownPlayer;
        }

        return binding.ControllerId == command.ControllerId
            ? CommandRejection.None
            : CommandRejection.UnauthorizedController;
    }

    private static float ClampAxis(float axis) => axis == 0 ? 0 : Math.Clamp(axis, -1, 1);

    private static bool IsCanonicalAxis(float axis) =>
        axis is >= -1 and <= 1 && BitConverter.SingleToInt32Bits(axis) != int.MinValue;
}
