// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>Presentation phase of one practice session.</summary>
internal enum PlayPhase
{
    PreSnap,
    Live,
    Result,
    Summary
}

/// <summary>
/// Committed result of one repetition. Every field is read from the authority's final snapshot or its ordered
/// events; the client never recomputes a catch, tackle, score or possession.
/// </summary>
internal sealed record PlayRepResult(
    int PlayNumber, PlayOptions Options, DecisionTrace Decision, PlayerId? Target, string Chip,
    IReadOnlyList<string> Chips, int Ticks, bool Ended, SimulationEventKind? DecisiveKind,
    IReadOnlyList<SimulationEventKind> Facts)
{
    public string OffenseId => Options.Offense.Id;
    public string DefenseId => Options.Defense.Id;

    /// <summary>
    /// Committed yards from the practice line of scrimmage (x = 0 m for every practice snap). An
    /// incomplete or out-of-bounds pass without a catch has no committed yardage. The authority's final
    /// ball position is the only source; the client never recomputes a spot.
    /// </summary>
    public float YardsGained { get; init; }

    /// <summary>True when the final offensive possession is at or beyond the reference goal line.</summary>
    public bool IsTouchdownOrEndZone { get; init; }

    /// <summary>Signed one-decimal yardage for the result HUD.</summary>
    public string FormattedYards => string.Create(CultureInfo.InvariantCulture,
        $"{YardsGained:+0.0;-0.0;0.0} YDS");

    public static PlayRepResult From(int playNumber, PlayOptions options, MatchSnapshot final,
        IReadOnlyList<SimulationEvent> events, int ticks, bool ended)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(final);
        ArgumentNullException.ThrowIfNull(events);

        var facts = new List<SimulationEventKind>();
        foreach (SimulationEvent fact in events)
        {
            if (IsOutcomeFact(fact.Kind) && !facts.Contains(fact.Kind))
            {
                facts.Add(fact.Kind);
            }
        }

        bool released = Has(events, SimulationEventKind.PassReleased);
        bool caught = Has(events, SimulationEventKind.CatchCompleted);
        bool intercepted = Has(events, SimulationEventKind.Interception);
        bool defended = Has(events, SimulationEventKind.PassDefended);
        bool failed = Has(events, SimulationEventKind.CatchFailed);
        bool grounded = Has(events, SimulationEventKind.BallGrounded);
        bool outOfBounds = Has(events, SimulationEventKind.BallOut);
        bool forced = Has(events, SimulationEventKind.FumbleForced);
        bool recovered = Has(events, SimulationEventKind.BallRecovered);
        bool downed = Has(events, SimulationEventKind.CarrierDowned);
        bool broken = Has(events, SimulationEventKind.TackleBroken);
        bool missed = Has(events, SimulationEventKind.TackleMissed);
        bool attempted = Has(events, SimulationEventKind.TackleAttempted);
        bool sacked = Has(events, SimulationEventKind.QuarterbackSacked);
        DecisionTrace decision = final.Intelligence?.BallDecision ?? DecisionTrace.None;
        PlayerId? target = final.Passing?.Diagnostics.Target;
        bool runDecision = decision is DecisionTrace.Carry or DecisionTrace.Handoff or DecisionTrace.Scramble;
        bool runConcept = options.Offense.Kind == PlayKind.Run || runDecision;
        bool passIncomplete = released && !caught && !intercepted &&
            (failed || defended || grounded || outOfBounds);
        bool turnoverRecovery = recovered && RecoveryByDefense(final, events, options);
        bool offensivePossession = final.Passing?.Ball is
            { Phase: BallPhase.Possessed or BallPhase.Preparing, Owner: { } offensiveOwner } &&
            offensiveOwner.Value <= options.Offense.Slots.Count;
        float committedBallX = final.Passing?.Ball.PositionMeters.X ?? 0f;
        float yardsGained = passIncomplete
            ? 0f
            : committedBallX / (float)FootballUnits.MetersPerYard;
        bool endZone = offensivePossession &&
            committedBallX >= FieldDimensions.Reference.GoalLineXMeters;

        SimulationEventKind? decisive;
        string chip;
        if (intercepted)
        {
            decisive = SimulationEventKind.Interception;
            chip = "INTERCEPTION";
        }
        else if (caught)
        {
            decisive = SimulationEventKind.CatchCompleted;
            chip = "CATCH";
        }
        else if (turnoverRecovery)
        {
            decisive = SimulationEventKind.BallRecovered;
            chip = "TURNOVER";
        }
        else if (forced && recovered)
        {
            decisive = SimulationEventKind.BallRecovered;
            chip = "FUMBLE RECOVERED";
        }
        else if (passIncomplete)
        {
            decisive = failed ? SimulationEventKind.CatchFailed :
                defended ? SimulationEventKind.PassDefended :
                grounded ? SimulationEventKind.BallGrounded : SimulationEventKind.BallOut;
            chip = "INCOMPLETE";
        }
        else if (outOfBounds)
        {
            decisive = SimulationEventKind.BallOut;
            chip = "OUT OF BOUNDS";
        }
        else if (sacked)
        {
            decisive = SimulationEventKind.QuarterbackSacked;
            chip = "SACK";
        }
        else if (downed && !released && options.Offense.Kind == PlayKind.Pass && !runDecision)
        {
            decisive = SimulationEventKind.CarrierDowned;
            chip = "SACK";
        }
        else if (downed)
        {
            decisive = SimulationEventKind.CarrierDowned;
            chip = runConcept ? "RUN ENDED" : "TACKLED";
        }
        else if (ended && broken)
        {
            decisive = SimulationEventKind.TackleBroken;
            chip = "BROKEN TACKLE";
        }
        else if (ended && (attempted || missed))
        {
            decisive = SimulationEventKind.TackleAttempted;
            chip = "PROTECTED";
        }
        else if (ended && final.Passing?.Ball is { Phase: BallPhase.Possessed or BallPhase.Preparing, Owner: { } owner } &&
            owner.Value <= options.Offense.Slots.Count)
        {
            decisive = SimulationEventKind.PracticeRepEnded;
            chip = "PROTECTED";
        }
        else if (ended)
        {
            decisive = SimulationEventKind.PracticeRepEnded;
            chip = "REP ENDED";
        }
        else
        {
            decisive = null;
            chip = "LIVE";
        }

        var chips = new List<string>();
        void AddChip(string label)
        {
            if (!chips.Contains(label))
            {
                chips.Add(label);
            }
        }

        if (released)
        {
            AddChip("RELEASE");
        }

        if (caught)
        {
            AddChip("CATCH");
        }

        if (intercepted)
        {
            AddChip("INTERCEPTION");
        }

        if (passIncomplete)
        {
            AddChip("INCOMPLETE");
        }

        if (forced)
        {
            AddChip("FUMBLE");
        }

        if (recovered)
        {
            AddChip(turnoverRecovery ? "TURNOVER" : "RECOVERED");
        }

        if (outOfBounds)
        {
            AddChip("OUT OF BOUNDS");
        }

        if (broken)
        {
            AddChip("BROKEN TACKLE");
        }

        if (missed)
        {
            AddChip("MISSED TACKLE");
        }

        if (downed)
        {
            AddChip(chip is "SACK" or "RUN ENDED" or "TACKLED" ? chip : "DOWN");
        }
        else if (ended && chip == "PROTECTED")
        {
            AddChip("PROTECTED");
        }

        if (ended)
        {
            AddChip("WHISTLE");
        }

        if (chips.Count == 0)
        {
            AddChip(chip);
        }

        return new PlayRepResult(playNumber, options, decision, target, chip, chips, Math.Max(0, ticks),
            ended, decisive, facts)
        {
            YardsGained = yardsGained,
            IsTouchdownOrEndZone = endZone
        };
    }

    private static bool Has(IReadOnlyList<SimulationEvent> events, SimulationEventKind kind) =>
        events.Any(fact => fact.Kind == kind);

    private static bool RecoveryByDefense(MatchSnapshot final, IReadOnlyList<SimulationEvent> events,
        PlayOptions options)
    {
        SimulationEvent? recovery = events.LastOrDefault(static fact =>
            fact.Kind == SimulationEventKind.BallRecovered);
        if (recovery is null)
        {
            return false;
        }

        PlayerSnapshot? player = final.Players.FirstOrDefault(candidate =>
            candidate.PlayerId == recovery.PlayerId);
        return player is not null && player.TeamId.Value == 2 &&
            recovery.PlayerId.Value > options.Offense.Slots.Count;
    }

    private static bool IsOutcomeFact(SimulationEventKind kind) => kind is
        SimulationEventKind.PassReleased or SimulationEventKind.CatchCompleted or
        SimulationEventKind.CatchFailed or SimulationEventKind.PassDefended or
        SimulationEventKind.Interception or SimulationEventKind.CarrierDowned or
        SimulationEventKind.FumbleForced or SimulationEventKind.BallRecovered or
        SimulationEventKind.BallOut or SimulationEventKind.BallGrounded or
        SimulationEventKind.TackleAttempted or SimulationEventKind.TackleMissed or
        SimulationEventKind.TackleBroken or SimulationEventKind.QuarterbackSacked or
        SimulationEventKind.PracticeRepEnded;
}

/// <summary>One frame of M5 presentation state; the authority is always the source of the underlying facts.</summary>
internal sealed record PlayFrameState(
    PlayPhase Phase,
    PlayOptions Options,
    PlaySession? Session,
    string FocusLabel,
    PlayerId? HumanThrowTarget,
    PlayRepResult? Result)
{
    public PlayerId? SelectedTarget { get; init; }

    /// <summary>Readable throw style for the charged pass or last committed throw.</summary>
    public string PassStyleLabel { get; init; } = "Touch";

    /// <summary>True while controller 2 owns the defensive selection.</summary>
    public bool ControllingDefense { get; init; }

    /// <summary>True while the ball carrier holds the protect-ball contact intent.</summary>
    public bool ProtectBallHeld { get; init; }

    /// <summary>Throw charge in [0, 1]; presentation-only and never read by the authority.</summary>
    public float ThrowChargeFraction { get; init; }

    /// <summary>True when the presentation is muted.</summary>
    public bool Muted { get; init; }
}

/// <summary>Pure HUD text composition from committed results and the practice selection.</summary>
internal static class PlayHudText
{
    public static string Panel(PlayFrameState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var sections = new List<string>();
        if (state.Phase == PlayPhase.PreSnap)
        {
            sections.Add(Selection(state));
        }
        else if (state.Phase == PlayPhase.Summary && state.Session is { } session)
        {
            sections.Add(Summary(session));
        }

        if (state.Result is { } result && state.Phase != PlayPhase.Live)
        {
            sections.Add(Result(result, state.Session));
        }

        return string.Join("\n\n", sections);
    }

    public static string Selection(PlayFrameState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        PlaySession? session = state.Session;
        int play = session is null ? 1 : session.PlayIndex + 1;
        int limit = session?.MaxPlays ?? 0;
        string bound = limit > 0 ? $"/{limit}" : string.Empty;
        var lines = new List<string>
        {
            FormattableString.Invariant(
                $"PRACTICE SELECTION  ·  rep {play}{bound}")
        };
        if (session is null)
        {
            lines.Add($"OFFENSE  > {state.Options.Offense.Id}");
            lines.Add($"DEFENSE  > {state.Options.Defense.Id}");
            return string.Join("\n", lines);
        }

        lines.Add($"OFFENSE ({session.OffensePool.Count})");
        for (int index = 0; index < session.OffensePool.Count; index++)
        {
            lines.Add($"  {(index == session.OffenseIndex ? ">" : " ")} {session.OffensePool[index]}");
        }

        lines.Add($"DEFENSE ({session.DefensePool.Count})");
        for (int index = 0; index < session.DefensePool.Count; index++)
        {
            lines.Add($"  {(index == session.DefenseIndex ? ">" : " ")} {session.DefensePool[index]}");
        }

        lines.Add("ENTER/A  Snap");
        return string.Join("\n", lines);
    }

    public static string Result(PlayRepResult result, PlaySession? session)
    {
        ArgumentNullException.ThrowIfNull(result);
        string target = result.Target is { } selected
            ? FormattableString.Invariant($"P{selected.Value}")
            : "-";
        string hint = session is { LimitReached: true }
            ? "R starts a new session"
            : "R next selected play (result stays until the next snap)";
        string kind = result.DecisiveKind is { } decisive
            ? FormattableString.Invariant($" ({decisive})")
            : string.Empty;
        return string.Join("\n",
            FormattableString.Invariant(
                $"RESULT  ·  {result.Chip}{kind}  ·  play {result.PlayNumber + 1}  ·  seed {result.Options.Seed}"),
            FormattableString.Invariant(
                $"{result.OffenseId} vs {result.DefenseId}  ·  QB {result.Decision} -> {target}  ·  {result.FormattedYards}  ·  {result.Ticks} ticks  ·  {(result.Ended ? "whistle" : "bound")}"),
            string.Join(" ", result.Chips.Select(static chip => $"[{chip}]")),
            hint);
    }

    public static string Summary(PlaySession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        int limit = session.MaxPlays;
        string bound = limit > 0 ? limit.ToString(CultureInfo.InvariantCulture) : "∞";
        return string.Join("\n",
            FormattableString.Invariant(
                $"SESSION SUMMARY  ·  {session.PlaysCompleted}/{bound} plays  ·  pass {session.PassPlays}  run {session.RunPlays}"),
            FormattableString.Invariant(
                $"catches {session.Catches}  interceptions {session.Interceptions}  downs {session.Downs}  incomplete {session.Incompletes}  out {session.OutOfBounds}  fumbles {session.Fumbles}  ticks {session.TotalTicks}"),
            "R starts a new session");
    }

    public static string Focus(PlayerId player, PlayOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string role = player.Value == PlayDrillQuarterbackId ? "QB" :
            player.Value > options.Offense.Slots.Count ? "Defender" : "Ball carrier";
        string ownership = !options.ScriptedQuarterback && player.Value > options.Offense.Slots.Count
            ? "controller 2" : player.Value == PlayDrillQuarterbackId ? "controller 1" : "camera only";
        return FormattableString.Invariant($"P{player.Value} {role} ({ownership})");
    }

    private const int PlayDrillQuarterbackId = 1;
}
