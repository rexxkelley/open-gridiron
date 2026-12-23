// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Strategy;

namespace OpenGridiron.Client;

/// <summary>Top-level browsing category shared across both Offense and Defense play calling.</summary>
public enum PlayCallerCategory
{
    Suggestions,
    Formation,
    PlayType,
    Favorites,
    Recent,
    Package
}

/// <summary>Distinguishes scrimmage plays from special-teams actions inside the play-caller grid.</summary>
public enum PlayCardActionKind
{
    OffensePlay,
    DefensePlay,
    SpecialTeamsKick,
    SpecialTeamsDefense,
    TryOption,
    ReturnCall
}

/// <summary>Structured presentation metadata derived directly from a committed <see cref="PlayDefinition"/>.</summary>
public sealed record PlayMetadata(
    string Id,
    string DisplayName,
    bool IsOffense,
    string FormationGroup,
    string FormationLabel,
    string PersonnelLabel,
    string ConceptGroup,
    string ConceptBadge,
    string PrimaryTag,
    string AssignmentSummary,
    bool IsClockPlay,
    bool IsBlitz,
    bool IsMatchCoverage,
    bool IsPrevent,
    bool IsManCoverage,
    bool IsZoneCoverage,
    int RusherCount,
    int RouteCount,
    float MaxRouteDepthMeters,
    bool IsPlayAction = false);

/// <summary>One selectable card displayed in the play-caller grid.</summary>
public sealed record PlayCallerCardItem(
    string Key,
    PlayCardActionKind ActionKind,
    string Title,
    string FormationLabel,
    string ConceptBadge,
    string DetailSummary,
    string? CoachReason,
    PlayDefinition? Play,
    PlayMetadata? Metadata,
    KickKind? KickKind = null,
    TryOption? TryOption = null,
    string? SpecialTeamsPlayId = null,
    ReturnVariant? ReturnCall = null);

/// <summary>Coach recommendation for a phase-specific decision card, with the reason tied to the current situation.</summary>
public sealed record PlayCallerDecisionAdvice(
    string RecommendedKey,
    string CoachReason,
    string Detail);

/// <summary>
/// Deterministic play classification, filtering, situational suggestion ranking, favorites,
/// and recent-call history for <see cref="ExhibitionPlayCallerUi"/>. Reads committed
/// <see cref="PlayDefinition"/> data and public <see cref="GameSituationEvaluator"/> assessments
/// without ever mutating simulation state.
/// </summary>
public sealed class PlayCallerCatalog
{
    public const string AllFilter = "All";
    public const string PlayActionFilter = "Play Action";
    private const int MaxRecentPerSide = 8;
    private const int MaxSuggestions = 6;

    private static readonly string[] OffenseFormationOrder =
    [
        AllFilter, "Shotgun", "Singleback", "I-Form", "Pistol", "Empty", "Goal Line", "Clock"
    ];

    private static readonly string[] OffenseConceptOrder =
    [
        AllFilter, "Pass", PlayActionFilter, "Run", "RPO", "Misdirection", "Clock", "Special Teams"
    ];

    private static readonly string[] DefenseFormationOrder =
    [
        AllFilter, "Base", "Nickel", "Dime", "Goal Line", "Prevent"
    ];

    private static readonly string[] DefenseConceptOrder =
    [
        AllFilter, "Zone", "Man", "Match", "Blitz", "Sim Pressure", "Prevent"
    ];

    private readonly PlayCallerPreferences _preferences;
    private readonly List<string> _offenseRecent = [];
    private readonly List<string> _defenseRecent = [];

    public PlayCallerCatalog(PlayCallerPreferences? preferences = null)
    {
        _preferences = preferences ?? PlayCallerPreferences.Shared;
    }

    public IReadOnlyCollection<string> OffenseFavorites => _preferences.OffenseFavorites;
    public IReadOnlyCollection<string> DefenseFavorites => _preferences.DefenseFavorites;
    public IReadOnlyList<string> OffenseRecent => _offenseRecent;
    public IReadOnlyList<string> DefenseRecent => _defenseRecent;

    public bool IsFavorite(bool isOffense, string playId) => _preferences.IsFavorite(isOffense, playId);

    public bool ToggleFavorite(bool isOffense, string playId) => _preferences.ToggleFavorite(isOffense, playId);

    public void RecordRecent(bool isOffense, string playId)
    {
        if (string.IsNullOrWhiteSpace(playId))
        {
            return;
        }

        List<string> list = isOffense ? _offenseRecent : _defenseRecent;
        list.RemoveAll(existing => string.Equals(existing, playId, StringComparison.Ordinal));
        list.Insert(0, playId);
        if (list.Count > MaxRecentPerSide)
        {
            list.RemoveRange(MaxRecentPerSide, list.Count - MaxRecentPerSide);
        }
    }

    public static IReadOnlyList<string> GetSubFilters(
        bool isOffense,
        PlayCallerCategory category,
        IReadOnlyDictionary<string, PlayDefinition> playbook,
        bool includeSpecialTeams)
    {
        ArgumentNullException.ThrowIfNull(playbook);

        if (category == PlayCallerCategory.Formation)
        {
            string[] order = isOffense ? OffenseFormationOrder : DefenseFormationOrder;
            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (PlayDefinition play in playbook.Values)
            {
                present.Add(Classify(play, isOffense).FormationGroup);
            }

            var filters = new List<string> { AllFilter };
            foreach (string candidate in order)
            {
                if (!string.Equals(candidate, AllFilter, StringComparison.Ordinal) && present.Contains(candidate))
                {
                    filters.Add(candidate);
                }
            }

            foreach (string extra in present.OrderBy(static f => f, StringComparer.Ordinal))
            {
                if (!filters.Contains(extra, StringComparer.Ordinal))
                {
                    filters.Add(extra);
                }
            }

            return filters;
        }

        if (category == PlayCallerCategory.PlayType)
        {
            string[] order = isOffense ? OffenseConceptOrder : DefenseConceptOrder;
            var filters = new List<string>(order.Length);
            foreach (string candidate in order)
            {
                if (isOffense && string.Equals(candidate, "Special Teams", StringComparison.Ordinal) && !includeSpecialTeams)
                {
                    continue;
                }

                filters.Add(candidate);
            }

            return filters;
        }

        if (category == PlayCallerCategory.Package)
        {
            var packages = new SortedSet<string>(StringComparer.Ordinal);
            foreach (PlayDefinition play in playbook.Values)
            {
                packages.Add(PersonnelPackageCode(play, isOffense));
            }

            var filters = new List<string>(packages.Count + 1) { AllFilter };
            filters.AddRange(packages);
            return filters;
        }

        return Array.Empty<string>();
    }

    /// <summary>Offense uses the conventional backs-then-tight-ends code; defense uses its DL-LB-DB label.</summary>
    internal static string PersonnelPackageCode(PlayDefinition play, bool isOffense)
    {
        ArgumentNullException.ThrowIfNull(play);
        return isOffense
            ? PersonnelGrouping.FromPlay(play).Code
            : ClassifyDefense(play).PersonnelLabel;
    }

    /// <summary>Readable package pill text, for example "11 Personnel" or "4-3-5".</summary>
    internal static string PersonnelPackageLabel(string packageCode, bool isOffense) =>
        isOffense && !string.Equals(packageCode, AllFilter, StringComparison.Ordinal)
            ? string.Create(CultureInfo.InvariantCulture, $"{packageCode} Personnel")
            : packageCode;

    public IReadOnlyList<PlayCallerCardItem> BuildCards(
        ExhibitionSnapshot snapshot,
        TeamSide callingTeam,
        TeamDefinition teamDef,
        bool isOffense,
        PlayCallerCategory category,
        string? subFilter,
        IReadOnlyDictionary<string, PlayDefinition> playbook)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(teamDef);
        ArgumentNullException.ThrowIfNull(playbook);

        bool includeSpecialTeams = isOffense && !snapshot.DownDistance.IsTryAttempt && !snapshot.DownDistance.IsKickoff;
        string activeFilter = string.IsNullOrWhiteSpace(subFilter) ? AllFilter : subFilter;

        return category switch
        {
            PlayCallerCategory.Suggestions => BuildSuggestions(snapshot, callingTeam, teamDef, isOffense, playbook),
            PlayCallerCategory.Formation => BuildFormationCards(isOffense, activeFilter, playbook),
            PlayCallerCategory.PlayType => BuildConceptCards(snapshot, isOffense, activeFilter, playbook, includeSpecialTeams),
            PlayCallerCategory.Favorites => BuildFavoritesCards(isOffense, playbook),
            PlayCallerCategory.Recent => BuildRecentCards(isOffense, playbook),
            PlayCallerCategory.Package => BuildPackageCards(snapshot, isOffense, activeFilter, playbook),
            _ => BuildFormationCards(isOffense, AllFilter, playbook)
        };
    }

    public static PlayMetadata Classify(PlayDefinition play, bool isOffense)
    {
        ArgumentNullException.ThrowIfNull(play);
        return isOffense ? ClassifyOffense(play) : ClassifyDefense(play);
    }

    public static string CategoryLabel(PlayCallerCategory category, int countHint = -1) => category switch
    {
        PlayCallerCategory.Suggestions => "Suggestions",
        PlayCallerCategory.Formation => "Formation",
        PlayCallerCategory.PlayType => "Concept",
        PlayCallerCategory.Favorites => countHint > 0
            ? string.Create(CultureInfo.InvariantCulture, $"Favorites ({countHint})")
            : "Favorites",
        PlayCallerCategory.Recent => countHint > 0
            ? string.Create(CultureInfo.InvariantCulture, $"Recent ({countHint})")
            : "Recent",
        PlayCallerCategory.Package => "Packages",
        _ => category.ToString()
    };

    /// <summary>
    /// Chooses the fourth-down card the coach would take and explains it from the committed situation.
    /// The decision screen leads on fourth down, so this never becomes a scrimmage suggestion.
    /// </summary>
    public static PlayCallerDecisionAdvice RecommendFourthDown(
        ExhibitionSnapshot snapshot,
        TeamDefinition teamDef,
        bool fieldGoalAvailable)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(teamDef);

        GameSituationAssessment situation = GameSituationEvaluator.Evaluate(
            snapshot, snapshot.Possession, teamDef.Tendencies, FindKicker(teamDef));
        string tag = FourthDownTag(situation);
        FourthDownDecision decision = situation.FourthDownDecision;
        bool fieldGoalFallback = decision == FourthDownDecision.FieldGoal && !fieldGoalAvailable;
        if (fieldGoalFallback)
        {
            decision = FourthDownDecision.Punt;
        }

        return decision switch
        {
            FourthDownDecision.FieldGoal => new PlayCallerDecisionAdvice(
                "fourth-field-goal",
                string.Create(CultureInfo.InvariantCulture,
                    $"COACH PICK · {tag} · FG {situation.EstimatedFieldGoalDistanceYards:0} YD"),
                string.Create(CultureInfo.InvariantCulture,
                    $"{tag} · {situation.EstimatedFieldGoalMakeProbability * 100f:0}% make from {situation.EstimatedFieldGoalDistanceYards:0} yd")),
            FourthDownDecision.Go => new PlayCallerDecisionAdvice(
                "fourth-go",
                string.Create(CultureInfo.InvariantCulture, $"COACH PICK · {tag} · {FourthDownGoLabel(situation)}"),
                string.Create(CultureInfo.InvariantCulture, $"{tag} · {FourthDownRationale(situation)}")),
            _ => new PlayCallerDecisionAdvice(
                "fourth-punt",
                string.Create(CultureInfo.InvariantCulture, $"COACH PICK · {tag} · PIN DEEP"),
                string.Create(CultureInfo.InvariantCulture,
                    $"{tag} · {(fieldGoalFallback ? "the kick is out of range; pin them deep" : FourthDownRationale(situation))}"))
        };
    }

    internal static PlayCallerCardItem? RecommendLastSecondFieldGoal(ExhibitionSnapshot snapshot, TeamDefinition team)
    {
        if (snapshot.Phase != ExhibitionPhase.PlaySelection ||
            snapshot.DownDistance is not { IsTryAttempt: false, IsKickoff: false, Down: >= 1 and < 4 } ||
            snapshot.GameClock.RemainingTicks is <= 0 or > 6 * ExhibitionMatch.TickRateHz)
        {
            return null;
        }

        GameSituationAssessment situation = GameSituationEvaluator.Evaluate(
            snapshot, snapshot.Possession, team.Tendencies, FindKicker(team));
        return (situation.Quarter == 2 || situation.Quarter >= 4 || situation.IsOvertime) &&
            situation.ScoreDifferential is >= -3 and <= 0 &&
            situation.EstimatedFieldGoalDistanceYards <= MathF.Min(64f, situation.MaxFieldGoalRangeYards + 2f)
            ? CreateFieldGoalCard(snapshot.DownDistance, $"{SuggestionTag(situation)} · LAST-SECOND FG")
            : null;
    }

    /// <summary>Chooses the try card recommended by the score/time chart and explains it from the committed situation.</summary>
    public static PlayCallerDecisionAdvice RecommendTry(
        ExhibitionSnapshot snapshot,
        TeamDefinition teamDef)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(teamDef);

        GameSituationAssessment situation = GameSituationEvaluator.Evaluate(
            snapshot, snapshot.Possession, teamDef.Tendencies, FindKicker(teamDef));
        string tag = string.Create(CultureInfo.InvariantCulture,
            $"{PeriodClock(situation)} · {MarginLabel(situation.ScoreDifferential)}");
        return situation.TryDecision == TryOption.TwoPoint
            ? new PlayCallerDecisionAdvice(
                "try-2pt",
                string.Create(CultureInfo.InvariantCulture, $"COACH PICK · {tag} · GO FOR TWO"),
                string.Create(CultureInfo.InvariantCulture, $"{tag} · two points improves the late-game score chart"))
            : new PlayCallerDecisionAdvice(
                "try-pat",
                string.Create(CultureInfo.InvariantCulture, $"COACH PICK · {tag} · EXTRA POINT"),
                string.Create(CultureInfo.InvariantCulture, $"{tag} · take the sure point"));
    }

    /// <summary>Filters the scrimmage suggestions grid. Dedicated kick and try menus own special teams.</summary>
    public static bool IsSuggestionLegal(ExhibitionSnapshot snapshot, PlayCallerCardItem card)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(card);
        return snapshot.Phase == ExhibitionPhase.PlaySelection &&
            !snapshot.DownDistance.IsKickoff &&
            card.Play is not null &&
            card.ActionKind is PlayCardActionKind.OffensePlay or PlayCardActionKind.DefensePlay;
    }

    private static PlayMetadata ClassifyOffense(PlayDefinition play)
    {
        bool isKneel = string.Equals(play.Id, "qb-kneel", StringComparison.OrdinalIgnoreCase) ||
            (play.Kind == PlayKind.Run &&
             play.Assignments.Any(static a => a.Slot == 0 && a.Kind == AssignmentKind.Carry && a.DepthMeters < 0f));
        bool hasRoutes = play.Assignments.Any(static a =>
            a.Slot > 0 && a.Kind is AssignmentKind.PassRoute or AssignmentKind.CheckRelease);
        bool isSpike = string.Equals(play.Id, "qb-spike", StringComparison.OrdinalIgnoreCase) ||
            (play.Kind == PlayKind.Pass && !hasRoutes);
        bool isClock = isKneel || isSpike;

        int rbCount = play.Slots.Count(static s => s.Role is PositionRole.RunningBack or PositionRole.Fullback);
        int teCount = play.Slots.Count(static s => s.Role == PositionRole.TightEnd);
        int fbCount = play.Slots.Count(static s => s.Role == PositionRole.Fullback);
        string personnel = string.Create(CultureInfo.InvariantCulture, $"{rbCount}{teCount} Pers");

        (string formationGroup, string formationLabel) = DeriveOffenseFormation(play, rbCount, fbCount, teCount, isClock);

        var routes = new List<(RouteKind Route, float Depth)>();
        float maxDepth = 0f;
        int blockers = 0;
        int passProtectors = 0;
        PlayAssignment? carry = null;
        int handoffSlot = PlayDrill.HandoffTarget(play)?.Value - 1 ?? -1;

        foreach (PlayAssignment a in play.Assignments)
        {
            switch (a.Kind)
            {
                case AssignmentKind.PassRoute when a.Slot > 0:
                    routes.Add((a.Route, a.DepthMeters));
                    if (a.DepthMeters > maxDepth)
                    {
                        maxDepth = a.DepthMeters;
                    }

                    break;
                case AssignmentKind.CheckRelease when a.Slot > 0:
                    routes.Add((a.Route, a.DepthMeters));
                    break;
                case AssignmentKind.RunBlock:
                    blockers++;
                    break;
                case AssignmentKind.PassProtect:
                    passProtectors++;
                    break;
                case AssignmentKind.Carry:
                    if (a.Slot == handoffSlot)
                    {
                        carry = a;
                    }
                    else
                    {
                        carry ??= a;
                    }

                    break;
            }
        }

        string conceptGroup;
        string conceptBadge;
        string primaryTag;
        string summary;

        if (isClock)
        {
            conceptGroup = "Clock";
            conceptBadge = isKneel ? "CLOCK · KNEEL" : "CLOCK · SPIKE";
            primaryTag = "CLOCK";
            summary = isKneel
                ? "Victory kneel to drain clock safely"
                : "Immediate spike to stop game clock";
        }
        else if (play.Concept == PlayConcept.RunPassOption)
        {
            conceptGroup = "RPO";
            conceptBadge = "RPO";
            primaryTag = "RPO";
            PlayAssignment read = play.Assignments.First(a => a.Slot == play.ReadTargetSlot);
            summary = $"{read.Route} read / handoff or QB keep";
        }
        else if (play.Kind == PlayKind.Run)
        {
            bool receiverHandoff = handoffSlot > 1;
            conceptGroup = receiverHandoff ? "Misdirection" : "Run";
            bool qbRun = handoffSlot < 0;
            bool outside = carry is not null && MathF.Abs(carry.ZoneCenter.Y) > 2.5f;
            string runSubtype = play.Id.Contains("sneak", StringComparison.OrdinalIgnoreCase) ? "QB SNEAK"
                : play.Concept == PlayConcept.ReadOption ? "ZONE READ"
                : play.Concept == PlayConcept.SpeedOption ? "SPEED OPTION"
                : play.Id.Contains("draw", StringComparison.OrdinalIgnoreCase) ? (qbRun ? "QB DRAW" : "DRAW")
                : play.Id.Contains("end-around", StringComparison.OrdinalIgnoreCase) ? "END AROUND"
                : play.Id.Contains("jet-sweep", StringComparison.OrdinalIgnoreCase) ? "JET SWEEP"
                : play.Id.Contains("sweep", StringComparison.OrdinalIgnoreCase) ? (qbRun ? "QB SWEEP" : "SWEEP")
                : play.Id.Contains("toss", StringComparison.OrdinalIgnoreCase) ? "TOSS"
                : play.Id.Contains("counter", StringComparison.OrdinalIgnoreCase) ? "COUNTER"
                : play.Id.Contains("duo", StringComparison.OrdinalIgnoreCase) ? "DUO"
                : play.Id.Contains("power", StringComparison.OrdinalIgnoreCase) ? "POWER"
                : play.Id.Contains("iso", StringComparison.OrdinalIgnoreCase) ? "ISO"
                : play.Id.Contains("dive", StringComparison.OrdinalIgnoreCase) ? "DIVE"
                : outside ? "OUTSIDE RUN"
                : "INSIDE RUN";
            conceptBadge = $"RUN · {runSubtype}";
            primaryTag = "RUN";
            string carrierText = qbRun ? "QB keeper" : receiverHandoff ? "Receiver handoff"
                : play.Concept == PlayConcept.ReadOption ? "Give or QB keep"
                : play.Concept == PlayConcept.SpeedOption ? "QB run or pitch"
                : play.Concept == PlayConcept.Toss ? "RB pitch" : "RB handoff";
            string laneText = outside ? "perimeter edge" : "interior gap";
            summary = string.Create(CultureInfo.InvariantCulture,
                $"{carrierText} ({laneText}) · {blockers} run blockers");
        }
        else
        {
            conceptGroup = "Pass";
            string passSubtype = play.Concept == PlayConcept.Bootleg ? "BOOTLEG"
                : play.Concept == PlayConcept.PlayAction ? "PLAY ACTION"
                : play.Id.Contains("screen", StringComparison.OrdinalIgnoreCase) ? "SCREEN"
                : play.Id.Contains("two-minute", StringComparison.OrdinalIgnoreCase) ? "SIDELINE"
                : play.Id.Contains("goal-line", StringComparison.OrdinalIgnoreCase) || play.Id.Contains("redzone", StringComparison.OrdinalIgnoreCase) ? "RED ZONE"
                : maxDepth >= 18f ? "DEEP PASS"
                : maxDepth <= 10.5f ? "QUICK PASS"
                : "MID PASS";
            conceptBadge = $"PASS · {passSubtype}";
            primaryTag = "PASS";
            string routePreview = routes.Count > 0
                ? string.Join(" · ", routes.Select(static r => r.Route.ToString()).Distinct().Take(4))
                : "Protection";
            summary = string.Create(CultureInfo.InvariantCulture,
                $"Routes: {routePreview} · {passProtectors} in pro");
        }

        string displayName = string.IsNullOrWhiteSpace(play.Name) ? FormatIdFallback(play.Id) : play.Name;
        return new PlayMetadata(
            play.Id,
            displayName,
            IsOffense: true,
            FormationGroup: formationGroup,
            FormationLabel: formationLabel,
            PersonnelLabel: personnel,
            ConceptGroup: conceptGroup,
            ConceptBadge: conceptBadge,
            PrimaryTag: primaryTag,
            AssignmentSummary: summary,
            IsClockPlay: isClock,
            IsBlitz: false,
            IsMatchCoverage: false,
            IsPrevent: false,
            IsManCoverage: false,
            IsZoneCoverage: false,
            RusherCount: 0,
            RouteCount: routes.Count,
            MaxRouteDepthMeters: maxDepth,
            IsPlayAction: play.Kind == PlayKind.Pass && play.Concept is PlayConcept.PlayAction or PlayConcept.Bootleg);
    }

    private static (string Group, string Label) DeriveOffenseFormation(
        PlayDefinition play, int rbCount, int fbCount, int teCount, bool isClock)
    {
        string id = play.Id;
        if (isClock)
        {
            return ("Clock", string.Equals(id, "qb-kneel", StringComparison.OrdinalIgnoreCase) ? "Victory" : "Clock");
        }

        if (id.StartsWith("goal-line-", StringComparison.OrdinalIgnoreCase))
        {
            return ("Goal Line", play.Shotgun ? "Goal Line Gun" : "Goal Line Heavy");
        }

        if (id.StartsWith("empty-", StringComparison.OrdinalIgnoreCase) || rbCount == 0)
        {
            return ("Empty", "Empty 5-Wide");
        }

        if (id.StartsWith("pistol-", StringComparison.OrdinalIgnoreCase))
        {
            return ("Pistol", "Pistol");
        }

        if (id.StartsWith("strong-i-", StringComparison.OrdinalIgnoreCase))
        {
            return ("I-Form", "Strong I-Form");
        }

        if (id.StartsWith("weak-i-", StringComparison.OrdinalIgnoreCase))
        {
            return ("I-Form", "Weak I-Form");
        }

        if (id.StartsWith("i-form-", StringComparison.OrdinalIgnoreCase) || fbCount > 0)
        {
            return ("I-Form", "I-Form");
        }

        if (id.StartsWith("singleback-", StringComparison.OrdinalIgnoreCase))
        {
            return ("Singleback", teCount >= 2 ? "Singleback Ace" : "Singleback");
        }

        if (play.Shotgun)
        {
            string label = id.Contains("-bunch-", StringComparison.Ordinal) ? "Gun Bunch"
                : id.Contains("-trips-", StringComparison.Ordinal) ? "Gun Trips"
                : id.Contains("-doubles-", StringComparison.Ordinal) ? "Gun Doubles"
                : "Shotgun";
            return ("Shotgun", label);
        }

        return ("Singleback", "Under Center");
    }

    private static PlayMetadata ClassifyDefense(PlayDefinition play)
    {
        int dlCount = play.Slots.Count(static s => s.Role is PositionRole.End or PositionRole.DefensiveTackle);
        int lbCount = play.Slots.Count(static s => s.Role == PositionRole.Linebacker);
        int dbCount = play.Slots.Count(static s => s.Role is PositionRole.Cornerback or PositionRole.Safety);

        int rushers = 0;
        int manCount = 0;
        int zoneCount = 0;
        int containCount = 0;
        int deepZones = 0;
        float maxZoneDepth = 0f;
        bool nonLinemanRush = false;
        bool linemanDrops = false;

        var roleBySlot = new Dictionary<int, PositionRole>(play.Slots.Count);
        foreach (PlaySlot slot in play.Slots)
        {
            roleBySlot[slot.Slot] = slot.Role;
        }

        foreach (PlayAssignment a in play.Assignments)
        {
            switch (a.Kind)
            {
                case AssignmentKind.Rush:
                    rushers++;
                    if (roleBySlot.TryGetValue(a.Slot, out PositionRole role) &&
                        role is not (PositionRole.End or PositionRole.DefensiveTackle))
                    {
                        nonLinemanRush = true;
                    }

                    break;
                case AssignmentKind.ManCover:
                    manCount++;
                    break;
                case AssignmentKind.ZoneCover:
                    zoneCount++;
                    linemanDrops |= roleBySlot[a.Slot] is PositionRole.End or PositionRole.DefensiveTackle;
                    if (a.DepthMeters > maxZoneDepth)
                    {
                        maxZoneDepth = a.DepthMeters;
                    }

                    if (a.DepthMeters >= 15f)
                    {
                        deepZones++;
                    }

                    break;
                case AssignmentKind.Contain:
                    containCount++;
                    break;
            }
        }

        string id = play.Id;
        bool isPrevent = id.Contains("prevent", StringComparison.OrdinalIgnoreCase) ||
            (rushers <= 3 && deepZones >= 4 && maxZoneDepth >= 20f);
        bool isGoalLine = id.Contains("goal-line", StringComparison.OrdinalIgnoreCase) ||
            id.Contains("bear", StringComparison.OrdinalIgnoreCase) ||
            dlCount + lbCount >= 8;
        bool isBlitz = rushers >= 5;
        bool isSimulatedPressure = rushers == 4 && nonLinemanRush && linemanDrops;
        bool isMatch = id.Contains("match", StringComparison.OrdinalIgnoreCase) ||
            id.Contains("palms", StringComparison.OrdinalIgnoreCase) ||
            id.Contains("split-field", StringComparison.OrdinalIgnoreCase) ||
            id.Contains("quarters", StringComparison.OrdinalIgnoreCase) && !isPrevent;
        bool isMan = play.Shell == CoverageShell.Man || manCount >= 4;
        bool isZone = !isMan && (zoneCount > 0 || play.Shell is CoverageShell.Cover2 or CoverageShell.Cover3);

        (string formationGroup, string formationLabel) = DeriveDefenseFormation(id, dlCount, lbCount, dbCount, isPrevent, isGoalLine);
        string personnel = string.Create(CultureInfo.InvariantCulture, $"{dlCount}-{lbCount}-{dbCount}");

        string badge = isSimulatedPressure ? "SIM PRESSURE"
            : isBlitz && isMan && zoneCount == 0 ? "COVER 0 BLITZ"
            : isMan && manCount >= 5 && deepZones == 2 ? "COVER 2 MAN"
            : DeriveDefenseBadge(play, isPrevent, isGoalLine, isBlitz, isMatch, isMan);
        string conceptGroup = isPrevent ? "Prevent"
            : isBlitz ? "Blitz"
            : isSimulatedPressure ? "Sim Pressure"
            : isMatch ? "Match"
            : isMan ? "Man"
            : "Zone";

        string coveragePart = isMan
            ? string.Create(CultureInfo.InvariantCulture, $"{manCount} Man{(zoneCount > 0 ? $" · {zoneCount} Deep/Robber" : string.Empty)}")
            : string.Create(CultureInfo.InvariantCulture, $"{deepZones} Deep · {Math.Max(0, zoneCount - deepZones)} Under{(containCount > 0 ? $" · {containCount} Contain" : string.Empty)}");
        string rushPart = isBlitz
            ? string.Create(CultureInfo.InvariantCulture, $"{rushers} Rush (BLITZ)")
            : string.Create(CultureInfo.InvariantCulture, $"{rushers} Rush");
        string summary = $"{rushPart} · {coveragePart}";

        string displayName = string.IsNullOrWhiteSpace(play.Name) ? FormatIdFallback(play.Id) : play.Name;
        return new PlayMetadata(
            play.Id,
            displayName,
            IsOffense: false,
            FormationGroup: formationGroup,
            FormationLabel: formationLabel,
            PersonnelLabel: personnel,
            ConceptGroup: conceptGroup,
            ConceptBadge: badge,
            PrimaryTag: badge,
            AssignmentSummary: summary,
            IsClockPlay: false,
            IsBlitz: isBlitz,
            IsMatchCoverage: isMatch,
            IsPrevent: isPrevent,
            IsManCoverage: isMan,
            IsZoneCoverage: isZone,
            RusherCount: rushers,
            RouteCount: 0,
            MaxRouteDepthMeters: maxZoneDepth);
    }

    private static (string Group, string Label) DeriveDefenseFormation(
        string id, int dlCount, int lbCount, int dbCount, bool isPrevent, bool isGoalLine)
    {
        if (isPrevent)
        {
            return ("Prevent", "Prevent 3-2-6");
        }

        if (isGoalLine)
        {
            return ("Goal Line", string.Create(CultureInfo.InvariantCulture, $"Goal Line {dlCount}-{lbCount}"));
        }

        if (id.StartsWith("dime-", StringComparison.OrdinalIgnoreCase) || dbCount >= 6)
        {
            return ("Dime", string.Create(CultureInfo.InvariantCulture, $"Dime {dlCount}-{lbCount}-{dbCount}"));
        }

        if (id.StartsWith("nickel-", StringComparison.OrdinalIgnoreCase) || dbCount == 5)
        {
            return ("Nickel", string.Create(CultureInfo.InvariantCulture, $"Nickel {dlCount}-{lbCount}-{dbCount}"));
        }

        if (id.StartsWith("base-34", StringComparison.OrdinalIgnoreCase) || (dlCount == 3 && lbCount == 4))
        {
            return ("Base", "Base 3-4");
        }

        if (id.StartsWith("base-43", StringComparison.OrdinalIgnoreCase) || (dlCount == 4 && lbCount == 3))
        {
            return ("Base", "Base 4-3");
        }

        return ("Base", string.Create(CultureInfo.InvariantCulture, $"Base {dlCount}-{lbCount}"));
    }

    internal static string DeriveDefenseBadge(
        PlayDefinition play,
        bool isPrevent,
        bool isGoalLine,
        bool isBlitz,
        bool isMatch,
        bool isMan)
    {
        if (isPrevent)
        {
            return "PREVENT";
        }

        if (isGoalLine)
        {
            return isBlitz ? "GOAL LINE BLITZ" : "GOAL LINE";
        }

        if (play.Id.Contains("palms", StringComparison.OrdinalIgnoreCase))
        {
            return "PALMS MATCH";
        }

        if (play.Id.Contains("split-field", StringComparison.OrdinalIgnoreCase))
        {
            return "SPLIT FIELD";
        }

        if (play.Id.Contains("quarters", StringComparison.OrdinalIgnoreCase))
        {
            return "COVER 4";
        }

        if (play.Id.Contains("robber", StringComparison.OrdinalIgnoreCase))
        {
            return "MAN ROBBER";
        }

        if (isMatch)
        {
            return play.Shell == CoverageShell.Cover3 ? "COVER 3 MATCH" : "MATCH";
        }

        if (isBlitz)
        {
            return isMan ? "MAN BLITZ" : "ZONE BLITZ";
        }

        if (play.Shell.HasValue)
        {
            return play.Shell.Value switch
            {
                CoverageShell.Cover2 => "COVER 2",
                CoverageShell.Cover3 => "COVER 3",
                CoverageShell.Man => "COVER 1 MAN",
                _ => play.Shell.Value.ToString().ToUpperInvariant()
            };
        }

        return isMan ? "MAN" : "ZONE";
    }

    private static List<PlayCallerCardItem> BuildFormationCards(
        bool isOffense, string filter, IReadOnlyDictionary<string, PlayDefinition> playbook)
    {
        var results = new List<PlayCallerCardItem>();
        foreach (PlayDefinition play in playbook.Values.OrderBy(static p => p.Id, StringComparer.Ordinal))
        {
            PlayMetadata meta = Classify(play, isOffense);
            if (!string.Equals(filter, AllFilter, StringComparison.Ordinal) &&
                !string.Equals(meta.FormationGroup, filter, StringComparison.Ordinal))
            {
                continue;
            }

            results.Add(ToPlayCard(play, meta, coachReason: null));
        }

        return results;
    }

    /// <summary>
    /// Personnel-package view. The active package groups every legal scrimmage call that uses it, regardless of
    /// formation or concept, so switching packages never removes a play from the other tabs. Cards pass the same
    /// phase/down legality predicate as suggestions, so the tab cannot offer a call the committed phase rejects.
    /// </summary>
    private static List<PlayCallerCardItem> BuildPackageCards(
        ExhibitionSnapshot snapshot, bool isOffense, string filter,
        IReadOnlyDictionary<string, PlayDefinition> playbook)
    {
        var results = new List<PlayCallerCardItem>();
        foreach (PlayDefinition play in playbook.Values.OrderBy(static p => p.Id, StringComparer.Ordinal))
        {
            string code = PersonnelPackageCode(play, isOffense);
            if (!string.Equals(filter, AllFilter, StringComparison.Ordinal) &&
                !string.Equals(code, filter, StringComparison.Ordinal))
            {
                continue;
            }

            PlayCallerCardItem card = ToPlayCard(play, Classify(play, isOffense),
                coachReason: string.Create(CultureInfo.InvariantCulture, $"PACKAGE · {PersonnelPackageLabel(code, isOffense)}"));
            if (IsSuggestionLegal(snapshot, card))
            {
                results.Add(card);
            }
        }

        return results;
    }

    private static List<PlayCallerCardItem> BuildConceptCards(
        ExhibitionSnapshot snapshot,
        bool isOffense,
        string filter,
        IReadOnlyDictionary<string, PlayDefinition> playbook,
        bool includeSpecialTeams)
    {
        var results = new List<PlayCallerCardItem>();
        bool onlySpecialTeams = isOffense && string.Equals(filter, "Special Teams", StringComparison.Ordinal);

        if (!onlySpecialTeams)
        {
            foreach (PlayDefinition play in playbook.Values.OrderBy(static p => p.Id, StringComparer.Ordinal))
            {
                PlayMetadata meta = Classify(play, isOffense);
                if (!MatchesConceptFilter(meta, isOffense, filter))
                {
                    continue;
                }

                results.Add(ToPlayCard(play, meta, coachReason: null));
            }
        }

        if (includeSpecialTeams &&
            (string.Equals(filter, AllFilter, StringComparison.Ordinal) || onlySpecialTeams))
        {
            results.Add(CreateFieldGoalCard(snapshot.DownDistance, coachReason: null));
            results.Add(CreatePuntCard(coachReason: null));
        }

        return results;
    }

    private static bool MatchesConceptFilter(PlayMetadata meta, bool isOffense, string filter)
    {
        if (string.Equals(filter, AllFilter, StringComparison.Ordinal))
        {
            return true;
        }

        if (isOffense)
        {
            // Play action is a pass family of its own: the play-action and boot calls stay in Pass too.
            return string.Equals(filter, PlayActionFilter, StringComparison.Ordinal)
                ? meta.IsPlayAction
                : string.Equals(meta.ConceptGroup, filter, StringComparison.Ordinal);
        }

        return filter switch
        {
            "Zone" => meta.IsZoneCoverage && !meta.IsPrevent,
            "Man" => meta.IsManCoverage,
            "Match" => meta.IsMatchCoverage,
            "Blitz" => meta.IsBlitz,
            "Prevent" => meta.IsPrevent,
            _ => string.Equals(meta.ConceptGroup, filter, StringComparison.Ordinal)
        };
    }

    private List<PlayCallerCardItem> BuildFavoritesCards(
        bool isOffense, IReadOnlyDictionary<string, PlayDefinition> playbook)
    {
        IReadOnlyCollection<string> favorites = isOffense ? _preferences.OffenseFavorites : _preferences.DefenseFavorites;
        var results = new List<PlayCallerCardItem>();
        foreach (string playId in favorites.OrderBy(static id => id, StringComparer.Ordinal))
        {
            if (playbook.TryGetValue(playId, out PlayDefinition? play))
            {
                results.Add(ToPlayCard(play, Classify(play, isOffense), coachReason: "FAVORITE"));
            }
        }

        return results;
    }

    private List<PlayCallerCardItem> BuildRecentCards(
        bool isOffense, IReadOnlyDictionary<string, PlayDefinition> playbook)
    {
        List<string> recents = isOffense ? _offenseRecent : _defenseRecent;
        var results = new List<PlayCallerCardItem>();
        for (int i = 0; i < recents.Count; i++)
        {
            if (playbook.TryGetValue(recents[i], out PlayDefinition? play))
            {
                string reason = i == 0 ? "LAST CALL" : string.Create(CultureInfo.InvariantCulture, $"RECENT #{i + 1}");
                results.Add(ToPlayCard(play, Classify(play, isOffense), coachReason: reason));
            }
        }

        return results;
    }

    private static List<PlayCallerCardItem> BuildSuggestions(
        ExhibitionSnapshot snapshot,
        TeamSide callingTeam,
        TeamDefinition teamDef,
        bool isOffense,
        IReadOnlyDictionary<string, PlayDefinition> playbook)
    {
        GameSituationAssessment situation = GameSituationEvaluator.Evaluate(
            snapshot, callingTeam, teamDef.Tendencies, FindKicker(teamDef));
        var scored = new List<(PlayCallerCardItem Card, float Score)>();

        if (isOffense)
        {
            foreach (PlayDefinition play in playbook.Values)
            {
                PlayMetadata meta = Classify(play, isOffense: true);
                (float score, string reason) = ScoreOffenseSuggestion(play, meta, situation, teamDef.Tendencies);
                scored.Add((ToPlayCard(play, meta, reason), score));
            }
        }
        else
        {
            foreach (PlayDefinition play in playbook.Values)
            {
                PlayMetadata meta = Classify(play, isOffense: false);
                (float score, string reason) = ScoreDefenseSuggestion(play, meta, situation, teamDef.Tendencies);
                scored.Add((ToPlayCard(play, meta, reason), score));
            }
        }

        scored.Sort(static (a, b) =>
        {
            int cmp = b.Score.CompareTo(a.Score);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Card.Key, b.Card.Key);
        });

        var selected = new List<PlayCallerCardItem>(MaxSuggestions);
        for (int i = 0; i < scored.Count && selected.Count < MaxSuggestions; i++)
        {
            if (IsSuggestionLegal(snapshot, scored[i].Card))
            {
                selected.Add(scored[i].Card);
            }
        }

        return selected;
    }

    private static (float Score, string Reason) ScoreOffenseSuggestion(
        PlayDefinition play, PlayMetadata meta, GameSituationAssessment situation, CoachingTendencies tendencies)
    {
        string tag = SuggestionTag(situation);
        bool isFourthDown = situation.Down == 4;

        if (situation.ShouldKneel && IsPlayId(play, "qb-kneel"))
        {
            return (200f, string.Create(CultureInfo.InvariantCulture, $"{tag} · VICTORY KNEEL"));
        }

        if (situation.ShouldSpike && IsPlayId(play, "qb-spike"))
        {
            return (200f, string.Create(CultureInfo.InvariantCulture, $"{tag} · STOP THE CLOCK"));
        }

        if (meta.IsClockPlay)
        {
            return (-1000f, string.Create(CultureInfo.InvariantCulture, $"{tag} · CLOCK PLAY"));
        }

        float score = 10f;
        string reason = play.Kind == PlayKind.Run ? "BALANCED RUN" : "BALANCED PASS";

        if (isFourthDown)
        {
            // The dedicated fourth-down screen already chose to go for it; these are conversion calls only.
            if (situation.DistanceBucket == DistanceBucket.Short)
            {
                if (IsSneak(play))
                {
                    score += 55f;
                    reason = "QB SNEAK · GO";
                }
                else if (play.Kind == PlayKind.Run && !IsOutsideRun(play))
                {
                    score += 38f;
                    reason = "GO · SHORT YARDAGE";
                }
                else if (play.Kind == PlayKind.Pass && meta.MaxRouteDepthMeters <= 11f)
                {
                    score += 22f;
                    reason = "GO · QUICK HIT";
                }
                else if (play.Kind == PlayKind.Run)
                {
                    score += 6f;
                }
            }
            else if (situation.DistanceBucket == DistanceBucket.Long)
            {
                float neededMeters = situation.YardsToGain * 0.9144f;
                if (play.Kind == PlayKind.Pass && meta.MaxRouteDepthMeters >= MathF.Min(16f, neededMeters))
                {
                    score += 42f;
                    reason = "GO · PAST THE STICKS";
                }
                else if (play.Id.Contains("screen", StringComparison.OrdinalIgnoreCase))
                {
                    score += 30f;
                    reason = "GO · SCREEN";
                }
                else if (play.Kind == PlayKind.Pass)
                {
                    score += 12f;
                    reason = "GO · CHECK DOWN";
                }
                else
                {
                    score -= 12f;
                }
            }
            else
            {
                if (play.Kind == PlayKind.Pass)
                {
                    score += 30f;
                    reason = "GO · CONVERSION PASS";
                }
                else
                {
                    score += 26f;
                    reason = "GO · CONVERSION RUN";
                }
            }
        }
        else if (situation.IsEndOfHalf && situation.ScoreDifferential > 0)
        {
            if (play.Kind == PlayKind.Run)
            {
                score += 44f;
                reason = "RUN OUT THE HALF";
            }
            else if (meta.MaxRouteDepthMeters <= 12f)
            {
                score += 8f;
                reason = "SAFE PASS";
            }
            else
            {
                score -= 28f;
            }
        }
        else if (situation.Mode is SituationalMode.TwoMinuteDrill or SituationalMode.Desperation)
        {
            if (play.Id.Contains("two-minute", StringComparison.OrdinalIgnoreCase))
            {
                score += 45f;
                reason = "SIDELINE";
            }
            else if (play.Kind == PlayKind.Pass)
            {
                score += meta.MaxRouteDepthMeters >= 15f ? 28f : 22f;
                reason = "HURRY-UP PASS";
            }
            else
            {
                score -= 12f;
            }
        }
        else if (situation.IsGoalLine)
        {
            if (play.Id.Contains("goal-line", StringComparison.OrdinalIgnoreCase))
            {
                score += 42f;
                reason = "GOAL LINE CALL";
            }
            else if (play.Kind == PlayKind.Run)
            {
                score += 20f;
                reason = "SHORT YARDAGE";
            }
            else if (meta.MaxRouteDepthMeters <= 12f)
            {
                score += 18f;
                reason = "RED ZONE QUICK";
            }
            else
            {
                score -= 10f;
            }
        }
        else if (situation.IsRedZone)
        {
            if (play.Id.Contains("redzone", StringComparison.OrdinalIgnoreCase) ||
                play.Id.Contains("goal-line", StringComparison.OrdinalIgnoreCase))
            {
                score += 34f;
                reason = "RED ZONE CALL";
            }
            else if (play.Kind == PlayKind.Pass && meta.MaxRouteDepthMeters <= 13f)
            {
                score += 18f;
                reason = "RED ZONE PASS";
            }
            else if (play.Kind == PlayKind.Run)
            {
                score += 14f;
                reason = "RED ZONE RUN";
            }
        }
        else if (situation.Mode == SituationalMode.FourMinuteClockControl)
        {
            if (situation.Down >= 3 && situation.DistanceBucket == DistanceBucket.Long)
            {
                if (play.Kind == PlayKind.Pass &&
                    meta.MaxRouteDepthMeters >= MathF.Min(16f, situation.YardsToGain * 0.9144f))
                {
                    score += 34f;
                    reason = "MOVE THE STICKS";
                }
                else if (play.Kind == PlayKind.Run)
                {
                    score += 14f;
                    reason = "BURN CLOCK";
                }
                else
                {
                    score -= 6f;
                }
            }
            else if (play.Kind == PlayKind.Run)
            {
                score += IsOutsideRun(play) ? 24f : 36f;
                reason = "BURN CLOCK";
            }
            else
            {
                score -= 8f;
            }
        }
        else if (situation.Down >= 3 && situation.DistanceBucket == DistanceBucket.Long)
        {
            if (play.Kind == PlayKind.Pass &&
                meta.MaxRouteDepthMeters >= MathF.Min(16f, situation.YardsToGain * 0.9144f))
            {
                score += 36f;
                reason = "PAST THE STICKS";
            }
            else if (play.Id.Contains("screen", StringComparison.OrdinalIgnoreCase))
            {
                score += 26f;
                reason = "LONG-YARDAGE SCREEN";
            }
            else if (play.Kind == PlayKind.Run)
            {
                score -= 10f;
            }
        }
        else if (situation.DistanceBucket == DistanceBucket.Short)
        {
            if (IsSneak(play))
            {
                score += 38f;
                reason = "QB SNEAK";
            }
            else if (play.Kind == PlayKind.Run && !IsOutsideRun(play))
            {
                score += 28f;
                reason = "SHORT YARDAGE";
            }
            else if (play.Kind == PlayKind.Pass && meta.MaxRouteDepthMeters <= 11f)
            {
                score += 20f;
                reason = "QUICK HIT";
            }
        }
        else
        {
            score += play.Kind == PlayKind.Pass
                ? tendencies.PassRate * 16f
                : (1f - tendencies.PassRate) * 16f;
            if (play.Kind == PlayKind.Pass && meta.MaxRouteDepthMeters >= 18f)
            {
                score += tendencies.DeepShotRate * 14f;
                reason = "SHOT PLAY";
            }
            else if (play.Id.Contains("slants", StringComparison.OrdinalIgnoreCase) ||
                     play.Id.Contains("mesh", StringComparison.OrdinalIgnoreCase) ||
                     play.Id.Contains("curl", StringComparison.OrdinalIgnoreCase))
            {
                score += 8f;
                reason = "HIGH PERCENTAGE";
            }
            else if (play.Id.Contains("inside-zone", StringComparison.OrdinalIgnoreCase) ||
                     play.Id.Contains("power", StringComparison.OrdinalIgnoreCase) ||
                     play.Id.Contains("iso", StringComparison.OrdinalIgnoreCase))
            {
                score += 8f;
                reason = "EARLY DOWN RUN";
            }
        }

        // Goal-line specialty plays are weaker in the open field, but a short-yardage sneak is the exception.
        bool shortSneak = situation.DistanceBucket == DistanceBucket.Short && IsSneak(play);
        if (!situation.IsRedZone && !shortSneak &&
            play.Id.Contains("goal-line", StringComparison.OrdinalIgnoreCase))
        {
            score -= 18f;
        }

        return (score, string.Create(CultureInfo.InvariantCulture, $"{tag} · {reason}"));
    }

    private static (float Score, string Reason) ScoreDefenseSuggestion(
        PlayDefinition play, PlayMetadata meta, GameSituationAssessment situation, CoachingTendencies tendencies)
    {
        string tag = DefenseSuggestionTag(situation);
        float score = 10f;
        string reason = meta.ConceptBadge;

        if (situation.IsPreventDefenseSituation)
        {
            if (meta.IsPrevent)
            {
                score += 60f;
                reason = "PREVENT DEEP";
            }
            else if (meta.FormationGroup == "Dime" && !meta.IsBlitz)
            {
                score += 38f;
                reason = "DIME DEEP SHELL";
            }
            else if (meta.FormationGroup == "Goal Line")
            {
                score -= 25f;
            }
        }
        else if (situation.IsGoalLine || (situation.Down >= 3 && situation.DistanceBucket == DistanceBucket.Short))
        {
            if (meta.FormationGroup == "Goal Line")
            {
                score += 50f;
                reason = "STUFF THE BOX";
            }
            else if (meta.IsManCoverage)
            {
                score += 26f;
                reason = "TIGHT MAN";
            }
            else if (meta.IsPrevent)
            {
                score -= 30f;
            }
        }
        else if (situation.Down >= 3 && situation.DistanceBucket == DistanceBucket.Long)
        {
            if (meta.FormationGroup == "Dime")
            {
                score += 36f;
                reason = "DIME SHELL";
            }
            else if (meta.IsMatchCoverage || meta.IsZoneCoverage)
            {
                score += 24f;
                reason = "PASS COVERAGE";
            }

            if (meta.IsBlitz)
            {
                score += 12f + tendencies.BlitzRate * 20f;
                reason = "PRESSURE";
            }

            if (meta.FormationGroup == "Goal Line")
            {
                score -= 20f;
            }
        }
        else
        {
            if (meta.FormationGroup is "Base" or "Nickel")
            {
                score += 20f;
                reason = meta.IsMatchCoverage ? "MATCH SHELL" : meta.IsZoneCoverage ? "BALANCED ZONE" : "MAN LOOK";
            }

            if (meta.IsBlitz)
            {
                score += (tendencies.BlitzRate - 0.25f) * 35f;
                reason = "PRESSURE";
            }

            if (meta.IsPrevent)
            {
                score -= 20f;
            }

            if (meta.FormationGroup == "Goal Line")
            {
                score -= 14f;
            }
        }

        return (score, string.Create(CultureInfo.InvariantCulture, $"{tag} · {reason}"));
    }

    private static KickerAttributes? FindKicker(TeamDefinition teamDef)
    {
        KickerAttributes? kicker = null;
        int bestDepth = int.MaxValue;
        foreach (RosterPlayerDefinition player in teamDef.Roster)
        {
            if (player.Kicker is { } candidate && player.DepthOrder < bestDepth)
            {
                kicker = candidate;
                bestDepth = player.DepthOrder;
            }
        }

        return kicker;
    }

    private static bool IsPlayId(PlayDefinition play, string id) =>
        string.Equals(play.Id, id, StringComparison.OrdinalIgnoreCase);

    private static bool IsSneak(PlayDefinition play) =>
        play.Id.Contains("sneak", StringComparison.OrdinalIgnoreCase);

    private static bool IsOutsideRun(PlayDefinition play) =>
        play.Id.Contains("outside", StringComparison.OrdinalIgnoreCase) ||
        play.Id.Contains("sweep", StringComparison.OrdinalIgnoreCase) ||
        play.Id.Contains("toss", StringComparison.OrdinalIgnoreCase) ||
        play.Id.Contains("end-around", StringComparison.OrdinalIgnoreCase);

    private static string SuggestionTag(GameSituationAssessment situation)
    {
        if (situation.IsEndOfHalf || situation.IsProtectingLead)
        {
            string clock = string.Create(CultureInfo.InvariantCulture,
                $"{PeriodClock(situation)} · {MarginLabel(situation.ScoreDifferential)}");
            return situation.Down == 4
                ? string.Create(CultureInfo.InvariantCulture, $"{FormatDownDistance(situation)} · {clock}")
                : clock;
        }

        return FormatDownDistance(situation);
    }

    private static string DefenseSuggestionTag(GameSituationAssessment situation)
    {
        if (situation.IsPreventDefenseSituation && situation.ScoreDifferential > 0)
        {
            return string.Create(CultureInfo.InvariantCulture,
                $"{PeriodClock(situation)} · {MarginLabel(situation.ScoreDifferential)}");
        }

        if (situation.IsGoalLine)
        {
            return "GOAL LINE";
        }

        return situation.IsRedZone
            ? string.Create(CultureInfo.InvariantCulture, $"{FormatDownDistance(situation)} · RED ZONE")
            : FormatDownDistance(situation);
    }

    private static string FourthDownTag(GameSituationAssessment situation)
    {
        string down = FormatDownDistance(situation);
        bool late = (situation.Quarter >= 4 || situation.IsOvertime) &&
            situation.QuarterSecondsRemaining <= 300f;
        return situation.IsEndOfHalf || situation.IsProtectingLead || late
            ? string.Create(CultureInfo.InvariantCulture,
                $"{down} · {PeriodClock(situation)} · {MarginLabel(situation.ScoreDifferential)}")
            : down;
    }

    private static string FourthDownGoLabel(GameSituationAssessment situation)
    {
        string reason = situation.FourthDownReason;
        if (reason.Contains("need-td", StringComparison.Ordinal))
        {
            return "GO · NEED TD";
        }

        if (reason.Contains("seal-win", StringComparison.Ordinal))
        {
            return "GO · SEAL WIN";
        }

        if (reason.Contains("hail-mary", StringComparison.Ordinal))
        {
            return "GO · HAIL MARY";
        }

        if (reason.Contains("walkoff-go", StringComparison.Ordinal))
        {
            return "GO · WIN NOW";
        }

        if (reason.Contains("two-score", StringComparison.Ordinal))
        {
            return "GO · TWO SCORES";
        }

        if (reason.Contains("out-of-fg-range", StringComparison.Ordinal))
        {
            return "GO · OUT OF RANGE";
        }

        return "GO FOR IT";
    }

    private static string FourthDownRationale(GameSituationAssessment situation) =>
        situation.FourthDownReason switch
        {
            "ev-fg" => "expected points favor the kick",
            "half-ending-fg" => "points before halftime",
            "late-trailing-fg-ties-or-leads" => "the kick ties or takes the lead",
            "late-trailing-two-score-fg" => "the kick keeps two scores in reach",
            "ev-punt" => "expected points favor field position",
            "late-trailing-punt-with-timeouts" => "punt to keep timeouts and field position",
            "ev-go" => "expected points favor going for it",
            "late-trailing-go-need-td" => "a field goal does not help; need a touchdown",
            "late-trailing-go-out-of-fg-range" => "outside field-goal range; keep the drive alive",
            "late-trailing-two-score-go" => "need to score before the clock runs out",
            "late-trailing-multi-score-go" => "need multiple scores; keep the drive alive",
            "late-tied-walkoff-fg" => "a walk-off field goal wins it",
            "late-tied-walkoff-go" => "a first down wins it",
            "late-leading-seal-win-go" => "a first down seals the win",
            "half-ending-hail-mary-go" => "only a Hail Mary can score before halftime",
            _ => "situational recommendation"
        };

    private static string FormatDownDistance(GameSituationAssessment situation)
    {
        string ordinal = situation.Down switch
        {
            1 => "1ST",
            2 => "2ND",
            3 => "3RD",
            _ => "4TH"
        };
        int distance = Math.Max(1, (int)MathF.Round(situation.YardsToGain));
        return string.Create(CultureInfo.InvariantCulture, $"{ordinal} & {distance}");
    }

    private static string PeriodClock(GameSituationAssessment situation)
    {
        string period = situation.IsOvertime
            ? "OT"
            : string.Create(CultureInfo.InvariantCulture, $"Q{situation.Quarter}");
        int seconds = Math.Max(0, (int)MathF.Ceiling(situation.QuarterSecondsRemaining));
        return string.Create(CultureInfo.InvariantCulture, $"{period} {seconds / 60}:{seconds % 60:00}");
    }

    private static string MarginLabel(int differential) => differential switch
    {
        > 0 => string.Create(CultureInfo.InvariantCulture, $"+{differential}"),
        < 0 => differential.ToString(CultureInfo.InvariantCulture),
        _ => "TIED"
    };

    private static PlayCallerCardItem ToPlayCard(PlayDefinition play, PlayMetadata meta, string? coachReason) => new(
        Key: play.Id,
        ActionKind: meta.IsOffense ? PlayCardActionKind.OffensePlay : PlayCardActionKind.DefensePlay,
        Title: meta.DisplayName,
        FormationLabel: $"{meta.FormationLabel} · {meta.PersonnelLabel}",
        ConceptBadge: meta.ConceptBadge,
        DetailSummary: meta.AssignmentSummary,
        CoachReason: coachReason,
        Play: play,
        Metadata: meta);

    internal static PlayCallerCardItem CreateFieldGoalCard(DownDistanceState down, string? coachReason)
    {
        int fgYards = ExhibitionPlayCallerUi.EstimateFieldGoalYards(down);
        return new PlayCallerCardItem(
            Key: "st-field-goal",
            ActionKind: PlayCardActionKind.SpecialTeamsKick,
            Title: string.Create(CultureInfo.InvariantCulture, $"Field Goal ({fgYards} yd)"),
            FormationLabel: "Field Goal Unit",
            ConceptBadge: "SPECIAL TEAMS",
            DetailSummary: string.Create(CultureInfo.InvariantCulture, $"Attempt {fgYards}-yard place kick for 3 pts"),
            CoachReason: coachReason,
            Play: null,
            Metadata: null,
            KickKind: KickKind.FieldGoal);
    }

    internal static PlayCallerCardItem CreatePuntCard(string? coachReason) => new(
        Key: "st-punt",
        ActionKind: PlayCardActionKind.SpecialTeamsKick,
        Title: "Standard Punt",
        FormationLabel: "Punt Protection",
        ConceptBadge: "SPECIAL TEAMS",
        DetailSummary: "Pin opponent deep and flip field position",
        CoachReason: coachReason,
        Play: null,
        Metadata: null,
        KickKind: KickKind.Punt);

    private static string FormatIdFallback(string playId)
    {
        string[] parts = playId.Split('-', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            parts[i] = part.Equals("qb", StringComparison.OrdinalIgnoreCase)
                ? "QB"
                : char.ToUpperInvariant(part[0]) + part[1..];
        }

        return string.Join(' ', parts);
    }
}
