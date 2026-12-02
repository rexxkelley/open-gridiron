// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Immutable;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Strategy;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Client;

/// <summary>
/// Headless client verification for OGR-FILM-24 and GF-07: the crowd-noise decibel meter appears
/// on 3rd and 4th down for a pressured road possession, reflects the authoritative pressure heat
/// and silent-count cost, and stays hidden on early downs, for home possessions, on neutral sites,
/// and outside pre-snap. Runs with no audio bus, proving audio independence.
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
        ExhibitionSnapshot roadFourthDown = Snapshot(config, TeamSide.Away, quarter: 4, down: 4,
            yardsToGain: 3f, homeScore: 17, awayScore: 20);
        ExhibitionSnapshot roadHeatTwo = Snapshot(config, TeamSide.Away, quarter: 3, down: 3,
            yardsToGain: 3f, homeScore: 24, awayScore: 7);
        ExhibitionSnapshot roadEarlyFirst = Snapshot(config, TeamSide.Away, quarter: 4, down: 1,
            yardsToGain: 10f, homeScore: 17, awayScore: 20);
        ExhibitionSnapshot roadEarlySecond = Snapshot(config, TeamSide.Away, quarter: 4, down: 2,
            yardsToGain: 8f, homeScore: 17, awayScore: 20);
        ExhibitionSnapshot homePressure = roadPressure with { Possession = TeamSide.Home };
        ExhibitionSnapshot neutralPressure = Snapshot(config with { NeutralSite = true }, TeamSide.Away,
            quarter: 4, down: 3, yardsToGain: 8f, homeScore: 17, awayScore: 20);
        ExhibitionSnapshot roadCalm = Snapshot(config, TeamSide.Away, quarter: 1, down: 1,
            yardsToGain: 10f, homeScore: 0, awayScore: 0);

        // Monotonicity check across all heat tiers 0..MaxHeat.
        int previousDb = -1;
        int previousBars = -1;
        for (int heat = 0; heat <= HomeFieldPressureEvaluator.MaxHeat; heat++)
        {
            int db = HomeFieldPressureCue.DecibelsForHeat(heat);
            int bars = HomeFieldPressureCue.LitBarsForHeat(heat);
            Require(db > previousDb && bars > previousBars,
                $"GF-07: Decibel readout ({db}) and lit bars ({bars}) must increase strictly with heat ({heat}).");
            previousDb = db;
            previousBars = bars;
        }

        var hud = new ExhibitionHud();
        host.AddChild(hud);
        try
        {
            // 1. Heat 3 (Q4 3rd & 8 one-score): full meter, exact authoritative heat/cadence/dB.
            HomeFieldPressureAssessment heat3Auth = HomeFieldPressureEvaluator.Evaluate(roadPressure);
            hud.UpdateScoreboard(roadPressure, home, away);
            Require(hud.IsHomeFieldPressureCueVisible,
                "A pressured road pre-snap must show the home-field pressure cue.");
            Require(hud.HomeFieldPressureCueText.Contains("ROAD CROWD", StringComparison.Ordinal) &&
                hud.HomeFieldPressureCueText.Contains("SILENT COUNT", StringComparison.Ordinal) &&
                hud.HomeFieldPressureCueText.Contains("−0.4s", StringComparison.Ordinal) &&
                hud.HomeFieldPressureCueText.Contains("dB", StringComparison.Ordinal),
                $"Unexpected pressure cue text: '{hud.HomeFieldPressureCueText}'.");
            Require(hud.HomeFieldPressureHeat == heat3Auth.Heat &&
                hud.HomeFieldPressureCadenceTicks == heat3Auth.CadenceTicks &&
                hud.HomeFieldPressureDecibels == HomeFieldPressureCue.DecibelsForHeat(heat3Auth.Heat) &&
                hud.HomeFieldPressureLitBars == HomeFieldPressureCue.LitBarsForHeat(heat3Auth.Heat),
                $"GF-07: Meter must mirror authoritative Heat={heat3Auth.Heat}/Cadence={heat3Auth.CadenceTicks}, " +
                $"got Heat={hud.HomeFieldPressureHeat}/Cadence={hud.HomeFieldPressureCadenceTicks}/Bars={hud.HomeFieldPressureLitBars}.");
            string pressuredText = hud.HomeFieldPressureCueText;

            // Spatial non-overlap with the top-centre scorebug.
            Rect2 scorebugRect = hud.ScorebugRectForCheck;
            foreach ((string name, Rect2 rect) in hud.VisibleSurfacesForCheck())
            {
                if (name == "pressure-cue")
                {
                    Require(!rect.Intersects(scorebugRect),
                        $"GF-07: Crowd-noise meter {rect} must not intersect scorebug {scorebugRect}.");
                }
            }

            // 2. Heat 2 (Q3 3rd & 3 non-one-score): lower authoritative heat produces fewer lit bars and lower dB.
            HomeFieldPressureAssessment heat2Auth = HomeFieldPressureEvaluator.Evaluate(roadHeatTwo);
            Require(heat2Auth.Applies && heat2Auth.Heat == 2 && heat2Auth.PressureDown,
                $"Expected authoritative Heat=2 on Q3 3rd & 3 blowout, got Applies={heat2Auth.Applies}, Heat={heat2Auth.Heat}.");
            hud.UpdateScoreboard(roadHeatTwo, home, away);
            Require(hud.IsHomeFieldPressureCueVisible &&
                hud.HomeFieldPressureHeat == 2 &&
                hud.HomeFieldPressureCadenceTicks == heat2Auth.CadenceTicks &&
                hud.HomeFieldPressureDecibels < HomeFieldPressureCue.DecibelsForHeat(3) &&
                hud.HomeFieldPressureLitBars < HomeFieldPressureCue.LitBarsForHeat(3) &&
                hud.HomeFieldPressureCueText.Contains("−0.2s", StringComparison.Ordinal),
                $"GF-07: Heat 2 road 3rd down must scale meter down (heat={hud.HomeFieldPressureHeat}, dB={hud.HomeFieldPressureDecibels}, bars={hud.HomeFieldPressureLitBars}).");

            // 3. 4th down for away offense also shows the meter.
            hud.UpdateScoreboard(roadFourthDown, home, away);
            Require(hud.IsHomeFieldPressureCueVisible && hud.HomeFieldPressureHeat == 3,
                "GF-07: Pressured road 4th down must show the crowd-noise meter.");

            // 4. Hidden on early downs (1st and 2nd down), even in Q4 one-score road offense!
            foreach (ExhibitionSnapshot earlyDown in new[] { roadEarlyFirst, roadEarlySecond })
            {
                hud.UpdateScoreboard(earlyDown, home, away);
                Require(!hud.IsHomeFieldPressureCueVisible &&
                    hud.HomeFieldPressureCueText.Length == 0 &&
                    hud.HomeFieldPressureLitBars == 0 &&
                    hud.HomeFieldPressureDecibels == 0,
                    $"GF-07: Crowd-noise meter must stay hidden on early down {earlyDown.DownDistance.Down}.");
            }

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

            // 5. Exhaustive state matrix: every ExhibitionPhase, and every (TeamSide x Quarter/OT x Down x NeutralSite).
            foreach (ExhibitionPhase phase in Enum.GetValues<ExhibitionPhase>())
            {
                ExhibitionSnapshot phaseSnap = roadPressure with { Phase = phase };
                hud.UpdateScoreboard(phaseSnap, home, away);
                bool expectedVisible = phase == ExhibitionPhase.PreSnap;
                Require(hud.IsHomeFieldPressureCueVisible == expectedVisible,
                    $"GF-07: Phase {phase} expected pressure meter visible={expectedVisible}, got {hud.IsHomeFieldPressureCueVisible}.");
            }

            foreach (TeamSide side in Enum.GetValues<TeamSide>())
            {
                foreach (bool neutral in new[] { false, true })
                {
                    foreach ((int quarter, bool isOt) in new[] { (1, false), (2, false), (3, false), (4, false), (5, true) })
                    {
                        for (int down = 1; down <= 4; down++)
                        {
                            ExhibitionSnapshot snap = Snapshot(config with { NeutralSite = neutral }, side,
                                quarter, down, yardsToGain: 8f, homeScore: 17, awayScore: 20, isOvertime: isOt);
                            HomeFieldPressureAssessment auth = HomeFieldPressureEvaluator.Evaluate(snap);
                            bool expected = !neutral && side == TeamSide.Away && (isOt || quarter >= 3) && down >= 3;
                            Require(HomeFieldPressureCue.ShouldDisplay(snap, auth) == expected,
                                $"GF-07: ShouldDisplay mismatch for side={side}, neutral={neutral}, Q{quarter}/OT={isOt}, down={down}.");
                            hud.UpdateScoreboard(snap, home, away);
                            Require(hud.IsHomeFieldPressureCueVisible == expected,
                                $"GF-07: Meter visibility mismatch for side={side}, neutral={neutral}, Q{quarter}/OT={isOt}, down={down}.");
                            if (expected)
                            {
                                Require(hud.HomeFieldPressureHeat == auth.Heat &&
                                    hud.HomeFieldPressureCadenceTicks == auth.CadenceTicks &&
                                    hud.HomeFieldPressureLitBars == HomeFieldPressureCue.LitBarsForHeat(auth.Heat),
                                    $"GF-07: Meter values must match authoritative assessment for Q{quarter}/down={down}.");
                            }
                            else
                            {
                                Require(hud.HomeFieldPressureHeat == 0 && hud.HomeFieldPressureLitBars == 0,
                                    "GF-07: Hidden meter must reset Heat and LitBars to 0.");
                            }
                        }
                    }
                }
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
            "early_downs=False meter=True cadence=0.4s audio=off");
    }

    private static ExhibitionSnapshot Snapshot(
        ExhibitionConfig config,
        TeamSide possession,
        int quarter,
        int down,
        float yardsToGain,
        int homeScore,
        int awayScore,
        bool isOvertime = false)
    {
        int quarterLengthTicks = config.Ruleset.QuarterLengthSeconds * ExhibitionMatch.TickRateHz;
        var clock = new GameClockState(
            quarter, IsOvertime: isOvertime, OvertimePeriod: isOvertime ? 1 : 0,
            RemainingTicks: 180 * ExhibitionMatch.TickRateHz,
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
