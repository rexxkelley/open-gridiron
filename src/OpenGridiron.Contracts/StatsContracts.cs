// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace OpenGridiron.Contracts;

/// <summary>Official credited statistics for one roster identity, with field distances in yards.</summary>
public sealed record PlayerGameStats(
    TeamSide Team, PlayerId Player, int PassAttempts = 0, int PassCompletions = 0, float PassingYards = 0,
    int PassingTouchdowns = 0, int InterceptionsThrown = 0, int SacksTaken = 0, float SackYardsLost = 0,
    int RushAttempts = 0, float RushingYards = 0, int RushingTouchdowns = 0,
    int Targets = 0, int Receptions = 0, float ReceivingYards = 0, int ReceivingTouchdowns = 0,
    int Tackles = 0, int TacklesForLoss = 0, float Sacks = 0, int PassDeflections = 0, int Interceptions = 0,
    int ForcedFumbles = 0, int Fumbles = 0, int FumblesLost = 0, int FumbleRecoveries = 0,
    int FieldGoalAttempts = 0, int FieldGoalsMade = 0, float LongestFieldGoalYards = 0,
    int ExtraPointAttempts = 0, int ExtraPointsMade = 0, int Punts = 0, float PuntYards = 0,
    int PuntsInsideTwenty = 0, int Kickoffs = 0, int KickoffTouchbacks = 0, int KickoffReturns = 0,
    float KickoffReturnYards = 0, int PuntReturns = 0, float PuntReturnYards = 0, int ReturnTouchdowns = 0,
    int Penalties = 0, float PenaltyYards = 0);

public sealed record TeamGameStats(
    TeamSide Team, int FirstDowns = 0, int ThirdDownAttempts = 0, int ThirdDownConversions = 0,
    int FourthDownAttempts = 0, int FourthDownConversions = 0, float TotalYards = 0,
    float NetPassingYards = 0, float RushingYards = 0, int Turnovers = 0, int Penalties = 0,
    float PenaltyYards = 0, long TimeOfPossessionTicks = 0, int Plays = 0, int PassAttempts = 0,
    int PassCompletions = 0, int RushAttempts = 0, int InterceptionsThrown = 0, int FumblesLost = 0,
    int Sacks = 0, int FieldGoalAttempts = 0, int FieldGoalsMade = 0, int ExtraPointAttempts = 0,
    int ExtraPointsMade = 0, int Punts = 0, float PuntYards = 0, float ReturnYards = 0);

public sealed record ScoringPlaySummary(
    int PlayNumber, int Quarter, int RemainingTicks, TeamSide Team, ScoringKind Kind,
    int Points, int HomeScore, int AwayScore, string Description);

public sealed record DriveSummary(
    int DriveNumber, TeamSide Team, int StartQuarter, int StartRemainingTicks, float StartYardLine,
    int Plays, float Yards, long TimeOfPossessionTicks, PlayOutcomeKind Result, int Points);

public sealed record ExhibitionBoxScore(
    MatchId MatchId, ScoreState Score, TeamGameStats Home, TeamGameStats Away,
    ImmutableArray<PlayerGameStats> Players, ImmutableArray<ScoringPlaySummary> ScoringPlays,
    ImmutableArray<DriveSummary> Drives);
