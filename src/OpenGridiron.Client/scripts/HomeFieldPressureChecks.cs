// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Immutable;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Client;

/// <summary>
/// Headless client verification for OGR-FILM-24: the presentation cue appears for a pressured road
/// possession, shows the committed silent-count cost, and disappears for a home possession or a calm
/// road possession. It runs with no audio bus, proving the cue and its state are audio-independent.
/// Wired into <c>--exhibition-check</c>.
/// </summary>
internal static class HomeFieldPressureChecks
{
    public static void Run(Node3D host)
    {
        ArgumentNullException.ThrowIfNull(host);

        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        TeamDefinition home = catalog.Teams[1];
        TeamDefinition away = catalog.Teams[0];
        var config = new ExhibitionConfig(
            home.Id,
            away.Id,
            ControlMode.Ai,
            ControlMode.Ai,
            RulesetCatalog.Pro2025,
            Seed: 24,
            QuarterLengthSeconds: 180,
            OvertimeEnabled: false);

        ExhibitionSnapshot roadPressure = Snapshot(config, TeamSide.Away, quarter: 4, down: 3,
            yardsToGain: 8f, homeScore: 17, awayScore: 20);
        ExhibitionSnapshot homePressure = roadPressure with { Possession = TeamSide.Home };
        ExhibitionSnapshot neutralPressure = Snapshot(config with { NeutralSite = true }, TeamSide.Away,
            quarter: 4, down: 3, yardsToGain: 8f, homeScore: 17, awayScore: 20);
        ExhibitionSnapshot roadCalm = Snapshot(config, TeamSide.Away, quarter: 1, down: 1,
            yardsToGain: 10f, homeScore: 0, awayScore: 0);

        var hud = new ExhibitionHud();
        host.AddChild(hud);
        try
        {
            hud.UpdateScoreboard(roadPressure, home, away);
            Require(hud.IsHomeFieldPressureCueVisible,
                "A pressured road pre-snap must show the home-field pressure cue.");
            Require(hud.HomeFieldPressureCueText.Contains("ROAD CROWD", StringComparison.Ordinal) &&
                hud.HomeFieldPressureCueText.Contains("SILENT COUNT", StringComparison.Ordinal) &&
                hud.HomeFieldPressureCueText.Contains("−0.4s", StringComparison.Ordinal),
                $"Unexpected pressure cue text: '{hud.HomeFieldPressureCueText}'.");
            string pressuredText = hud.HomeFieldPressureCueText;

            hud.UpdateScoreboard(homePressure, home, away);
            Require(!hud.IsHomeFieldPressureCueVisible && hud.HomeFieldPressureCueText.Length == 0,
                "A home possession must not show the road crowd cue.");

            hud.UpdateScoreboard(neutralPressure, home, away);
            Require(!hud.IsHomeFieldPressureCueVisible && hud.HomeFieldPressureCueText.Length == 0,
                "A neutral-site possession must not show the home-field pressure cue.");

            hud.UpdateScoreboard(roadCalm, home, away);
            Require(!hud.IsHomeFieldPressureCueVisible && hud.HomeFieldPressureCueText.Length == 0,
                "A calm road possession must not show the home-field pressure cue.");

            foreach (ExhibitionSnapshot excluded in new[]
            {
                roadPressure with { DownDistance = roadPressure.DownDistance with { IsKickoff = true } },
                roadPressure with { DownDistance = roadPressure.DownDistance with { IsTryAttempt = true } },
                roadPressure with { Phase = ExhibitionPhase.LivePlay }
            })
            {
                hud.UpdateScoreboard(excluded, home, away);
                Require(!hud.IsHomeFieldPressureCueVisible,
                    "The road crowd cue must hide on kickoffs, tries, and at the snap.");
            }

            hud.UpdateScoreboard(roadPressure, home, away);
            Require(hud.IsHomeFieldPressureCueVisible && hud.HomeFieldPressureCueText == pressuredText,
                "Returning to pressure must restore the same deterministic cue text.");
        }
        finally
        {
            host.RemoveChild(hud);
            hud.QueueFree();
        }

        GD.Print("OPENGRIDIRON_HOME_FIELD_PRESSURE_CHECK_OK road=True home=False neutral=False calm=False " +
            "cadence=0.4s audio=off");
    }

    private static ExhibitionSnapshot Snapshot(
        ExhibitionConfig config,
        TeamSide possession,
        int quarter,
        int down,
        float yardsToGain,
        int homeScore,
        int awayScore)
    {
        int quarterLengthTicks = config.Ruleset.QuarterLengthSeconds * ExhibitionMatch.TickRateHz;
        var clock = new GameClockState(
            quarter, IsOvertime: false, OvertimePeriod: 0, RemainingTicks: 180 * ExhibitionMatch.TickRateHz,
            Running: true, TwoMinuteWarningTriggered: true, QuarterLengthTicks: quarterLengthTicks);
        var playClock = new PlayClockState(25 * ExhibitionMatch.TickRateHz, Running: true, ResetSeconds: 25);
        float lineToGain = MathF.Min(100f, 35f + yardsToGain);
        var downState = new DownDistanceState(
            down, yardsToGain, LineOfScrimmageYardsFromOwnGoal: 35f, LineToGainYardsFromOwnGoal: lineToGain,
            IsGoalToGo: false, AttackSign: 1, IsTryAttempt: false, IsKickoff: false);
        var score = new ScoreState(
            homeScore, awayScore, [0, 0, 0, 0], [0, 0, 0, 0], HomeTimeouts: 3, AwayTimeouts: 3);

        return new ExhibitionSnapshot(
            new MatchId(24),
            new SimulationTick(240),
            ExhibitionPhase.PreSnap,
            config,
            possession,
            KickingTeam: null,
            score,
            clock,
            playClock,
            downState,
            ActivePlaySnapshot: null,
            SelectedOffensePlayId: "shotgun-slants",
            SelectedDefensePlayId: "cover2",
            PendingPenalties: ImmutableArray<PenaltyFlag>.Empty,
            LastRuling: null,
            PlayNumber: 8,
            DriveNumber: 2,
            Winner: null,
            IsTie: false,
            StateHash: "home-field-pressure-check");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
