// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;

namespace OpenGridiron.Simulation.Kicking;

/// <summary>Resolves an admitted kick without mutating the exhibition or its random streams.</summary>
public sealed class SpecialTeamsResolver : ISpecialTeamsResolver
{
    private readonly RulesetDefinition _ruleset;
    private readonly Func<TeamSide, KickerAttributes>? _kickerLookup;
    private readonly Func<TeamSide, KickerAttributes>? _punterLookup;

    public SpecialTeamsResolver(
        RulesetDefinition ruleset, Func<TeamSide, KickerAttributes>? kickerLookup = null,
        Func<TeamSide, KickerAttributes>? punterLookup = null, PlayDefinition? placeKickBlockPlay = null,
        PlayDefinition? placeKickSafePlay = null)
    {
        ArgumentNullException.ThrowIfNull(ruleset);
        ruleset.Validate();
        placeKickBlockPlay?.Validate();
        placeKickSafePlay?.Validate();
        _ruleset = ruleset;
        _kickerLookup = kickerLookup;
        _punterLookup = punterLookup;
        PlaceKickBlockPlay = placeKickBlockPlay;
        PlaceKickSafePlay = placeKickSafePlay;
    }

    /// <summary>The field-goal and extra-point block alignment and assignments the live kick executes.</summary>
    internal PlayDefinition? PlaceKickBlockPlay { get; }

    /// <summary>The safe/return place-kick look used when the defense selected a coverage call.</summary>
    internal PlayDefinition? PlaceKickSafePlay { get; }

    /// <summary>
    /// Translates the defense's selected call into its place-kick look: a pressure call (five or more
    /// rushers) or no call sends the block unit; a coverage call plays the safe/return look.
    /// </summary>
    internal PlayDefinition? PlaceKickDefense(PlayDefinition? selected)
    {
        if (selected is null || PlaceKickSafePlay is null)
        {
            return PlaceKickBlockPlay;
        }

        int rushers = 0;
        foreach (PlayAssignment assignment in selected.Assignments)
        {
            rushers += assignment.Kind == AssignmentKind.Rush ? 1 : 0;
        }

        return rushers >= 5 ? PlaceKickBlockPlay : PlaceKickSafePlay;
    }

    public KickOutcomeSnapshot Resolve(KickResolutionContext context) => Resolve(context, null);

    /// <summary>
    /// Read-only forecast used by the kick meter. It shares the committed launch profile and ball
    /// physics but omits seeded strike noise, rush, return and officiating, so it can show expected
    /// carry and aim without deciding the result. It never mutates the match or its random streams.
    /// </summary>
    public KickPreviewSnapshot Preview(KickResolutionContext context)
    {
        KickerAttributes attributes = SelectAttributes(context);
        return KickingPhysics.Preview(context, _ruleset, attributes);
    }

    internal KickoffSequence PlanKickoff(KickResolutionContext context, long tick)
    {
        var capture = new KickoffCapture();
        KickOutcomeSnapshot outcome = Resolve(context, capture);
        return new KickoffSequence(tick, outcome, capture.Flight, capture.FirstGround, capture.ReturnPath);
    }

    private KickOutcomeSnapshot Resolve(KickResolutionContext context, KickoffCapture? capture)
    {
        KickerAttributes attributes = SelectAttributes(context);
        return KickingPhysics.Resolve(context, _ruleset, attributes, capture);
    }

    private KickerAttributes SelectAttributes(KickResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context.Snapshot, nameof(context));
        if (!context.Intent.IsValid() || !Enum.IsDefined(context.KickingTeam) ||
            context.KickingAttackSign is not (-1 or 1) ||
            (context.Intent.Kind is KickKind.FieldGoal or KickKind.ExtraPoint or KickKind.Punt &&
             context.Snapshot.DownDistance.LineOfScrimmageYardsFromOwnGoal is not (>= 0 and <= 100)))
        {
            throw new ArgumentException("The kick needs a valid intent, team, attack direction and spot.", nameof(context));
        }

        KickerAttributes attributes = context.Intent.Kind == KickKind.Punt
            ? _punterLookup?.Invoke(context.KickingTeam) ?? KickerAttributes.PunterReference
            : _kickerLookup?.Invoke(context.KickingTeam) ?? KickerAttributes.Reference;
        attributes.Validate();
        return attributes;
    }
}
