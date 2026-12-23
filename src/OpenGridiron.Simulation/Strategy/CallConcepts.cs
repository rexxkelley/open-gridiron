// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;

namespace OpenGridiron.Simulation.Strategy;

/// <summary>What an offensive call is built to attack, read from its authored routes, carries and concept.</summary>
[Flags]
internal enum OffenseConcepts
{
    None = 0,
    QuickGame = 1 << 0,
    Deep = 1 << 1,
    /// <summary>Crossers, slants and bunch rubs that win against man coverage.</summary>
    ManBeater = 1 << 2,
    /// <summary>High-low and flood stretches that put a zone defender in conflict.</summary>
    ZoneBeater = 1 << 3,
    /// <summary>Posts, digs, seams and smash corners that attack a two-high shell.</summary>
    MiddleOfField = 1 << 4,
    /// <summary>Verticals and three-level floods that attack a single-high shell.</summary>
    SingleHighBeater = 1 << 5,
    Screen = 1 << 6,
    PlayAction = 1 << 7,
    RunPassOption = 1 << 8,
    InsideRun = 1 << 9,
    GapRun = 1 << 10,
    PerimeterRun = 1 << 11,
    Misdirection = 1 << 12,
    QuarterbackRun = 1 << 13
}

/// <summary>The film-room family of an offensive call, used to track what is working in a game.</summary>
internal enum OffenseFamily
{
    InsideRun,
    PerimeterRun,
    QuickPass,
    Dropback,
    DeepPass,
    PlayAction,
    /// <summary>Screens, run-pass options and misdirection: the plays that punish an over-aggressive defense.</summary>
    Constraint
}

/// <summary>The film-room family of a defensive call: what a coordinator tracks as holding up or being beaten.</summary>
internal enum CoverageFamily
{
    Prevent,
    HeavyBox,
    /// <summary>Five or more rushers, or no deep safety.</summary>
    Pressure,
    SimPressure,
    Man,
    TwoHighZone,
    SingleHighZone
}

/// <summary>Safety structure of a defensive call.</summary>
internal enum ShellLook { Zero, SingleHigh, TwoHigh, Prevent }

/// <summary>The coverage and pressure a defensive call shows once the ball is snapped.</summary>
internal readonly record struct CoverageLook(ShellLook Shell, bool Man, bool Blitz, bool SimPressure, bool HeavyBox);

/// <summary>Expected share of each coverage trait from the offense's point of view. Each value is in 0..1.</summary>
internal readonly record struct CoverageExpectation(
    float Man, float TwoHigh, float Zero, float Blitz, float SimPressure, float HeavyBox, float Prevent);

/// <summary>Expected offensive tendencies from the defense's point of view. Each value is in 0..1.</summary>
internal readonly record struct OffenseExpectation(
    float Pass, float Deep, float Quick, float PlayAction, float Perimeter, float Constraint,
    float RunSuccess, float PassSuccess, float DeepSuccess, float Confidence);

/// <summary>
/// Football concept knowledge for the situational coach: which calls beat which looks. Classification reads only
/// the authored play definition. The effectiveness tables are original OpenGridiron coaching heuristics drawn from
/// standard coverage theory, kept to the rules the simulation reproduces in measured play: shots and play-action
/// against a single-high shell, the quick game under two-high, screens and options against pressure, runs against
/// man and zero coverage, and tight man against the pass.
/// </summary>
internal static class CallConcepts
{
    private const float ShortDepth = 8f;
    private const float VerticalDepth = 15f;

    internal static (OffenseConcepts Concepts, OffenseFamily Family) ClassifyOffense(PlayDefinition play)
    {
        ArgumentNullException.ThrowIfNull(play);
        if (play.Kind == PlayKind.Run)
        {
            return ClassifyRun(play);
        }

        OffenseConcepts concepts = play.Concept is PlayConcept.PlayAction or PlayConcept.Bootleg
            ? OffenseConcepts.PlayAction
            : OffenseConcepts.None;
        List<RouteView> routes = Routes(play);
        if (routes.Count == 0)
        {
            return (concepts, OffenseFamily.Dropback);
        }

        float maxDepth = routes.Max(static route => route.Depth);
        float averageDepth = routes.Average(static route => route.Depth);
        bool deep = maxDepth >= 18f || averageDepth >= 14f;
        if (deep)
        {
            concepts |= OffenseConcepts.Deep;
        }
        else if (averageDepth <= 10.5f)
        {
            concepts |= OffenseConcepts.QuickGame;
        }

        bool checkRelease = play.Assignments.Any(static assignment => assignment.Kind == AssignmentKind.CheckRelease);
        if (!checkRelease &&
            routes.Any(static route => route.AlignX <= -1f && route.Route == RouteKind.Flat && route.Depth <= 3f) &&
            routes.Count(static route => route.Route == RouteKind.Streak) >= 2)
        {
            concepts |= OffenseConcepts.Screen;
        }

        // Crossers and slants run away from a man defender; bunch and stack releases rub the defender off.
        if (routes.Count(static route => route.Route is RouteKind.Slant or RouteKind.Drag or RouteKind.Dig) >= 2 ||
            HasBunch(routes))
        {
            concepts |= OffenseConcepts.ManBeater;
        }

        if (HasHighLow(routes))
        {
            concepts |= OffenseConcepts.ZoneBeater;
        }

        if (routes.Any(static route =>
                (route.Route == RouteKind.Dig && route.Depth is >= 10f and <= 20f) ||
                (route.Route == RouteKind.Post && route.Depth >= 12f) ||
                (route.Route == RouteKind.Streak && route.Depth >= VerticalDepth && MathF.Abs(route.AlignY) <= 9f)) ||
            HasSmash(routes))
        {
            concepts |= OffenseConcepts.MiddleOfField;
        }

        int verticals = routes.Count(static route =>
            route.Route is RouteKind.Streak or RouteKind.Post or RouteKind.Corner && route.Depth >= VerticalDepth);
        // Outside go and corner routes stretch a lone deep safety; an outside post attacks the open middle instead.
        int outsideVerticals = routes.Count(static route =>
            route.Route is RouteKind.Streak or RouteKind.Corner && route.Depth >= VerticalDepth &&
            MathF.Abs(route.AlignY) >= 12f);
        if (verticals >= 3 || outsideVerticals >= 2 || HasThreeLevels(routes))
        {
            concepts |= OffenseConcepts.SingleHighBeater;
        }

        OffenseFamily family = (concepts & OffenseConcepts.Screen) != 0 ? OffenseFamily.Constraint
            : (concepts & OffenseConcepts.PlayAction) != 0 ? OffenseFamily.PlayAction
            : deep ? OffenseFamily.DeepPass
            : (concepts & OffenseConcepts.QuickGame) != 0 ? OffenseFamily.QuickPass
            : OffenseFamily.Dropback;
        return (concepts, family);
    }

    internal static CoverageLook ClassifyDefense(PlayDefinition play)
    {
        ArgumentNullException.ThrowIfNull(play);
        int rushers = 0;
        int man = 0;
        int deep = 0;
        int linemenDropping = 0;
        int secondaryRushing = 0;
        float maxZoneDepth = 0f;
        foreach (PlayAssignment assignment in play.Assignments)
        {
            PositionRole role = play.Slots.FirstOrDefault(slot => slot.Slot == assignment.Slot)?.Role ?? PositionRole.Linebacker;
            bool lineman = role is PositionRole.End or PositionRole.DefensiveTackle;
            switch (assignment.Kind)
            {
                case AssignmentKind.Rush:
                    rushers++;
                    if (role is PositionRole.Cornerback or PositionRole.Safety)
                    {
                        secondaryRushing++;
                    }

                    break;
                case AssignmentKind.ManCover:
                    man++;
                    break;
                case AssignmentKind.ZoneCover:
                    maxZoneDepth = MathF.Max(maxZoneDepth, assignment.DepthMeters);
                    if (assignment.DepthMeters >= 15f)
                    {
                        deep++;
                    }

                    break;
            }

            if (lineman && assignment.Kind != AssignmentKind.Rush)
            {
                linemenDropping++;
            }
        }

        int front = play.Slots.Count(static slot =>
            slot.Role is PositionRole.End or PositionRole.DefensiveTackle or PositionRole.Linebacker);
        bool prevent = rushers <= 3 || (deep >= 4 && maxZoneDepth >= 19f) ||
            play.Id.Contains("prevent", StringComparison.OrdinalIgnoreCase);
        ShellLook shell = prevent ? ShellLook.Prevent
            : deep == 0 ? ShellLook.Zero
            : deep is 2 or >= 4 ? ShellLook.TwoHigh
            : ShellLook.SingleHigh;
        bool heavy = front >= 8 ||
            play.Id.Contains("goal-line", StringComparison.OrdinalIgnoreCase) ||
            play.Id.Contains("bear", StringComparison.OrdinalIgnoreCase);
        return new CoverageLook(
            shell,
            Man: play.Shell == CoverageShell.Man || man >= 4,
            Blitz: rushers >= 5,
            SimPressure: rushers == 4 && (linemenDropping > 0 || secondaryRushing > 0),
            HeavyBox: heavy);
    }

    /// <summary>
    /// How well an offensive call fits the coverage the offense expects, as a multiplier in 0.55..1.8.
    /// <paramref name="runEstablished"/> is 0..1, with 0.5 neutral: play-action is more credible after the run
    /// game has been called and has worked.
    /// </summary>
    /// <remarks>
    /// Only coverage rules that the simulation reproduces are encoded here (see the M6 AI difficulty notes for
    /// the measured interactions). Man beaters against man and the middle of the field against two-high are
    /// classified but carry no prior, because the current engine does not reward them; the in-game film layer
    /// still finds them if they work in a given game.
    /// </remarks>
    internal static float OffenseFit(OffenseConcepts concepts, in CoverageExpectation e, float runEstablished)
    {
        float singleHigh = Math.Clamp(1f - e.TwoHigh - e.Zero - e.Prevent, 0f, 1f);
        float log = 0f;
        if (Has(concepts, OffenseConcepts.ZoneBeater))
        {
            // High-lows put a zone defender in conflict; man defenders simply carry their receivers.
            log += 0.6f * (0.5f - e.Man);
        }

        if (Has(concepts, OffenseConcepts.SingleHighBeater))
        {
            log += 0.8f * (singleHigh - 0.45f) - 0.4f * (e.Man - 0.35f);
        }

        if (Has(concepts, OffenseConcepts.QuickGame))
        {
            // Two deep safeties concede the underneath throws.
            log += 0.6f * (e.TwoHigh - 0.45f);
        }

        if (Has(concepts, OffenseConcepts.Screen))
        {
            log += 0.9f * (e.Blitz - 0.25f) + 0.6f * e.Prevent;
        }

        if (Has(concepts, OffenseConcepts.Deep))
        {
            // Two deep safeties cap the shot; pressure leaves the deep third unsupported.
            log += -0.6f * (e.TwoHigh - 0.45f) + 0.4f * (e.Blitz - 0.25f) - 1.2f * e.Prevent;
        }

        if (Has(concepts, OffenseConcepts.PlayAction))
        {
            log += 0.8f * (runEstablished - 0.5f) + 0.5f * e.HeavyBox + 0.5f * (singleHigh - 0.45f);
        }

        if (Has(concepts, OffenseConcepts.RunPassOption))
        {
            log += 0.5f * (singleHigh - 0.45f) + 0.4f * (e.Blitz - 0.25f) + 0.5f * (e.Man - 0.35f);
        }

        // Runs: man defenders turn their backs to the ball and an all-out pressure vacates the second level.
        if (Has(concepts, OffenseConcepts.InsideRun))
        {
            log += 0.4f * (e.Man - 0.35f) + 0.8f * e.Zero - 0.8f * e.HeavyBox + 0.6f * e.Prevent;
        }

        if (Has(concepts, OffenseConcepts.GapRun))
        {
            // A simulated pressure spills gap schemes with an extra second-level fitter.
            log += 0.6f * (e.Man - 0.35f) + 0.3f * (e.Blitz - 0.25f) - 0.4f * e.HeavyBox -
                0.8f * (e.SimPressure - 0.12f);
        }

        if (Has(concepts, OffenseConcepts.PerimeterRun))
        {
            log += 0.4f * (e.Man - 0.35f) + 0.7f * (e.Blitz - 0.25f) + 1.0f * e.Zero - 0.3f * e.HeavyBox;
        }

        if (Has(concepts, OffenseConcepts.Misdirection))
        {
            log += 0.6f * (e.Blitz - 0.25f);
        }

        if (Has(concepts, OffenseConcepts.QuarterbackRun))
        {
            log += 0.8f * (e.Man - 0.4f) + 0.5f * e.Prevent;
        }

        return MathF.Exp(Math.Clamp(log, -0.6f, 0.6f));
    }

    /// <summary>How well an offensive call plays to this roster against this opponent, as a multiplier in 0.6..1.65.</summary>
    internal static float OffenseMatchup(OffenseConcepts concepts, OffenseFamily family, in MatchupEdges m)
    {
        float log = 0f;
        if (Has(concepts, OffenseConcepts.Deep))
        {
            log += 0.25f * m.Deep + 0.12f * m.Protection;
        }

        if (Has(concepts, OffenseConcepts.QuickGame) || Has(concepts, OffenseConcepts.Screen) ||
            Has(concepts, OffenseConcepts.RunPassOption))
        {
            // A line that cannot hold up gets the ball out of the quarterback's hands.
            log -= 0.15f * m.Protection;
        }

        if (family is OffenseFamily.Dropback or OffenseFamily.PlayAction)
        {
            log += 0.1f * m.Protection + 0.12f * m.Pass;
        }

        if (Has(concepts, OffenseConcepts.PerimeterRun))
        {
            log += 0.22f * m.Perimeter;
        }

        if (Has(concepts, OffenseConcepts.InsideRun) || Has(concepts, OffenseConcepts.GapRun))
        {
            log += 0.18f * m.Run;
        }

        if (Has(concepts, OffenseConcepts.QuarterbackRun))
        {
            log += 0.3f * m.Mobility;
        }

        if (Has(concepts, OffenseConcepts.PlayAction))
        {
            log += 0.08f * m.Run;
        }

        return MathF.Exp(Math.Clamp(log, -0.5f, 0.5f));
    }

    /// <summary>How well a defensive call fits what the offense is expected to do, as a multiplier in 0.55..1.8.</summary>
    /// <param name="look">The defensive call's coverage and pressure.</param>
    /// <param name="x">What the defense expects from the offense.</param>
    /// <param name="mobility">The quarterback's mobility edge, positive for a scrambler.</param>
    /// <param name="finalSnaps">
    /// True only while protecting a lead with the last seconds of a half running out, the one place a soft
    /// prevent shell is the right call. Elsewhere, including third and long, it gives up the sticks.
    /// </param>
    internal static float DefenseFit(in CoverageLook look, in OffenseExpectation x, float mobility, bool finalSnaps)
    {
        float run = 1f - x.Pass;
        // A loaded goal-line box leaves no second level for a runner to break into.
        float openField = look.HeavyBox ? 0f : 1f;
        float log = 0f;
        switch (look.Shell)
        {
            case ShellLook.TwoHigh:
                // Two deep safeties take away the shot and play-action but concede the underneath.
                log += 0.9f * (x.Deep - 0.25f) - 0.6f * (x.Quick - 0.35f) + 0.5f * (x.PlayAction - 0.12f) +
                    x.Confidence * 0.8f * (x.DeepSuccess - 0.35f);
                break;
            case ShellLook.SingleHigh:
                log += -0.5f * (x.Deep - 0.25f) - 0.4f * (x.PlayAction - 0.12f) -
                    x.Confidence * 0.5f * (x.DeepSuccess - 0.35f);
                break;
            case ShellLook.Zero:
                // No safety: smothers the pass, but any run that clears the line is gone, and so is a scrambler.
                log += -0.9f * openField * (run - 0.4f) - 0.3f * MathF.Max(0f, mobility);
                break;
            case ShellLook.Prevent:
                log += finalSnaps ? 0f : -0.8f;
                break;
        }

        if (look.Blitz)
        {
            // Pressure is punished by screens, options and perimeter runs, and leaves the deep third thin.
            log += -0.6f * (x.Constraint - 0.12f) - 0.5f * (x.Perimeter - 0.15f) - 0.4f * (x.Deep - 0.25f);
        }

        if (look.SimPressure)
        {
            // The extra second-level fitter spills runs; the quick game finds the vacated rush lane.
            log += 0.4f * (run - 0.4f) - 0.4f * (x.Quick - 0.35f);
        }

        if (look.Man)
        {
            // Tight man coverage wins against the pass, but turns its back to runs, options and a scrambler.
            log += 0.6f * openField * (x.Pass - 0.55f) - 0.4f * (x.Constraint - 0.12f) -
                0.25f * MathF.Max(0f, mobility);
        }

        if (look.HeavyBox)
        {
            log += 0.8f * (run - 0.45f) - 0.6f * (x.Perimeter - 0.15f);
        }

        return MathF.Exp(Math.Clamp(log, -0.6f, 0.6f));
    }

    /// <summary>The film-room family of a defensive call, used to track which coverages are holding up.</summary>
    internal static CoverageFamily FamilyOf(in CoverageLook look) =>
        look.Shell == ShellLook.Prevent ? CoverageFamily.Prevent
        : look.HeavyBox ? CoverageFamily.HeavyBox
        : look.Blitz || look.Shell == ShellLook.Zero ? CoverageFamily.Pressure
        : look.SimPressure ? CoverageFamily.SimPressure
        : look.Man ? CoverageFamily.Man
        : look.Shell == ShellLook.TwoHigh ? CoverageFamily.TwoHighZone
        : CoverageFamily.SingleHighZone;

    /// <summary>
    /// How well a defensive call fits this roster against this offense, as a multiplier in 0.74..1.35. Smaller
    /// than the offensive matchup: a coordinator's coverage and pressure identity outweighs one matchup.
    /// </summary>
    internal static float DefenseMatchup(in CoverageLook look, in MatchupEdges m)
    {
        float log = 0f;
        if (look.Blitz || look.Shell == ShellLook.Zero || look.SimPressure)
        {
            // A rush that cannot win four-on-five has to be manufactured; a scrambler punishes the open lanes.
            // Kept small: a coordinator's pressure identity outweighs one matchup.
            log += 0.08f * m.Protection - 0.12f * m.Mobility;
        }

        if (look.Man)
        {
            log -= 0.15f * m.Pass;
        }

        if (look.Shell == ShellLook.TwoHigh)
        {
            log += 0.15f * m.Deep - 0.1f * m.Run;
        }
        else if (look.Shell == ShellLook.SingleHigh || look.HeavyBox)
        {
            log += 0.12f * m.Run - 0.1f * m.Deep;
        }

        return MathF.Exp(Math.Clamp(log, -0.3f, 0.3f));
    }

    private static (OffenseConcepts, OffenseFamily) ClassifyRun(PlayDefinition play)
    {
        int handoff = OffenseCoordination.HandoffSlot(play);
        PlayAssignment? carry = play.Assignments.FirstOrDefault(a => a.Kind == AssignmentKind.Carry && a.Slot == handoff)
            ?? play.Assignments.FirstOrDefault(static a => a.Kind == AssignmentKind.Carry);
        float width = carry is null ? 0f : MathF.Abs(carry.ZoneCenter.Y);
        OffenseConcepts concepts = width > 5f ? OffenseConcepts.PerimeterRun
            : width > 2.5f ? OffenseConcepts.GapRun
            : OffenseConcepts.InsideRun;
        if (handoff > 1)
        {
            concepts = OffenseConcepts.Misdirection | OffenseConcepts.PerimeterRun;
        }
        else if (handoff < 0 && !OffenseCoordination.IsKneelPlay(play))
        {
            concepts |= OffenseConcepts.QuarterbackRun;
        }

        if (play.Concept == PlayConcept.RunPassOption)
        {
            concepts |= OffenseConcepts.RunPassOption;
        }
        else if (play.Concept is PlayConcept.ReadOption or PlayConcept.SpeedOption or PlayConcept.Draw)
        {
            // Built to be right against a defense that comes hard at what it sees first.
            concepts |= OffenseConcepts.Misdirection;
        }

        OffenseFamily family = (concepts & (OffenseConcepts.RunPassOption | OffenseConcepts.Misdirection)) != 0
            ? OffenseFamily.Constraint
            : (concepts & OffenseConcepts.PerimeterRun) != 0 ? OffenseFamily.PerimeterRun
            : OffenseFamily.InsideRun;
        return (concepts, family);
    }

    private static List<RouteView> Routes(PlayDefinition play)
    {
        var routes = new List<RouteView>();
        foreach (PlayAssignment assignment in play.Assignments)
        {
            if (assignment.Kind != AssignmentKind.PassRoute || assignment.Slot == 0 || assignment.DepthMeters <= 0f)
            {
                continue;
            }

            PlaySlot? slot = play.Slots.FirstOrDefault(candidate => candidate.Slot == assignment.Slot);
            if (slot is { Eligible: true })
            {
                routes.Add(new RouteView(assignment.Route, assignment.DepthMeters, slot.AlignmentMeters.X,
                    slot.AlignmentMeters.Y));
            }
        }

        return routes;
    }

    /// <summary>Three receivers aligned within a few metres of each other on one side: rubs and stacks.</summary>
    private static bool HasBunch(List<RouteView> routes)
    {
        foreach (int side in (ReadOnlySpan<int>)[-1, 1])
        {
            float[] ys = routes.Where(route => route.AlignX > -2.5f && MathF.Sign(route.AlignY) == side &&
                    MathF.Abs(route.AlignY) > 2.5f)
                .Select(static route => route.AlignY).Order().ToArray();
            for (int i = 0; i + 2 < ys.Length; i++)
            {
                if (ys[i + 2] - ys[i] <= 5.5f)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>A short settle or flat under a deeper out-breaking route on the same side.</summary>
    private static bool HasHighLow(List<RouteView> routes)
    {
        foreach (RouteView low in routes)
        {
            if (low.Route is not (RouteKind.Flat or RouteKind.Out or RouteKind.Curl or RouteKind.Drag) ||
                low.Depth > ShortDepth)
            {
                continue;
            }

            foreach (RouteView high in routes)
            {
                if (high.Route is RouteKind.Corner or RouteKind.Out or RouteKind.Curl or RouteKind.Streak &&
                    SameSide(low, high) && high.Depth - low.Depth >= 4f)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>A corner over a hitch or flat on the same side: the classic two-high corner high-low.</summary>
    private static bool HasSmash(List<RouteView> routes) =>
        routes.Any(corner => corner.Route == RouteKind.Corner && corner.Depth >= 10f &&
            routes.Any(under => under.Route is RouteKind.Curl or RouteKind.Flat && under.Depth <= ShortDepth &&
                SameSide(corner, under)));

    /// <summary>Short, intermediate and deep routes stacked to one side: a flood.</summary>
    private static bool HasThreeLevels(List<RouteView> routes)
    {
        foreach (int side in (ReadOnlySpan<int>)[-1, 1])
        {
            IEnumerable<RouteView> sideRoutes = routes.Where(route => MathF.Sign(route.AlignY) == side);
            if (sideRoutes.Any(static route => route.Depth <= 7f) &&
                sideRoutes.Any(static route => route.Depth is > 7f and < VerticalDepth) &&
                sideRoutes.Any(static route => route.Depth >= VerticalDepth))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SameSide(RouteView a, RouteView b) =>
        MathF.Sign(a.AlignY) == MathF.Sign(b.AlignY) && a.AlignY != 0f;

    private static bool Has(OffenseConcepts concepts, OffenseConcepts flag) => (concepts & flag) != 0;

    private readonly record struct RouteView(RouteKind Route, float Depth, float AlignX, float AlignY);
}
