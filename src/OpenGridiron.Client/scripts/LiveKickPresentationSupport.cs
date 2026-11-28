// SPDX-License-Identifier: GPL-3.0-only

using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// Presentation-only play metadata for the live kick roster. It supplies actor profiles and assignment
/// slots to <see cref="PlayView"/>; it never creates an authority, runner or outcome. Kicking slots are
/// the first eleven roster entries and receiving slots are the last eleven, matching
/// <see cref="RosterIdentityResolver.ResolveSpecialTeams"/>.
/// </summary>
internal static class LiveKickPresentationSupport
{
    public static PlayOptions CreateOptions(float lineOfScrimmageMeters, int attackSign)
    {
        PlayDefinition offense = BuildDefinition("live-kick-offense", offense: true);
        PlayDefinition defense = BuildDefinition("live-kick-defense", offense: false);
        return new PlayOptions(offense, defense, CoverageShell.Man, Seed: 1, ScriptedQuarterback: true,
            LineOfScrimmageXMeters: lineOfScrimmageMeters, AttackSign: attackSign, FullField: true);
    }

    public static PlaySetup CreateSetup(PlayOptions options) => new(
        options,
        PlayDebug.Off,
        string.Empty,
        [options.Offense.Id],
        [options.Defense.Id],
        new Dictionary<string, PlayDefinition>(StringComparer.Ordinal) { [options.Offense.Id] = options.Offense },
        new Dictionary<string, PlayDefinition>(StringComparer.Ordinal) { [options.Defense.Id] = options.Defense },
        options.Seed,
        0);

    private static PlayDefinition BuildDefinition(string id, bool offense)
    {
        PositionRole[] offenseRoles =
        [
            PositionRole.Quarterback, PositionRole.RunningBack, PositionRole.Receiver, PositionRole.Receiver,
            PositionRole.Receiver, PositionRole.TightEnd, PositionRole.Tackle, PositionRole.Guard,
            PositionRole.Center, PositionRole.Guard, PositionRole.Tackle
        ];
        PositionRole[] defenseRoles =
        [
            PositionRole.End, PositionRole.DefensiveTackle, PositionRole.DefensiveTackle, PositionRole.End,
            PositionRole.Linebacker, PositionRole.Linebacker, PositionRole.Linebacker, PositionRole.Cornerback,
            PositionRole.Cornerback, PositionRole.Safety, PositionRole.Safety
        ];
        PositionRole[] roles = offense ? offenseRoles : defenseRoles;
        var slots = new PlaySlot[roles.Length];
        var assignments = new PlayAssignment[roles.Length];
        for (int index = 0; index < roles.Length; index++)
        {
            slots[index] = new PlaySlot(index, roles[index],
                new System.Numerics.Vector2(0f, (index - 5) * 1.2f), Eligible: true);
            assignments[index] = new PlayAssignment(index,
                offense ? AssignmentKind.PassProtect : AssignmentKind.Pursue);
        }

        return new PlayDefinition(id, PlayDefinition.CurrentSchemaVersion, id, false, slots, assignments, PlayKind.Run);
    }
}
