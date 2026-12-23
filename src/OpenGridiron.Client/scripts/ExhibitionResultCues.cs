// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Immutable;
using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;

namespace OpenGridiron.Client;

internal enum ResultCueCategory
{
    Touchdown,
    FieldGoalGood,
    FieldGoalMissed,
    Safety,
    ExtraPointGood,
    ExtraPointMissed,
    TwoPointGood,
    TwoPointFailed,
    Interception,
    FumbleLost,
    TurnoverOnDowns,
    Sack,
    LossOfYards,
    IncompletePass,
    FirstDown,
    Gain,
    NoGain,
    Touchback,
    KickPlay,
    KickBlocked,
    PenaltyEnforced,
    TwoMinuteWarning,
    Timeout,
    QuarterEnded,
    CoinToss
}

internal enum ResultCuePresentation
{
    None,
    ScorebugStripFlash,
    CenterBanner
}

/// <summary>
/// Read-only scoring-drive summary projected directly from a committed <see cref="DriveSummary"/>
/// for the GF-04 scoring-drive card.
/// </summary>
internal sealed record ScoringDriveCardData(
    TeamDefinition Team,
    ResultCueCategory Category,
    int DriveNumber,
    int Plays,
    float Yards,
    long TimeOfPossessionTicks,
    int Points,
    string Headline,
    string PlaysText,
    string PlaysUnitText,
    string YardsText,
    string TimeOfPossessionText)
{
    public static ScoringDriveCardData FromDrive(TeamDefinition team, ResultCueCategory category, DriveSummary drive)
    {
        ArgumentNullException.ThrowIfNull(team);
        ArgumentNullException.ThrowIfNull(drive);

        string headline = category == ResultCueCategory.FieldGoalGood ? "FIELD GOAL DRIVE" : "SCORING DRIVE";
        string playsText = drive.Plays.ToString(CultureInfo.InvariantCulture);
        string playsUnitText = drive.Plays == 1 ? "PLAY" : "PLAYS";
        string yardsText = ExhibitionResultCueProjector.FormatWholeYards(drive.Yards);
        string topText = ExhibitionResultCueProjector.FormatClockTicks(drive.TimeOfPossessionTicks);
        return new ScoringDriveCardData(
            team,
            category,
            drive.DriveNumber,
            drive.Plays,
            drive.Yards,
            drive.TimeOfPossessionTicks,
            drive.Points,
            headline,
            playsText,
            playsUnitText,
            yardsText,
            topText);
    }
}

/// <summary>
/// Read-only quarter-end card data projected from a committed <see cref="ExhibitionEventKind.QuarterEnded"/>
/// event during <see cref="ExhibitionPhase.QuarterBreak"/> (Q1→Q2 and Q3→Q4 only; Halftime and Final keep
/// their dedicated summary modals) for GF-08.
/// </summary>
internal sealed record QuarterEndCardData(
    int CompletedQuarter,
    int NextQuarter,
    TeamDefinition AwayTeam,
    TeamDefinition HomeTeam,
    int AwayScore,
    int HomeScore,
    TeamSide Possession,
    string Headline,
    string FieldFlipText);

/// <summary>
/// Read-only starting quarterback introduction card data projected from immutable roster ratings on each
/// team's first offensive scrimmage snap of the match (GF-08).
/// </summary>
internal sealed record QbIntroCardData(
    TeamSide TeamSide,
    TeamDefinition Team,
    PlayerId PlayerId,
    string PlayerName,
    int JerseyNumber,
    string PrimaryRatingLabel,
    int PrimaryRatingValue,
    string SecondaryRatingLabel,
    int SecondaryRatingValue);

internal sealed record ExhibitionResultCue(
    int MatchId,
    int PlayNumber,
    bool IsPlayResult,
    ResultCueCategory Category,
    string Title,
    string Detail,
    Color AccentColor,
    double DurationSeconds,
    double HoldSeconds,
    ScoringDriveCardData? ScoringDrive = null,
    TeamSide? ScoringTeam = null,
    int? DriveNumber = null,
    QuarterEndCardData? QuarterEnd = null);

/// <summary>
/// Pure read-only projector mapping committed <see cref="ExhibitionCommit"/>, <see cref="ExhibitionEvent"/>,
/// <see cref="PlayRuling"/>, and <see cref="ExhibitionBoxScore"/> facts into single-per-play HUD result cues
/// and compact situational stat summaries. Never mutates simulation state.
/// </summary>
internal static class ExhibitionResultCueProjector
{
    internal const double FirstDownFlashMaxDurationSeconds = 1.2;
    internal const double QuarterEndCardDefaultDurationSeconds = 2.2;
    internal const double QuarterEndCardMaxDurationSeconds = 2.5;
    internal const double QuarterEndBreakHoldSeconds = 1.4;
    internal const double QbIntroCardDefaultDurationSeconds = 2.2;
    internal const double QbIntroCardMaxDurationSeconds = 2.5;

    private static readonly Color Gold = new("#ffd36e");
    private static readonly Color Red = new("#ff6b6b");
    private static readonly Color Green = new("#73e896");
    private static readonly Color Blue = new("#58bfff");
    private static readonly Color Slate = new("#9cc2da");

    /// <summary>
    /// Maps each <see cref="ResultCueCategory"/> to its broadcast HUD presentation surface (GF-03).
    /// First downs flash the scorebug down-and-distance strip; centre banners are reserved strictly
    /// for scores, turnovers, sacks, missed/blocked kicks, and safeties.
    /// </summary>
    internal static ResultCuePresentation PresentationFor(ResultCueCategory category) => category switch
    {
        ResultCueCategory.Touchdown
            or ResultCueCategory.FieldGoalGood
            or ResultCueCategory.ExtraPointGood
            or ResultCueCategory.TwoPointGood
            or ResultCueCategory.Safety
            or ResultCueCategory.Interception
            or ResultCueCategory.FumbleLost
            or ResultCueCategory.TurnoverOnDowns
            or ResultCueCategory.Sack
            or ResultCueCategory.FieldGoalMissed
            or ResultCueCategory.ExtraPointMissed
            or ResultCueCategory.KickBlocked => ResultCuePresentation.CenterBanner,
        ResultCueCategory.FirstDown => ResultCuePresentation.ScorebugStripFlash,
        ResultCueCategory.TwoPointFailed
            or ResultCueCategory.LossOfYards
            or ResultCueCategory.IncompletePass
            or ResultCueCategory.Gain
            or ResultCueCategory.NoGain
            or ResultCueCategory.Touchback
            or ResultCueCategory.KickPlay
            or ResultCueCategory.PenaltyEnforced
            or ResultCueCategory.TwoMinuteWarning
            or ResultCueCategory.Timeout
            or ResultCueCategory.QuarterEnded
            or ResultCueCategory.CoinToss => ResultCuePresentation.None,
        _ => ResultCuePresentation.None
    };

    /// <summary>
    /// Projects a scoring-drive card from a committed <see cref="ExhibitionBoxScore"/> when a scoring
    /// cue arrives through a live-kick path that does not carry the box score directly.
    /// </summary>
    internal static ScoringDriveCardData? FindScoringDriveCard(
        ExhibitionBoxScore boxScore,
        TeamSide scorer,
        int driveNumber,
        ResultCueCategory category,
        TeamDefinition home,
        TeamDefinition away)
    {
        ArgumentNullException.ThrowIfNull(boxScore);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(away);

        if (category is not (ResultCueCategory.Touchdown or ResultCueCategory.FieldGoalGood))
        {
            return null;
        }

        DriveSummary? drive = FindScoringDrive(boxScore, scorer, driveNumber);
        if (drive is null)
        {
            return null;
        }

        TeamDefinition scorerTeam = scorer == TeamSide.Home ? home : away;
        return ScoringDriveCardData.FromDrive(scorerTeam, category, drive);
    }

    public static ExhibitionResultCue? ProjectPlayCue(
        ExhibitionCommit commit,
        ExhibitionBoxScore boxScore,
        TeamDefinition home,
        TeamDefinition away)
    {
        ArgumentNullException.ThrowIfNull(commit);
        ArgumentNullException.ThrowIfNull(boxScore);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(away);

        if (commit.Play is not { } play)
        {
            return null;
        }

        PlayRuling ruling = play.Ruling;
        ExhibitionSnapshot after = commit.After;
        TeamSide offense = play.Offense;
        TeamSide defense = offense == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
        TeamDefinition offenseTeam = offense == TeamSide.Home ? home : away;
        TeamDefinition defenseTeam = defense == TeamSide.Home ? home : away;
        Color offenseColor = new(offenseTeam.PrimaryColorHex);
        Color defenseColor = new(defenseTeam.PrimaryColorHex);
        int matchId = after.MatchId.Value;
        int playNumber = after.PlayNumber;
        bool sacked = HasEvent(play.SimulationEvents, SimulationEventKind.QuarterbackSacked);
        bool passDefended = HasEvent(play.SimulationEvents, SimulationEventKind.PassDefended);
        bool declinedPenalty = commit.Events.Any(static e => e.Kind == ExhibitionEventKind.PenaltyDeclined);
        string declinedSuffix = declinedPenalty ? " · Penalty declined" : string.Empty;
        string nextSituation = SituationDisplayFormatter.FormatDownDistance(after.DownDistance);

        // 1. Scoring plays first (including scoring-drive summaries for TD & FG!)
        if (ruling.ScoringKind == ScoringKind.Touchdown)
        {
            TeamSide scorer = ruling.ScoringTeam ?? offense;
            TeamDefinition scorerTeam = scorer == TeamSide.Home ? home : away;
            Color accent = new(scorerTeam.PrimaryColorHex);
            bool isKickReturnTd = play.Kick is not null;
            bool isDefensiveTd = !isKickReturnTd && (ruling.PossessionChanged || scorer != offense);
            string title = isKickReturnTd ? "KICK RETURN TOUCHDOWN!"
                : isDefensiveTd ? (ruling.OutcomeKind == PlayOutcomeKind.Interception ? "PICK-SIX TOUCHDOWN!" : "DEFENSIVE TOUCHDOWN!")
                : "TOUCHDOWN!";

            DriveSummary? drive = !isKickReturnTd && !isDefensiveTd
                ? FindScoringDrive(boxScore, scorer, commit.Before.DriveNumber)
                : null;
            ScoringDriveCardData? scoringDrive = drive is not null
                ? ScoringDriveCardData.FromDrive(scorerTeam, ResultCueCategory.Touchdown, drive)
                : null;
            string detail = drive is not null
                ? string.Create(CultureInfo.InvariantCulture,
                    $"{scorerTeam.Abbreviation} +{ruling.PointsAwarded} · {FormatDriveSummary(drive)}")
                : isKickReturnTd && play.Kick is { } kick
                    ? string.Create(CultureInfo.InvariantCulture,
                        $"{scorerTeam.City} {scorerTeam.Name} +{ruling.PointsAwarded} · {kick.ReturnYards:0} yd return")
                    : string.Create(CultureInfo.InvariantCulture,
                        $"{scorerTeam.City} {scorerTeam.Name} +{ruling.PointsAwarded} · {FormatSignedYards(ruling.YardsGained)}");

            return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.Touchdown,
                title, detail, accent, DurationSeconds: 2.8, HoldSeconds: 1.45,
                ScoringDrive: scoringDrive, ScoringTeam: scorer, DriveNumber: commit.Before.DriveNumber);
        }

        if (ruling.ScoringKind == ScoringKind.FieldGoal)
        {
            TeamSide scorer = ruling.ScoringTeam ?? offense;
            TeamDefinition scorerTeam = scorer == TeamSide.Home ? home : away;
            Color accent = new(scorerTeam.PrimaryColorHex);
            int fgYards = (int)MathF.Round(100f - play.StartingSituation.LineOfScrimmageYardsFromOwnGoal + 17f);
            DriveSummary? drive = FindScoringDrive(boxScore, scorer, commit.Before.DriveNumber);
            ScoringDriveCardData? scoringDrive = drive is not null
                ? ScoringDriveCardData.FromDrive(scorerTeam, ResultCueCategory.FieldGoalGood, drive)
                : null;
            string detail = drive is not null
                ? string.Create(CultureInfo.InvariantCulture,
                    $"{scorerTeam.Abbreviation} +{ruling.PointsAwarded} · {FormatDriveSummary(drive)}")
                : string.Create(CultureInfo.InvariantCulture, $"{scorerTeam.Abbreviation} +{ruling.PointsAwarded}");
            return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.FieldGoalGood,
                string.Create(CultureInfo.InvariantCulture, $"{fgYards} YD FIELD GOAL GOOD!"),
                detail, accent, DurationSeconds: 2.5, HoldSeconds: 1.25,
                ScoringDrive: scoringDrive, ScoringTeam: scorer, DriveNumber: commit.Before.DriveNumber);
        }

        if (ruling.ScoringKind == ScoringKind.Safety)
        {
            TeamSide scorer = ruling.ScoringTeam ?? defense;
            TeamDefinition scorerTeam = scorer == TeamSide.Home ? home : away;
            string reason = sacked ? "QB sacked in end zone" : "Ball carrier downed in end zone";
            return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.Safety,
                "SAFETY!",
                string.Create(CultureInfo.InvariantCulture, $"{scorerTeam.Abbreviation} +{ruling.PointsAwarded} · {reason}"),
                new Color(scorerTeam.PrimaryColorHex), DurationSeconds: 2.4, HoldSeconds: 1.2);
        }

        if (ruling.ScoringKind == ScoringKind.ExtraPoint)
        {
            TeamSide scorer = ruling.ScoringTeam ?? offense;
            TeamDefinition scorerTeam = scorer == TeamSide.Home ? home : away;
            return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.ExtraPointGood,
                "EXTRA POINT GOOD!",
                string.Create(CultureInfo.InvariantCulture, $"{scorerTeam.Abbreviation} +{ruling.PointsAwarded}"),
                new Color(scorerTeam.PrimaryColorHex), DurationSeconds: 1.9, HoldSeconds: 0.9);
        }

        if (ruling.ScoringKind == ScoringKind.TwoPoint)
        {
            TeamSide scorer = ruling.ScoringTeam ?? offense;
            TeamDefinition scorerTeam = scorer == TeamSide.Home ? home : away;
            return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.TwoPointGood,
                "2-POINT CONVERSION GOOD!",
                string.Create(CultureInfo.InvariantCulture, $"{scorerTeam.Abbreviation} +{ruling.PointsAwarded}"),
                new Color(scorerTeam.PrimaryColorHex), DurationSeconds: 2.2, HoldSeconds: 1.1);
        }

        if (ruling.ScoringKind == ScoringKind.DefensiveTwoPoint)
        {
            TeamSide scorer = ruling.ScoringTeam ?? defense;
            TeamDefinition scorerTeam = scorer == TeamSide.Home ? home : away;
            return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.TwoPointGood,
                "DEFENSIVE 2-PT RETURN!",
                string.Create(CultureInfo.InvariantCulture, $"{scorerTeam.Abbreviation} +{ruling.PointsAwarded}"),
                new Color(scorerTeam.PrimaryColorHex), DurationSeconds: 2.2, HoldSeconds: 1.1);
        }

        if (ruling.OutcomeKind == PlayOutcomeKind.Try && !ruling.ReplayDown)
        {
            bool isPat = play.Kick?.Kind == KickKind.ExtraPoint ||
                         commit.Events.Any(static e => e.Kind == ExhibitionEventKind.ExtraPointMissed);
            return new ExhibitionResultCue(
                matchId, playNumber, true,
                isPat ? ResultCueCategory.ExtraPointMissed : ResultCueCategory.TwoPointFailed,
                isPat ? "EXTRA POINT MISSED" : "2-POINT CONVERSION FAILED",
                string.Create(CultureInfo.InvariantCulture, $"{offenseTeam.Abbreviation} no good"),
                Red, DurationSeconds: 1.9, HoldSeconds: 0.9);
        }

        // 2. Nullified play (Penalty enforced / offsetting)
        if (ruling.OutcomeKind == PlayOutcomeKind.NoPlay)
        {
            bool offsetting = commit.Events.Any(static e =>
                e.Kind == ExhibitionEventKind.PenaltyEnforced &&
                string.Equals(e.Detail, nameof(PenaltyDecisionKind.Offsetting), StringComparison.Ordinal));
            if (offsetting)
            {
                return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.PenaltyEnforced,
                    "OFFSETTING PENALTIES",
                    string.Create(CultureInfo.InvariantCulture, $"Replay down · {nextSituation}"),
                    Gold, DurationSeconds: 2.0, HoldSeconds: 1.0);
            }

            PenaltyFlag? enforced = commit.Events
                .FirstOrDefault(static e => e.Kind == ExhibitionEventKind.PenaltyEnforced && e.Penalty is not null)
                ?.Penalty ?? (ruling.Penalties.IsDefaultOrEmpty ? null : ruling.Penalties[0]);
            if (enforced is not null)
            {
                TeamDefinition offender = enforced.OffendingTeam == TeamSide.Home ? home : away;
                string yardsText = enforced.Yardage > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"{enforced.Yardage:0} yds")
                    : "Spot foul";
                return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.PenaltyEnforced,
                    string.Create(CultureInfo.InvariantCulture, $"PENALTY · {FormatPenaltyName(enforced.Kind)}"),
                    string.Create(CultureInfo.InvariantCulture, $"{offender.Abbreviation} ({yardsText}) · {nextSituation}"),
                    Gold, DurationSeconds: 2.1, HoldSeconds: 1.0);
            }
        }

        // 3. Kick plays (Field Goal Missed, Punt, Kickoff, Touchback)
        if (play.Kick is { } kickOutcome)
        {
            if (kickOutcome.Kind == KickKind.FieldGoal && kickOutcome.ResultKind != KickResultKind.Good)
            {
                return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.FieldGoalMissed,
                    "FIELD GOAL NO GOOD",
                    string.Create(CultureInfo.InvariantCulture, $"{FormatKickResult(kickOutcome)} · {defenseTeam.Abbreviation} ball"),
                    Red, DurationSeconds: 2.1, HoldSeconds: 1.0);
            }

            if (ruling.OutcomeKind == PlayOutcomeKind.Touchback ||
                kickOutcome.ResultKind is KickResultKind.Touchback20 or KickResultKind.Touchback35)
            {
                TeamDefinition nextTeam = ruling.NextPossessionTeam == TeamSide.Home ? home : away;
                return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.Touchback,
                    "TOUCHBACK",
                    string.Create(CultureInfo.InvariantCulture, $"{nextTeam.Abbreviation} ball · {nextSituation}"),
                    Slate, DurationSeconds: 1.8, HoldSeconds: 0.85);
            }

            return BuildKickCue(matchId, playNumber, kickOutcome, ruling, home, away, nextSituation);
        }

        if (ruling.OutcomeKind == PlayOutcomeKind.Touchback)
        {
            TeamDefinition nextTeam = ruling.NextPossessionTeam == TeamSide.Home ? home : away;
            return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.Touchback,
                "TOUCHBACK",
                string.Create(CultureInfo.InvariantCulture, $"{nextTeam.Abbreviation} ball · {nextSituation}"),
                Slate, DurationSeconds: 1.8, HoldSeconds: 0.85);
        }

        // 4. Turnovers
        if (ruling.OutcomeKind == PlayOutcomeKind.Interception ||
            (ruling.PossessionChanged && HasEvent(play.SimulationEvents, SimulationEventKind.Interception)))
        {
            TeamDefinition nextTeam = ruling.NextPossessionTeam == TeamSide.Home ? home : away;
            return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.Interception,
                "INTERCEPTION!",
                string.Create(CultureInfo.InvariantCulture, $"{nextTeam.Abbreviation} ball · {nextSituation}{declinedSuffix}"),
                new Color(nextTeam.PrimaryColorHex), DurationSeconds: 2.3, HoldSeconds: 1.2);
        }

        if (ruling.OutcomeKind == PlayOutcomeKind.Fumble && ruling.PossessionChanged)
        {
            TeamDefinition nextTeam = ruling.NextPossessionTeam == TeamSide.Home ? home : away;
            return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.FumbleLost,
                "FUMBLE LOST!",
                string.Create(CultureInfo.InvariantCulture, $"{nextTeam.Abbreviation} recovers · {nextSituation}{declinedSuffix}"),
                new Color(nextTeam.PrimaryColorHex), DurationSeconds: 2.3, HoldSeconds: 1.2);
        }

        if (ruling.OutcomeKind == PlayOutcomeKind.TurnoverOnDowns)
        {
            TeamDefinition nextTeam = ruling.NextPossessionTeam == TeamSide.Home ? home : away;
            string playNote = sacked
                ? string.Create(CultureInfo.InvariantCulture, $"Sack ({FormatSignedYards(ruling.YardsGained)})")
                : ruling.OutcomeKind == PlayOutcomeKind.IncompletePass
                    ? "Incomplete"
                    : FormatSignedYards(ruling.YardsGained);
            return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.TurnoverOnDowns,
                "TURNOVER ON DOWNS",
                string.Create(CultureInfo.InvariantCulture, $"{nextTeam.Abbreviation} ball · {playNote}{declinedSuffix}"),
                new Color(nextTeam.PrimaryColorHex), DurationSeconds: 2.2, HoldSeconds: 1.1);
        }

        // 5. Sack
        if (sacked)
        {
            return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.Sack,
                "SACK!",
                string.Create(CultureInfo.InvariantCulture,
                    $"{defenseTeam.Abbreviation} drops QB ({FormatSignedYards(ruling.YardsGained)}) · {nextSituation}{declinedSuffix}"),
                Red, DurationSeconds: 2.1, HoldSeconds: 1.15);
        }

        // 6. Incomplete pass / Spike
        if (ruling.OutcomeKind == PlayOutcomeKind.IncompletePass)
        {
            bool isSpike = string.Equals(commit.Before.SelectedOffensePlayId, "qb-spike", StringComparison.Ordinal);
            string title = isSpike ? "QB SPIKE"
                : passDefended ? "PASS DEFENDED"
                : "INCOMPLETE PASS";
            string detail = isSpike
                ? string.Create(CultureInfo.InvariantCulture, $"Clock stopped · {nextSituation}{declinedSuffix}")
                : string.Create(CultureInfo.InvariantCulture, $"{offenseTeam.Abbreviation} · No gain · {nextSituation}{declinedSuffix}");
            return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.IncompletePass,
                title, detail, Slate, DurationSeconds: 1.8, HoldSeconds: 0.90);
        }

        // 7. Loss of yards (non-sack TFL / negative completion)
        if (ruling.YardsGained <= -0.5f)
        {
            string playType = ruling.Completion ? "pass" : "run";
            return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.LossOfYards,
                "LOSS OF YARDS",
                string.Create(CultureInfo.InvariantCulture,
                    $"{defenseTeam.Abbreviation} stop ({playType} {FormatSignedYards(ruling.YardsGained)}) · {nextSituation}{declinedSuffix}"),
                Red, DurationSeconds: 2.0, HoldSeconds: 1.0);
        }

        // 8. First down gain (flashes the scorebug down-and-distance strip for <= 1.2 s instead of a centre banner)
        if (ruling.FirstDownEarned)
        {
            string playType = ruling.Completion ? "pass" : "run";
            return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.FirstDown,
                "FIRST DOWN!",
                string.Create(CultureInfo.InvariantCulture,
                    $"{offenseTeam.Abbreviation} {playType} {FormatSignedYards(ruling.YardsGained)} · {nextSituation}{declinedSuffix}"),
                Green, DurationSeconds: 1.15, HoldSeconds: 1.0);
        }

        // 9. Positive gain or no gain
        string kindLabel = ruling.Completion ? "PASS COMPLETE" : "RUSH";
        if (ruling.YardsGained >= 0.5f)
        {
            return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.Gain,
                string.Create(CultureInfo.InvariantCulture, $"{kindLabel} {FormatSignedYards(ruling.YardsGained).ToUpperInvariant()}"),
                string.Create(CultureInfo.InvariantCulture, $"{offenseTeam.Abbreviation} · {nextSituation}{declinedSuffix}"),
                Blue, DurationSeconds: 1.7, HoldSeconds: 0.85);
        }

        return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.NoGain,
            string.Create(CultureInfo.InvariantCulture, $"{kindLabel} · NO GAIN"),
            string.Create(CultureInfo.InvariantCulture, $"{offenseTeam.Abbreviation} · {nextSituation}{declinedSuffix}"),
            Slate, DurationSeconds: 1.7, HoldSeconds: 0.85);
    }

    public static ExhibitionResultCue ProjectKickoffOutcomeCue(
        ExhibitionSnapshot before,
        ExhibitionSnapshot after,
        KickOutcomeSnapshot kick,
        ImmutableArray<ExhibitionEvent> events,
        TeamDefinition home,
        TeamDefinition away)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(kick);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(away);

        TeamSide kicking = before.KickingTeam ?? before.Possession;
        TeamSide receiving = kicking == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
        TeamDefinition kickingTeam = kicking == TeamSide.Home ? home : away;
        TeamDefinition receivingTeam = receiving == TeamSide.Home ? home : away;
        int matchId = after.MatchId.Value;
        int playNumber = after.PlayNumber;

        if (events.FirstOrDefault(static e => e.Kind == ExhibitionEventKind.PenaltyFlagged)?.Penalty is { } flag)
        {
            TeamDefinition offender = flag.OffendingTeam == TeamSide.Home ? home : away;
            return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.PenaltyEnforced,
                string.Create(CultureInfo.InvariantCulture, $"FLAG · {FormatPenaltyName(flag.Kind)}"),
                string.Create(CultureInfo.InvariantCulture, $"{offender.Abbreviation} · {flag.Reason}"),
                Gold, DurationSeconds: 2.2, HoldSeconds: 0);
        }

        bool returnTd = kick.ResultKind == KickResultKind.Returned &&
            MathF.Abs(kick.FinalSpotXMeters) >= (float)FieldDimensions.Reference.GoalLineXMeters - 0.01f;
        if (returnTd)
        {
            return new ExhibitionResultCue(matchId, playNumber, true, ResultCueCategory.Touchdown,
                "KICK RETURN TOUCHDOWN!",
                string.Create(CultureInfo.InvariantCulture,
                    $"{receivingTeam.City} {receivingTeam.Name} +6 · {kick.ReturnYards:0} yd return"),
                new Color(receivingTeam.PrimaryColorHex), DurationSeconds: 2.6, HoldSeconds: 0);
        }

        if (kick.Kind is KickKind.FieldGoal or KickKind.ExtraPoint &&
            kick.ResultKind is KickResultKind.Good or KickResultKind.MissedWideLeft or KickResultKind.MissedWideRight or
                KickResultKind.Short or KickResultKind.Blocked)
        {
            // Live place kicks share this projector with kickoffs; a scoring or failed place kick must never read as
            // a downed kick credited to the receiving side.
            bool fieldGoal = kick.Kind == KickKind.FieldGoal;
            bool good = kick.ResultKind == KickResultKind.Good;
            string placeTitle = (good, kick.ResultKind) switch
            {
                (true, _) => fieldGoal ? "FIELD GOAL GOOD!" : "EXTRA POINT GOOD",
                (_, KickResultKind.Blocked) => fieldGoal ? "FIELD GOAL BLOCKED!" : "EXTRA POINT BLOCKED!",
                (_, KickResultKind.MissedWideLeft) => "NO GOOD · WIDE LEFT",
                (_, KickResultKind.MissedWideRight) => "NO GOOD · WIDE RIGHT",
                _ => "NO GOOD · SHORT"
            };
            string placeDetail = good
                ? string.Create(CultureInfo.InvariantCulture,
                    $"{kickingTeam.City} {kickingTeam.Name} +{(fieldGoal ? 3 : 1)}")
                : fieldGoal
                    ? string.Create(CultureInfo.InvariantCulture, $"{receivingTeam.Abbreviation} ball")
                    : string.Create(CultureInfo.InvariantCulture, $"{kickingTeam.Abbreviation} · no point");
            ResultCueCategory category = (fieldGoal, good) switch
            {
                (true, true) => ResultCueCategory.FieldGoalGood,
                (true, false) => ResultCueCategory.FieldGoalMissed,
                (false, true) => ResultCueCategory.ExtraPointGood,
                _ => ResultCueCategory.ExtraPointMissed
            };
            return new ExhibitionResultCue(matchId, playNumber, true, category, placeTitle, placeDetail,
                new Color(good ? kickingTeam.PrimaryColorHex : receivingTeam.PrimaryColorHex),
                DurationSeconds: 2.4, HoldSeconds: 0,
                ScoringTeam: good ? kicking : null,
                DriveNumber: fieldGoal && good ? before.DriveNumber : null);
        }

        string title = kick.ResultKind switch
        {
            KickResultKind.Touchback20 or KickResultKind.Touchback35 => "TOUCHBACK",
            KickResultKind.Blocked => kick.Kind == KickKind.Punt ? "PUNT BLOCKED!" : "KICK BLOCKED!",
            KickResultKind.Returned => string.Create(CultureInfo.InvariantCulture,
                $"RETURNED TO THE {DisplayYard(kick.FinalSpotXMeters)}"),
            KickResultKind.FairCatch => "FAIR CATCH",
            KickResultKind.OutOfBounds => "KICK OUT OF BOUNDS",
            KickResultKind.ShortOfLandingZone => "SHORT OF LANDING ZONE",
            KickResultKind.OnsideRecoveredKicking => "ONSIDE RECOVERED!",
            KickResultKind.OnsideRecoveredReceiving => "ONSIDE RECOVERED",
            _ => kick.Kind == KickKind.Punt ? "PUNT DOWNED" : "KICK DOWNED"
        };
        string detail = kick.ResultKind == KickResultKind.Returned
            ? string.Create(CultureInfo.InvariantCulture, $"{receivingTeam.Abbreviation} · {kick.ReturnYards:0} YD RETURN")
            : string.Create(CultureInfo.InvariantCulture, $"{receivingTeam.Abbreviation} ball");
        ResultCueCategory kickCategory = kick.ResultKind switch
        {
            KickResultKind.Touchback20 or KickResultKind.Touchback35 => ResultCueCategory.Touchback,
            KickResultKind.Blocked => ResultCueCategory.KickBlocked,
            _ => ResultCueCategory.KickPlay
        };
        return new ExhibitionResultCue(matchId, playNumber, true, kickCategory,
            title, detail,
            new Color(kickCategory == ResultCueCategory.KickBlocked ? receivingTeam.PrimaryColorHex : kickingTeam.PrimaryColorHex),
            DurationSeconds: 2.2, HoldSeconds: 0);
    }

    public static ExhibitionResultCue? ProjectEventCue(
        ExhibitionCommit commit,
        TeamDefinition home,
        TeamDefinition away)
    {
        ArgumentNullException.ThrowIfNull(commit);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(away);

        if (commit.Events.IsDefaultOrEmpty || commit.Play is not null)
        {
            return null;
        }

        int matchId = commit.After.MatchId.Value;
        int playNumber = commit.After.PlayNumber;

        ExhibitionEvent? chosen =
            FindGameEvent(commit.Events, ExhibitionEventKind.TwoMinuteWarning) ??
            FindGameEvent(commit.Events, ExhibitionEventKind.TimeoutCalled) ??
            FindGameEvent(commit.Events, ExhibitionEventKind.QuarterEnded) ??
            FindGameEvent(commit.Events, ExhibitionEventKind.CoinTossResolved);
        if (chosen is null)
        {
            return null;
        }

        TeamDefinition? team = chosen.Team is { } side ? (side == TeamSide.Home ? home : away) : null;
        Color accent = team is not null ? new Color(team.PrimaryColorHex) : Gold;

        return chosen.Kind switch
        {
            ExhibitionEventKind.TwoMinuteWarning => new ExhibitionResultCue(
                matchId, playNumber, false, ResultCueCategory.TwoMinuteWarning,
                "TWO-MINUTE WARNING", "Clock stopped · Media timeout", Gold, DurationSeconds: 2.0, HoldSeconds: 0.9),
            ExhibitionEventKind.TimeoutCalled => new ExhibitionResultCue(
                matchId, playNumber, false, ResultCueCategory.Timeout,
                "TIMEOUT",
                string.Create(CultureInfo.InvariantCulture,
                    $"{team?.City} {team?.Name} · {(chosen.Team == TeamSide.Home ? commit.After.Score.HomeTimeouts : commit.After.Score.AwayTimeouts)} remaining"),
                accent, DurationSeconds: 1.8, HoldSeconds: 0),
            ExhibitionEventKind.QuarterEnded => BuildQuarterEndedCue(commit, home, away),
            ExhibitionEventKind.CoinTossResolved => new ExhibitionResultCue(
                matchId, playNumber, false, ResultCueCategory.CoinToss,
                "COIN TOSS",
                string.Create(CultureInfo.InvariantCulture, $"{team?.Abbreviation} won toss · {chosen.Detail}"),
                accent, DurationSeconds: 2.0, HoldSeconds: 0),
            _ => null
        };
    }

    /// <summary>
    /// Projects a compact GF-08 quarter-end card for Q1→Q2 and Q3→Q4 transitions only.
    /// Halftime (end of Q2) and Final/Overtime (end of Q4) keep their dedicated summary flows.
    /// </summary>
    internal static QuarterEndCardData? ProjectQuarterEndCard(
        ExhibitionSnapshot before,
        ExhibitionSnapshot after,
        TeamDefinition home,
        TeamDefinition away)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(away);

        if (after.Phase != ExhibitionPhase.QuarterBreak || before.GameClock.IsOvertime)
        {
            return null;
        }

        int completedQuarter = before.GameClock.Quarter;
        if (completedQuarter is not (1 or 3))
        {
            return null;
        }

        int nextQuarter = completedQuarter + 1;
        TeamDefinition possessionTeam = after.Possession == TeamSide.Home ? home : away;
        string situation = SituationDisplayFormatter.FormatDownDistance(after.DownDistance);
        return new QuarterEndCardData(
            CompletedQuarter: completedQuarter,
            NextQuarter: nextQuarter,
            AwayTeam: away,
            HomeTeam: home,
            AwayScore: after.Score.AwayScore,
            HomeScore: after.Score.HomeScore,
            Possession: after.Possession,
            Headline: string.Create(CultureInfo.InvariantCulture, $"END OF Q{completedQuarter}"),
            FieldFlipText: string.Create(CultureInfo.InvariantCulture,
                $"FIELD FLIP · Q{nextQuarter} NEXT · {possessionTeam.Abbreviation} {situation}"));
    }

    /// <summary>
    /// Projects a compact GF-08 QB introduction card (name, number, ARM and ACC ratings) from the
    /// possessing team's immutable roster on an offensive scrimmage pre-snap.
    /// </summary>
    internal static QbIntroCardData? ProjectQbIntroCard(
        ExhibitionSnapshot snapshot,
        TeamDefinition home,
        TeamDefinition away)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(away);

        if (snapshot.Phase != ExhibitionPhase.PreSnap ||
            snapshot.DownDistance.IsKickoff ||
            snapshot.DownDistance.IsTryAttempt ||
            snapshot.KickLive is not null)
        {
            return null;
        }

        TeamDefinition offenseTeam = snapshot.Possession == TeamSide.Home ? home : away;
        RosterPlayerDefinition? qb = offenseTeam.Roster
            .Where(static p => p.PrimaryRole == PositionRole.Quarterback)
            .OrderBy(static p => p.DepthOrder)
            .ThenBy(static p => p.PlayerId.Value)
            .FirstOrDefault();
        if (qb is null)
        {
            return null;
        }

        int armRating = Math.Clamp(
            (int)MathF.Round(80f + (qb.Quarterback.MaximumThrowMetersPerSecond - 30f) * 2.5f,
                MidpointRounding.AwayFromZero),
            40, 99);
        int accuracyRating = Math.Clamp(
            (int)MathF.Round(qb.Quarterback.Accuracy * 100f, MidpointRounding.AwayFromZero),
            1, 99);

        return new QbIntroCardData(
            TeamSide: snapshot.Possession,
            Team: offenseTeam,
            PlayerId: qb.PlayerId,
            PlayerName: qb.Name,
            JerseyNumber: qb.JerseyNumber,
            PrimaryRatingLabel: "ARM",
            PrimaryRatingValue: armRating,
            SecondaryRatingLabel: "ACC",
            SecondaryRatingValue: accuracyRating);
    }

    private static ExhibitionResultCue BuildQuarterEndedCue(
        ExhibitionCommit commit,
        TeamDefinition home,
        TeamDefinition away)
    {
        QuarterEndCardData? quarterEnd = ProjectQuarterEndCard(commit.Before, commit.After, home, away);
        double duration = quarterEnd is not null ? QuarterEndCardDefaultDurationSeconds : 1.9;
        double hold = quarterEnd is not null ? QuarterEndBreakHoldSeconds : 0.0;
        return new ExhibitionResultCue(
            commit.After.MatchId.Value,
            commit.After.PlayNumber,
            false,
            ResultCueCategory.QuarterEnded,
            string.Create(CultureInfo.InvariantCulture, $"END OF Q{commit.Before.GameClock.Quarter}"),
            string.Create(CultureInfo.InvariantCulture,
                $"{away.Abbreviation} {commit.After.Score.AwayScore} - {home.Abbreviation} {commit.After.Score.HomeScore}"),
            Gold,
            DurationSeconds: duration,
            HoldSeconds: hold,
            QuarterEnd: quarterEnd);
    }

    public static string FormatMatchStatsStrip(
        ExhibitionSnapshot snapshot,
        ExhibitionBoxScore boxScore,
        DriveSummary? activeDrive,
        TeamDefinition home,
        TeamDefinition away,
        bool showDeveloperReadouts = true)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(boxScore);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(away);

        if (!showDeveloperReadouts)
        {
            return string.Empty;
        }

        string driveText = FormatDriveChip(snapshot, activeDrive, home, away, showDeveloperReadouts: true);
        TeamSide offSide = snapshot.Possession;
        TeamDefinition offDef = offSide == TeamSide.Home ? home : away;
        TeamGameStats offStats = offSide == TeamSide.Home ? boxScore.Home : boxScore.Away;
        PlayerGameStats? qb = LeadPasser(boxScore, offSide);

        string qbText = qb is not null && (qb.PassAttempts > 0 || qb.SacksTaken > 0)
            ? string.Create(CultureInfo.InvariantCulture,
                $"QB {qb.PassCompletions}/{qb.PassAttempts} {qb.PassingYards:0}y{(qb.InterceptionsThrown > 0 ? $" {qb.InterceptionsThrown}INT" : "")}{(qb.SacksTaken > 0 ? $" {qb.SacksTaken}SK" : "")}")
            : string.Create(CultureInfo.InvariantCulture,
                $"{offDef.Abbreviation} {offStats.TotalYards:0}y · {offStats.FirstDowns} FD · {offStats.Turnovers} TO");

        string teamLine = string.Create(CultureInfo.InvariantCulture,
            $"{away.Abbreviation} {boxScore.Away.TotalYards:0}y ({boxScore.Away.FirstDowns}FD/{boxScore.Away.Turnovers}TO) · {home.Abbreviation} {boxScore.Home.TotalYards:0}y ({boxScore.Home.FirstDowns}FD/{boxScore.Home.Turnovers}TO)");

        return $"{driveText}\n{teamLine}  |  {qbText}";
    }

    public static string FormatCallerStatsSummary(
        ExhibitionSnapshot snapshot,
        TeamSide callingTeam,
        bool isOffense,
        ExhibitionBoxScore boxScore,
        DriveSummary? activeDrive,
        TeamDefinition home,
        TeamDefinition away)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(boxScore);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(away);

        TeamGameStats teamStats = callingTeam == TeamSide.Home ? boxScore.Home : boxScore.Away;
        TeamSide offSide = snapshot.Possession;
        TeamGameStats offStats = offSide == TeamSide.Home ? boxScore.Home : boxScore.Away;
        TeamDefinition offDef = offSide == TeamSide.Home ? home : away;
        PlayerGameStats? offQb = LeadPasser(boxScore, offSide);
        int offSacksTaken = boxScore.Players.Where(p => p.Team == offSide).Sum(static p => p.SacksTaken);

        string driveChip = FormatDriveChip(snapshot, activeDrive, home, away, showDeveloperReadouts: true);
        string qbPart = offQb is not null
            ? string.Create(CultureInfo.InvariantCulture,
                $"QB {offQb.PassCompletions}/{offQb.PassAttempts} {offQb.PassingYards:0}y {offQb.PassingTouchdowns}TD {offQb.InterceptionsThrown}INT")
            : "QB 0/0 0y";
        string sideDetail = isOffense
            ? string.Create(CultureInfo.InvariantCulture,
                $"{qbPart} · RUSH {offStats.RushAttempts} att {offStats.RushingYards:0}y · SACKS {offSacksTaken} · 1ST {offStats.FirstDowns} · TO {offStats.Turnovers}")
            : string.Create(CultureInfo.InvariantCulture,
                $"DEF SACKS {teamStats.Sacks} · OPP {offDef.Abbreviation} {offStats.TotalYards:0}y ({offStats.NetPassingYards:0}p/{offStats.RushingYards:0}r) · 1ST {offStats.FirstDowns} · TO {offStats.Turnovers}");
        return $"{driveChip}  |  {sideDetail}";
    }

    /// <summary>The team's busiest passer: box-score lines are keyed by roster identity, not by the QB slot.</summary>
    private static PlayerGameStats? LeadPasser(ExhibitionBoxScore boxScore, TeamSide team)
    {
        PlayerGameStats? best = null;
        foreach (PlayerGameStats player in boxScore.Players)
        {
            if (player.Team == team && (player.PassAttempts > 0 || player.SacksTaken > 0) &&
                (best is null || player.PassAttempts > best.PassAttempts))
            {
                best = player;
            }
        }

        return best;
    }

    public static string FormatDriveSummary(DriveSummary drive)
    {
        ArgumentNullException.ThrowIfNull(drive);
        string playsWord = drive.Plays == 1 ? "play" : "plays";
        return string.Create(CultureInfo.InvariantCulture,
            $"{drive.Plays} {playsWord}, {FormatWholeYards(drive.Yards)} yds, {FormatClockTicks(drive.TimeOfPossessionTicks)}");
    }

    internal static string FormatDriveChip(
        ExhibitionSnapshot snapshot,
        DriveSummary? activeDrive,
        TeamDefinition home,
        TeamDefinition away,
        bool showDeveloperReadouts = true)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(away);

        if (!showDeveloperReadouts)
        {
            return string.Empty;
        }

        if (activeDrive is { Plays: > 0 } drive)
        {
            TeamDefinition dTeam = drive.Team == TeamSide.Home ? home : away;
            return string.Create(CultureInfo.InvariantCulture,
                $"DRIVE #{drive.DriveNumber} ({dTeam.Abbreviation}): {FormatDriveSummary(drive)}");
        }

        TeamDefinition possTeam = snapshot.Possession == TeamSide.Home ? home : away;
        return snapshot.DownDistance.IsKickoff
            ? "KICKOFF SETUP"
            : string.Create(CultureInfo.InvariantCulture,
                $"DRIVE ({possTeam.Abbreviation}): 0 plays · {SituationDisplayFormatter.FormatDownDistance(snapshot)}");
    }

    private static DriveSummary? FindScoringDrive(ExhibitionBoxScore boxScore, TeamSide scorer, int driveNumber)
    {
        for (int i = boxScore.Drives.Length - 1; i >= 0; i--)
        {
            DriveSummary candidate = boxScore.Drives[i];
            if (candidate.Team == scorer && candidate.DriveNumber == driveNumber && candidate.Plays > 0)
            {
                return candidate;
            }
        }

        for (int i = boxScore.Drives.Length - 1; i >= 0; i--)
        {
            DriveSummary candidate = boxScore.Drives[i];
            if (candidate.Team == scorer && candidate.Points > 0 && candidate.Plays > 0)
            {
                return candidate;
            }
        }

        return null;
    }

    private static ExhibitionResultCue BuildKickCue(
        int matchId,
        int playNumber,
        KickOutcomeSnapshot kick,
        PlayRuling ruling,
        TeamDefinition home,
        TeamDefinition away,
        string nextSituation)
    {
        TeamDefinition nextTeam = ruling.NextPossessionTeam == TeamSide.Home ? home : away;
        string title = FormatKickResult(kick);
        string detail = kick.ResultKind == KickResultKind.Returned
            ? string.Create(CultureInfo.InvariantCulture,
                $"{nextTeam.Abbreviation} · {kick.ReturnYards:0} yd return · {nextSituation}")
            : string.Create(CultureInfo.InvariantCulture, $"{nextTeam.Abbreviation} ball · {nextSituation}");
        ResultCueCategory category = kick.ResultKind == KickResultKind.Blocked
            ? ResultCueCategory.KickBlocked
            : ResultCueCategory.KickPlay;
        return new ExhibitionResultCue(matchId, playNumber, true, category,
            title, detail, new Color(nextTeam.PrimaryColorHex), DurationSeconds: 2.1, HoldSeconds: 0.9);
    }

    private static string FormatKickResult(KickOutcomeSnapshot kick) => kick.ResultKind switch
    {
        KickResultKind.Good => "KICK GOOD",
        KickResultKind.MissedWideLeft => "WIDE LEFT",
        KickResultKind.MissedWideRight => "WIDE RIGHT",
        KickResultKind.Short => "SHORT",
        KickResultKind.Blocked => kick.Kind == KickKind.Punt ? "PUNT BLOCKED!" : "KICK BLOCKED!",
        KickResultKind.Returned => string.Create(CultureInfo.InvariantCulture,
            $"RETURNED TO THE {DisplayYard(kick.FinalSpotXMeters)}"),
        KickResultKind.FairCatch => "FAIR CATCH",
        KickResultKind.OutOfBounds => "KICK OUT OF BOUNDS",
        KickResultKind.ShortOfLandingZone => "SHORT OF LANDING ZONE",
        KickResultKind.OnsideRecoveredKicking => "ONSIDE RECOVERED!",
        KickResultKind.OnsideRecoveredReceiving => "ONSIDE RECOVERED",
        KickResultKind.Touchback20 or KickResultKind.Touchback35 => "TOUCHBACK",
        _ => kick.Kind == KickKind.Punt ? "PUNT DOWNED" : "KICK DOWNED"
    };

    internal static string FormatPenaltyName(PenaltyKind kind) => kind switch
    {
        PenaltyKind.FalseStart => "FALSE START",
        PenaltyKind.Offside => "OFFSIDE",
        PenaltyKind.DelayOfGame => "DELAY OF GAME",
        PenaltyKind.IllegalFormation => "ILLEGAL FORMATION",
        PenaltyKind.OffensiveHolding => "HOLDING",
        PenaltyKind.DefensiveHolding => "DEFENSIVE HOLDING",
        PenaltyKind.IllegalContact => "ILLEGAL CONTACT",
        PenaltyKind.DefensivePassInterference => "PASS INTERFERENCE",
        PenaltyKind.IllegalForwardPass => "ILLEGAL FORWARD PASS",
        PenaltyKind.IneligibleReceiverDownfield => "INELIGIBLE DOWNFIELD",
        PenaltyKind.IntentionalGrounding => "INTENTIONAL GROUNDING",
        PenaltyKind.KickoffOutOfBounds => "KICKOFF OOB",
        PenaltyKind.KickoffShortOfLandingZone => "SHORT KICKOFF",
        _ => kind.ToString().ToUpperInvariant()
    };

    private static string FormatSignedYards(float yards)
    {
        int rounded = (int)MathF.Round(yards);
        return rounded switch
        {
            > 0 => string.Create(CultureInfo.InvariantCulture, $"+{rounded} yds"),
            < 0 => string.Create(CultureInfo.InvariantCulture, $"{rounded} yds"),
            _ => "0 yds"
        };
    }

    internal static string FormatWholeYards(float yards) =>
        MathF.Round(yards, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);

    internal static string FormatClockTicks(long ticks)
    {
        long seconds = Math.Max(0L, ticks) / ExhibitionMatch.TickRateHz;
        return string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");
    }

    private static string DisplayYard(float worldX) =>
        Math.Round(50 - Math.Abs(worldX) / FootballUnits.MetersPerYard).ToString(CultureInfo.InvariantCulture);

    private static bool HasEvent(ImmutableArray<SimulationEvent> events, SimulationEventKind kind)
    {
        for (int i = 0; i < events.Length; i++)
        {
            if (events[i].Kind == kind)
            {
                return true;
            }
        }

        return false;
    }

    private static ExhibitionEvent? FindGameEvent(ImmutableArray<ExhibitionEvent> events, ExhibitionEventKind kind)
    {
        for (int i = 0; i < events.Length; i++)
        {
            if (events[i].Kind == kind)
            {
                return events[i];
            }
        }

        return null;
    }
}
