// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Strategy;

/// <summary>
/// What one <see cref="AiDifficulty"/> level changes for a computer-controlled team: its players' decision and
/// execution skill ratings, and how much football knowledge its coach brings to each call. Body ratings (mass,
/// speed, acceleration, strength, balance, reach, arm strength) are never touched, so a harder opponent is a
/// sharper, more polished team rather than a faster or heavier one. Every change is documented and applies to
/// the computer-controlled side only.
/// </summary>
/// <param name="Level">The difficulty level.</param>
/// <param name="CognitionShift">
/// Fraction of the remaining distance by which awareness, reaction speed and vision move toward 1 (positive)
/// or toward 0 (negative). A proportional shift keeps every player's rank on the roster.
/// </param>
/// <param name="SkillShift">
/// The same proportional shift for execution skills: quarterback accuracy, mechanics, footwork and
/// anticipation; receivers' hands and tracking; and tackle, block and shed technique, anticipation and ball
/// security.
/// </param>
/// <param name="RiskShift">Added to risk tolerance: rookies force throws, veterans take what is there.</param>
/// <param name="ConceptWeight">How strongly the coach calls concepts that beat the expected coverage or offense.</param>
/// <param name="MatchupWeight">How strongly the coach plays to the roster's strengths against the opponent's.</param>
/// <param name="AdaptationWeight">Scale on the confidence the coach places in observed opponent tendencies.</param>
/// <param name="ResultsWeight">
/// How strongly the coach goes back to what is working in this game and moves off coverages that are beaten.
/// </param>
/// <remarks>
/// Every knowledge weight scales a bounded multiplier on the situational coach's own call weights, so a rookie
/// coach calls close to its situational tendencies and a legend layers more coverage, matchup and film
/// knowledge on top. Calls stay sampled at every level, so no coach is fully predictable.
/// </remarks>
public sealed record AiDifficultyProfile(
    AiDifficulty Level,
    float CognitionShift,
    float SkillShift,
    float RiskShift,
    float ConceptWeight,
    float MatchupWeight,
    float AdaptationWeight,
    float ResultsWeight)
{
    public static AiDifficultyProfile Rookie { get; } = new(AiDifficulty.Rookie, -0.45f, -0.07f, 0.18f, 0.1f, 0.2f, 0.35f, 0.2f);

    /// <summary>The reference level: roster ratings unchanged and the full situational coach.</summary>
    public static AiDifficultyProfile Pro { get; } = new(AiDifficulty.Pro, 0f, 0f, 0f, 0.6f, 0.6f, 1f, 0.6f);

    public static AiDifficultyProfile AllPro { get; } = new(AiDifficulty.AllPro, 0.3f, 0.12f, -0.04f, 0.9f, 0.85f, 1.15f, 0.9f);
    public static AiDifficultyProfile Legend { get; } = new(AiDifficulty.Legend, 0.55f, 0.22f, -0.08f, 1.2f, 1f, 1.3f, 1.2f);

    public static AiDifficultyProfile For(AiDifficulty level) => level switch
    {
        AiDifficulty.Rookie => Rookie,
        AiDifficulty.Pro => Pro,
        AiDifficulty.AllPro => AllPro,
        AiDifficulty.Legend => Legend,
        _ => throw new ArgumentOutOfRangeException(nameof(level))
    };

    /// <summary>
    /// The profile for <paramref name="team"/>: its configured level while the computer controls it, else the
    /// reference. A human team's teammates always act on their own ratings.
    /// </summary>
    public static AiDifficultyProfile For(ExhibitionConfig config, TeamSide team)
    {
        ArgumentNullException.ThrowIfNull(config);
        ControlMode control = team == TeamSide.Home ? config.HomeControl : config.AwayControl;
        return control == ControlMode.Ai ? For(config.DifficultyFor(team)) : Pro;
    }

    /// <summary>True when this level leaves player ratings exactly as authored.</summary>
    public bool KeepsRatings => CognitionShift == 0f && SkillShift == 0f && RiskShift == 0f;

    /// <summary>Applies the cognitive shift to one player's decision ratings. Physical ratings are not inputs.</summary>
    public PlayerIntelligenceProfile Apply(PlayerIntelligenceProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (KeepsRatings)
        {
            return profile;
        }

        return profile with
        {
            Awareness = Shift(profile.Awareness, CognitionShift),
            ReactionSpeed = Shift(profile.ReactionSpeed, CognitionShift),
            Vision = Shift(profile.Vision, CognitionShift),
            TechniqueDiscipline = Shift(profile.TechniqueDiscipline, CognitionShift),
            RiskTolerance = Math.Clamp(profile.RiskTolerance + RiskShift, 0f, 1f)
        };
    }

    /// <summary>Applies the execution-skill shift to one player's contact technique. Body ratings are unchanged.</summary>
    public ContactAttributes Apply(ContactAttributes contact)
    {
        ArgumentNullException.ThrowIfNull(contact);
        return SkillShift == 0f
            ? contact
            : contact with
            {
                TackleTechnique = Shift(contact.TackleTechnique, SkillShift),
                BlockTechnique = Shift(contact.BlockTechnique, SkillShift),
                ShedTechnique = Shift(contact.ShedTechnique, SkillShift),
                Anticipation = Shift(contact.Anticipation, SkillShift),
                BallSecurity = Shift(contact.BallSecurity, SkillShift)
            };
    }

    /// <summary>Applies the execution-skill shift to one receiver's hands and tracking. Reach is unchanged.</summary>
    public CatchAttributes Apply(CatchAttributes catches)
    {
        ArgumentNullException.ThrowIfNull(catches);
        return SkillShift == 0f
            ? catches
            : catches with { Hands = Shift(catches.Hands, SkillShift), Tracking = Shift(catches.Tracking, SkillShift) };
    }

    /// <summary>Applies the execution-skill shift to one passer's touch and timing. Arm strength is unchanged.</summary>
    public QuarterbackAttributes Apply(QuarterbackAttributes passer)
    {
        ArgumentNullException.ThrowIfNull(passer);
        return SkillShift == 0f
            ? passer
            : passer with
            {
                Accuracy = Shift(passer.Accuracy, SkillShift),
                MovingAccuracy = Shift(passer.MovingAccuracy, SkillShift),
                Mechanics = Shift(passer.Mechanics, SkillShift),
                Footwork = Shift(passer.Footwork, SkillShift),
                Anticipation = Shift(passer.Anticipation, SkillShift)
            };
    }

    /// <summary>
    /// Applies the decision and execution-skill shifts to one roster slot's ability override. Physical
    /// properties pass through untouched; an attribute set the override leaves to role defaults stays that way.
    /// </summary>
    public SlotAbilityOverride Apply(SlotAbilityOverride entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return KeepsRatings
            ? entry
            : entry with
            {
                Intelligence = Apply(entry.Intelligence ?? PlayerIntelligenceProfile.Reference),
                Contact = entry.Contact is null ? null : Apply(entry.Contact),
                Catch = entry.Catch is null ? null : Apply(entry.Catch),
                Quarterback = entry.Quarterback is null ? null : Apply(entry.Quarterback)
            };
    }

    /// <summary>Raises a bounded multiplicative factor to a weight in 0..2 (0 disables it, 1 applies it as authored).</summary>
    internal static float Weighted(float factor, float weight) =>
        weight == 1f ? factor : MathF.Pow(MathF.Max(factor, 1e-4f), Math.Clamp(weight, 0f, 2f));

    private static float Shift(float value, float shift) =>
        Math.Clamp(shift >= 0f ? value + shift * (1f - value) : value * (1f + shift), 0f, 1f);
}
