// SPDX-License-Identifier: GPL-3.0-only

using OpenGridiron.Contracts;
using FieldPoint = System.Numerics.Vector3;
using FieldVector = System.Numerics.Vector2;

namespace OpenGridiron.Client;

/// <summary>What the play was about, for the men who have just played it. Read from committed facts; the setup has the rest.</summary>
/// <param name="Down">0 when the down does not matter.</param>
/// <param name="ToGo">Yards short of the line to gain at the whistle; negative past it.</param>
/// <param name="Weight">0..1: how much the play mattered, from the score, the clock and the down.</param>
/// <param name="Brief">The offense is hurrying, or the clock is: nods, not speeches.</param>
internal sealed record AfterPlayStory(int Down, float ToGo, float Weight, bool Brief)
{
    public PlayerId? Passer { get; init; }
    public PlayerId? Tackler { get; init; }
    public bool Sacked { get; init; }
    public bool Dropped { get; init; }
    /// <summary>The pass was nowhere near him.</summary>
    public bool Uncatchable { get; init; }
    /// <summary>The defender had both hands on it.</summary>
    public bool NearPick { get; init; }
    public PlayerId? Fumbler { get; init; }
    /// <summary>The coverage man whose receiver was open, and the blocker whose man got home.</summary>
    public PlayerId? Beaten { get; init; }
    public PlayerId? MissedBlock { get; init; }
    public bool BallInLeftArm { get; init; }
    /// <summary>By slot: position label, how tired he is (0 fresh), and a number that is his for the whole game.</summary>
    public IReadOnlyDictionary<PlayerId, AfterPlayMan> Men { get; init; } = new Dictionary<PlayerId, AfterPlayMan>();
}

/// <param name="Last">What he did the last time he did anything.</param>
internal readonly record struct AfterPlayMan(string Role, float Tired, int Character, string? Last = null);

/// <summary>
/// How a man tends to carry himself between plays. Only what is drawn: nothing in the simulation knows about it. Each player
/// has one for the whole game, from his place on the roster.
/// </summary>
internal readonly record struct Temper(string Name, float Celebrates, float Frustrates, float Together, float Intensity)
{
    private static readonly Temper[] Profiles =
    [
        new("Reserved", 0.35f, 0.30f, 0.50f, 0.10f), new("Composed", 0.55f, 0.25f, 0.65f, 0.35f), new("Energetic", 0.90f, 0.60f, 0.85f, 0.80f),
        new("Expressive", 1.00f, 0.90f, 0.60f, 1.00f), new("VocalLeader", 0.70f, 0.40f, 1.00f, 0.65f), new("TeamOriented", 0.60f, 0.35f, 1.00f, 0.45f)
    ];

    /// <summary>Everybody has this one, for looking at it (<c>--temper</c>). Null in a game.</summary>
    public static string? Only { get; set; }

    public static Temper Of(int character) => Only is { } name ? Profiles.First(temper => temper.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) : Profiles[(int)(AfterPlayChoreography.Hash01(0x54454D50UL, character, 1) * Profiles.Length)];
}

/// <summary>
/// Who does what about it. First everybody has to be on his feet; then at most a few men show anything, chosen by what they
/// had to do with the play and by what they are like; two of them may meet over it; and the rest pull a glove on and walk.
/// </summary>
internal sealed partial class AfterPlayChoreography
{
    /// <summary>A helped man is on his feet by then; without one the ordinary cap holds.</summary>
    public const float MaxHelpedSeconds = 3.3f;
    private const float RestSeconds = 0.65f;
    internal const float HelpPlaybackScale = 1.1f;
    private const float LatestHelp = 1.75f;

    /// <summary>Metres between two men in each of the clips for a pair (postplay.py), and the pair of hands that meet.</summary>
    internal static readonly IReadOnlyDictionary<string, float> Meetings = new Dictionary<string, float>(StringComparer.Ordinal)
    {
        ["TeammateHandSlap"] = 1.04f,
        ["TeammateLowFive"] = 1.04f,
        ["TeammateHighFive"] = 1.00f,
        ["TeammateShoulderBump"] = 0.86f,
        ["TeammateHelmetTap"] = 0.74f,
        ["TeammateBackPat"] = 0.72f,
        ["TeammateEncouragement"] = 0.76f,
        ["TeammateCelebrateTogether"] = 0.98f,
        ["TeammateHelpUpProne"] = 1.25f,
        ["TeammateHelpUpSeated"] = 1.30f,
        ["TeammateHelpUpKneeling"] = 1.15f
    };

    /// <summary>Frames at 60 a second, as authored.</summary>
    internal static readonly IReadOnlyDictionary<string, int> Frames = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["AdjustGloves"] = 96,
        ["AdjustHelmet"] = 72,
        ["AdjustShoulderPads"] = 78,
        ["BrushOffJersey"] = 74,
        ["CatchBreath"] = 120,
        ["CommunicateAssignment"] = 92,
        ["CoverageBeatenFrustration"] = 82,
        ["DefensiveHeadNod"] = 46,
        ["DefensiveHype"] = 92,
        ["DefensiveStopSignal"] = 62,
        ["FirstDownArmSweep"] = 80,
        ["FirstDownBallPoint"] = 74,
        ["FirstDownChestTap"] = 58,
        ["FirstDownGetUpSignal"] = 96,
        ["FirstDownNod"] = 40,
        ["FirstDownPoint"] = 72,
        ["FourthDownStop"] = 108,
        ["FumbleFrustration"] = 98,
        ["HandsOnHips"] = 150,
        ["HandsOnKnees"] = 132,
        ["LinemanMissedBlock"] = 92,
        ["LookToSideline"] = 76,
        ["MissedInterceptionFrustration"] = 96,
        ["PassBreakupChestTap"] = 50,
        ["PassBreakupFingerWag"] = 76,
        ["PassBreakupIncompleteSignal"] = 66,
        ["PassBreakupPoint"] = 58,
        ["PassBreakupRecovery"] = 44,
        ["PassBreakupTeammateReaction"] = 60,
        ["PointToTeammate"] = 52,
        ["QBCommunicateReceiver"] = 104,
        ["QBEncourageTeammate"] = 64,
        ["QBIncompleteReaction"] = 54,
        ["QBMissedThrowReaction"] = 78,
        ["QBPressureFrustration"] = 84,
        ["QuickGetUp"] = 50,
        ["ReceiverDropFrustration"] = 92,
        ["ReceiverHandsUp"] = 60,
        ["ReceiverHeadShake"] = 54,
        ["ReceiverLookBack"] = 58,
        ["ReceiverMissedCatch"] = 66,
        ["ReceiverSelfTap"] = 50,
        ["RunnerStoppedShort"] = 100,
        ["SackChestPound"] = 84,
        ["SackFlex"] = 92,
        ["SackGetUpCelebrate"] = 104,
        ["SackPointDown"] = 66,
        ["SackTeamGesture"] = 74,
        ["ShakeOutArms"] = 70,
        ["SlowGetUp"] = 132,
        ["TackleForLossReaction"] = 58,
        ["TurnAndReset"] = 48,
        ["TurnoverDisappointment"] = 104,
        ["RollToKneel"] = 66,
        ["TeammateBackPat"] = 60,
        ["TeammateCelebrateTogether"] = 96,
        ["TeammateEncouragement"] = 104,
        ["TeammateHandSlap"] = 46,
        ["TeammateHelmetTap"] = 56,
        ["TeammateHelpUpKneeling"] = 84,
        ["TeammateHelpUpProne"] = 88,
        ["TeammateHelpUpSeated"] = 88,
        ["TeammateHighFive"] = 58,
        ["TeammateLowFive"] = 48,
        ["TeammateShoulderBump"] = 60
    };

    // The mirror image does not exist for these: they use both hands alike.
    private static readonly HashSet<string> TwoSided = new(StringComparer.Ordinal)
    {
        "AdjustGloves", "AdjustShoulderPads", "DefensiveHype", "DefensiveStopSignal", "FirstDownNod", "FumbleFrustration", "HandsOnHips", "HandsOnKnees",
        "MissedInterceptionFrustration", "PassBreakupIncompleteSignal", "QBIncompleteReaction", "ReceiverDropFrustration", "ReceiverHandsUp",
        "ReceiverHeadShake", "ReceiverMissedCatch", "SackChestPound", "SackFlex", "ShakeOutArms"
    };

    private readonly Dictionary<PlayerId, string> _shown = [];
    private (Track Down, Track Helper)? _help;
    private AfterPlayStory _story = null!;
    private AfterPlaySetup _setup = null!;

    /// <summary>What each man who did anything did, so that he does something else the next time.</summary>
    public IReadOnlyDictionary<PlayerId, string> Shown => _shown;

    private void PlanStory(AfterPlaySetup setup, AfterPlayStory story)
    {
        (_setup, _story) = (setup, story);
        switch (setup.Outcome)
        {
            case AfterPlayOutcome.Touchdown or AfterPlayOutcome.Safety:
                AfterScore();
                break;
            case AfterPlayOutcome.Incomplete:
                AfterIncompletion();
                break;
            default:
                if (setup.Interception || setup.PossessionChanged)
                {
                    AfterTurnover();
                }
                else
                {
                    AfterTackle();
                }

                break;
        }

        PlanRises();
        PlanWalk();
    }

    // ---- By outcome ----

    private void AfterScore()
    {
        PlanScore(_setup);
        if (Man(_story.Beaten) is { } beaten && OnOffense(beaten.Whistle.PlayerId) != _setup.OffenseScored && !beaten.Walks)
        {
            beaten.Reaction = AfterPlayReaction.None;
            Act(beaten, "CoverageBeatenFrustration", 0.1f);
        }

        if (_story.Brief)
        {
            return;
        }

        // Away from the crowd round the scorer two others find each other.
        Track[] free = [.. _tracks.Where(track => OnOffense(track.Whistle.PlayerId) == _setup.OffenseScored && !track.Acts && track.GetUpAt < 0 &&
            track.Whistle.PlayerId != _setup.BallCarrier)];
        foreach (Track one in free)
        {
            if (Nearest(one, free, 6f) is { } other && Meet(one, other, "TeammateCelebrateTogether", latest: 4.6f))
            {
                break;
            }
        }
    }

    private void AfterTurnover()
    {
        PlanTurnover(_setup);
        if (Man(_story.Fumbler) is { } fumbler && OnOffense(fumbler.Whistle.PlayerId) == _setup.PossessionChanged)
        {
            fumbler.Reaction = AfterPlayReaction.None;
            Act(fumbler, "FumbleFrustration", 0.15f);
            if (!_story.Brief && Mate(fumbler, 6f) is { } friend && Want(friend, 0.4f + 0.5f * TemperOf(friend).Together, 77))
            {
                Meet(friend, fumbler, "TeammateEncouragement");
            }
        }

        Track? passer = _setup.Interception ? Man(_story.Passer) : null;
        if (passer is not null && Want(passer, 0.75f, 31))
        {
            passer.Reaction = AfterPlayReaction.None;
            Act(passer, Pick(passer, 32, "QBMissedThrowReaction", "TurnoverDisappointment"), 0.2f);
        }

        foreach (Track track in _tracks)
        {
            if (track.Reaction == AfterPlayReaction.Dejected)
            {
                // One of them stands and looks at it; the rest hang their heads.
                track.Reaction = AfterPlayReaction.None;
                Act(track, "TurnoverDisappointment", 0.18f);
                break;
            }
        }
    }

    private void AfterIncompletion()
    {
        Track? receiver = Man(_setup.IntendedReceiver), breaker = Man(_setup.PassDefender), passer = Man(_story.Passer);
        bool stop = _story.Down >= 4, third = _story.Down == 3;
        if (breaker is not null && !OnOffense(breaker.Whistle.PlayerId))
        {
            Temper temper = TemperOf(breaker);
            if (_story.NearPick)
            {
                Act(breaker, "MissedInterceptionFrustration", 0.1f);
            }
            else if (Want(breaker, (stop || third ? 0.95f : 0.35f + 0.5f * temper.Celebrates) * (0.7f + 0.3f * _story.Weight), 33))
            {
                Act(breaker, stop && temper.Intensity > 0.3f ? "FourthDownStop" : Pick(breaker, 34, "PassBreakupChestTap", "PassBreakupPoint", "PassBreakupIncompleteSignal", "PassBreakupFingerWag"), 0.1f);
            }
            else if (breaker.GetUpAt < 0)
            {
                Act(breaker, "PassBreakupRecovery", 0f);
            }

            if (Mate(breaker, 8f) is { } friend && Want(friend, 0.25f + 0.35f * TemperOf(friend).Together, 35))
            {
                if (_story.Brief || breaker.GetUpAt >= 0 || !Meet(friend, breaker, Pick(friend, 36, "TeammateHandSlap", "TeammateLowFive")))
                {
                    Act(friend, "PassBreakupTeammateReaction", 0.35f, toward: breaker);
                }
            }
        }

        if (receiver is not null && OnOffense(receiver.Whistle.PlayerId))
        {
            Temper temper = TemperOf(receiver);
            if (_story.Dropped && Want(receiver, 0.55f + 0.4f * temper.Frustrates, 37))
            {
                Act(receiver, Pick(receiver, 38, "ReceiverSelfTap", "ReceiverHeadShake", "ReceiverDropFrustration"), 0.12f);
            }
            else if (_story.Uncatchable && Want(receiver, 0.25f + 0.4f * temper.Frustrates, 39))
            {
                Act(receiver, Pick(receiver, 40, "ReceiverLookBack", "ReceiverHandsUp"), 0.15f, toward: passer);
            }
            else if (!_story.Dropped && !_story.Uncatchable && Want(receiver, 0.2f + 0.4f * temper.Frustrates, 41))
            {
                Act(receiver, Pick(receiver, 42, "ReceiverHeadShake", "ReceiverMissedCatch"), 0.12f);
            }

            if (_story.Dropped && !_story.Brief && Mate(receiver, 8f) is { } friend && Want(friend, 0.4f + 0.5f * TemperOf(friend).Together, 76))
            {
                Meet(friend, receiver, "TeammateEncouragement");
            }
        }

        if (passer is not null && Want(passer, 0.6f, 43))
        {
            Temper temper = TemperOf(passer);
            string says = stop ? "TurnoverDisappointment"
                : _story.Dropped ? temper.Together > 0.6f ? "QBEncourageTeammate" : "QBIncompleteReaction"
                : _story.Uncatchable ? Pick(passer, 44, "QBMissedThrowReaction", "QBCommunicateReceiver")
                : Pick(passer, 44, "QBIncompleteReaction", "QBCommunicateReceiver");
            Act(passer, says, 0.25f, toward: says is "QBEncourageTeammate" or "QBCommunicateReceiver" ? receiver : null);
        }

        if (_story.Beaten is not null && (_story.Dropped || _story.Uncatchable) && Man(_story.Beaten) is { Acts: false } beaten && Want(beaten, 0.15f + 0.5f * TemperOf(beaten).Frustrates, 45))
        {
            Act(beaten, "CoverageBeatenFrustration", 0.2f);
        }

        if (stop)
        {
            Hype(breaker, 2);
        }
    }

    private void AfterTackle()
    {
        Track? carrier = Man(_setup.BallCarrier), tackler = Man(_story.Tackler);
        bool offenseHasIt = carrier is not null && OnOffense(carrier.Whistle.PlayerId);
        bool stopped = _story.Down >= 4 && !_setup.FirstDown, held = _story.Down == 3 && !_setup.FirstDown;
        bool lost = !_story.Sacked && _setup.YardsGained < -0.5f;
        if (carrier is null || !offenseHasIt)
        {
            return;
        }

        if (_story.Sacked)
        {
            AfterSack(carrier, tackler, stopped || held);
        }
        else if (stopped)
        {
            if (tackler is not null)
            {
                Act(tackler, TemperOf(tackler).Intensity > 0.3f ? "FourthDownStop" : "DefensiveStopSignal", 0.1f);
            }

            Hype(tackler, 2);
            StopShort(carrier);
            if (Man(_story.Passer) is { } passer && passer != carrier && Want(passer, 0.6f, 46))
            {
                Act(passer, "TurnoverDisappointment", 0.3f);
            }
        }
        else if (_setup.FirstDown)
        {
            Moved(carrier);
        }
        else
        {
            if (tackler is not null)
            {
                Temper temper = TemperOf(tackler);
                if (lost && Want(tackler, 0.25f + 0.55f * temper.Celebrates, 47))
                {
                    Act(tackler, "TackleForLossReaction", 0.1f);
                }
                else if (held && Want(tackler, 0.2f + 0.6f * temper.Celebrates, 48))
                {
                    Act(tackler, "DefensiveStopSignal", 0.1f);
                }
                else if (!lost && !held && Want(tackler, 0.10f + 0.12f * temper.Celebrates, 49))
                {
                    Act(tackler, "DefensiveHeadNod", 0.1f);
                }
            }

            if (held && _story.ToGo is > 0f and < 2.5f && Want(carrier, 0.45f, 50))
            {
                StopShort(carrier);
            }
        }

        if (_setup.YardsGained >= 20f && Man(_story.Beaten) is { Acts: false } beaten && Want(beaten, 0.35f + 0.5f * TemperOf(beaten).Frustrates, 51))
        {
            Act(beaten, "CoverageBeatenFrustration", 0.25f);
        }

        if (!_story.Brief && !carrier.Rises && !PlanHelp(carrier, 0.35f + 0.4f * _story.Weight) && !_story.Sacked)
        {
            if (_setup.FirstDown || _setup.YardsGained >= 15f)
            {
                Greet(carrier);
            }
            else if (tackler is { GetUpAt: >= 0f, Rises: false })
            {
                PlanHelp(tackler, 0.3f);
            }
        }
    }

    private void AfterSack(Track passer, Track? sacker, bool matters)
    {
        // Somebody is there before he has thought of anything to do.
        bool met = sacker is not null && !_story.Brief && Mate(sacker, 6.5f) is { } first && Want(first, 0.5f * TemperOf(first).Together, 78) &&
            Meet(first, sacker, Pick(first, 56, "TeammateHelmetTap", "TeammateLowFive", "TeammateHighFive", "TeammateShoulderBump"));
        if (sacker is not null && !met)
        {
            Temper temper = TemperOf(sacker);
            if (sacker.GetUpAt >= 0f && !_story.Brief && Want(sacker, matters ? 0.75f * temper.Intensity + 0.15f : 0.4f * temper.Intensity, 52))
            {
                RiseWith(sacker, "SackGetUpCelebrate", 1f);
            }
            else if (matters || Want(sacker, 0.35f + 0.55f * temper.Celebrates, 53))
            {
                Act(sacker, Pick(sacker, 54, "DefensiveHeadNod", "SackPointDown", "SackChestPound", "SackFlex"), 0.1f);
            }

            if (Mate(sacker, 6.5f) is { } friend && Want(friend, matters ? 0.9f : 0.5f * TemperOf(friend).Together, 55))
            {
                Act(friend, matters && _story.Down >= 4 ? "DefensiveHype" : "SackTeamGesture", 0.3f, toward: sacker);
            }
        }

        if (Man(_story.MissedBlock) is { Acts: false, GetUpAt: < 0f } blocker && Want(blocker, 0.35f + 0.4f * TemperOf(blocker).Frustrates, 57))
        {
            Act(blocker, "LinemanMissedBlock", 0.35f, toward: passer);
        }

        if (!_story.Brief && Want(passer, 0.25f + 0.5f * TemperOf(passer).Frustrates, 58))
        {
            Act(passer, "QBPressureFrustration", 0.1f);
        }
    }

    /// <summary>He has moved the chains: an arm, or less, downfield.</summary>
    private void Moved(Track carrier)
    {
        Temper temper = TemperOf(carrier);
        float wants = 0.22f + 0.42f * temper.Celebrates + (_story.Down >= 3 ? 0.18f : 0f) + (_setup.YardsGained >= 15f ? 0.15f : 0f);
        if (!Want(carrier, wants * (_story.Brief ? 0.6f : 1f), 59))
        {
            return;
        }

        float upfield = _setup.AttackSign < 0 ? MathF.PI : 0f;
        if (carrier.GetUpAt >= 0f && !_story.Brief && Hash01(_setup.Seed, carrier.Whistle.PlayerId.Value, 60) < 0.35f + 0.25f * temper.Intensity)
        {
            RiseWith(carrier, Free(carrier, "FirstDownGetUpSignal"), 1.05f);
            carrier.ReactHeading = upfield;
            (carrier.ReactAt, carrier.ReactHold) = (carrier.GetUpAt + 0.5f, 0f);
            return;
        }

        string signal = _story.Brief ? "FirstDownNod" : Pick(carrier, 61, "FirstDownNod", "FirstDownChestTap", "FirstDownBallPoint", "FirstDownPoint", "FirstDownArmSweep");
        Act(carrier, signal, 0.1f, heading: upfield);
    }

    /// <summary>A look at where the line was, from one knee, before he gets up.</summary>
    private void StopShort(Track carrier)
    {
        if (_story.Brief || carrier.GetUpAt < 0f)
        {
            Act(carrier, "ReceiverHeadShake", 0.15f);
            return;
        }

        carrier.RiseClip = "RollToKneel";
        carrier.RiseScale = 1.5f;
        const float knee = 66f / 60f / 1.5f;
        string clip = Mirror(carrier, "RunnerStoppedShort");
        carrier.RiseSeconds = knee + (Frames["RunnerStoppedShort"] - 12) / 60f;
        carrier.MoveAt = MathF.Max(carrier.MoveAt, carrier.GetUpAt + carrier.RiseSeconds + 0.1f);
        carrier.Then = (clip, knee - 0.05f);
        _shown[carrier.Whistle.PlayerId] = "RunnerStoppedShort";
    }

    private void Hype(Track? besides, int count)
    {
        FieldPoint focus = besides?.StopPoint ?? _setup.SpotMeters;
        foreach (Track track in _tracks.Where(track => track != besides && !OnOffense(track.Whistle.PlayerId) && !track.Acts && track.GetUpAt < 0f)
            .OrderBy(track => FieldVector.DistanceSquared(Flat(track.StopPoint), Flat(focus))).ThenBy(static track => track.Whistle.PlayerId.Value).Take(count))
        {
            Act(track, TemperOf(track).Intensity > 0.3f ? "DefensiveHype" : "DefensiveHeadNod", 0.2f + 0.2f * Hash01(_setup.Seed, track.Whistle.PlayerId.Value, 62));
        }
    }

    // ---- One man ----

    private Track? Man(PlayerId? player) => player is { } id && _index.TryGetValue(id, out int i) ? _tracks[i] : null;

    private AfterPlayMan Known(Track track) => _story.Men.TryGetValue(track.Whistle.PlayerId, out AfterPlayMan man) ? man
        : new AfterPlayMan("", 0f, track.Whistle.PlayerId.Value);

    private Temper TemperOf(Track track) => Temper.Of(Known(track).Character);

    private bool Want(Track track, float chance, int salt) => Hash01(_setup.Seed, track.Whistle.PlayerId.Value, salt) < chance;

    /// <summary>The options run from the quietest to the loudest; what he is like leans on which, and never the same one twice running.</summary>
    private string Pick(Track track, int salt, params string[] options)
    {
        float lean = Math.Clamp(0.6f * TemperOf(track).Intensity + 0.7f * Hash01(_setup.Seed, track.Whistle.PlayerId.Value, salt) - 0.15f, 0f, 0.999f);
        int at = (int)(lean * options.Length);
        return options[at] == Known(track).Last ? options[(at + 1) % options.Length] : options[at];
    }

    /// <summary>He is on his feet and has stopped.</summary>
    private static float Ready(Track track) => track.GetUpAt >= 0f ? track.GetUpAt + track.RiseSeconds - 0.12f : track.CoastSeconds;

    private string Mirror(Track track, string clip) =>
        !TwoSided.Contains(clip) && Hash01(_setup.Seed, track.Whistle.PlayerId.Value, 63) < 0.4f ? clip + "Left" : clip;

    /// <summary>With the ball in one arm he has the other.</summary>
    private string Free(Track track, string clip) => TwoSided.Contains(clip) ? clip
        : track.Whistle.PlayerId == _setup.BallCarrier ? _story.BallInLeftArm ? clip : clip + "Left" : Mirror(track, clip);

    private void Act(Track track, string clip, float after, Track? toward = null, float? heading = null)
    {
        if (track.Partner is not null)
        {
            // He has somebody to see.
            return;
        }

        float pace = _story.Brief ? 1.25f : 0.94f + 0.14f * Hash01(_setup.Seed, track.Whistle.PlayerId.Value, 64);
        float at = Ready(track) + after + 0.12f * Hash01(_setup.Seed, track.Whistle.PlayerId.Value, 65);
        track.ActClip = Free(track, clip);
        track.ActPace = pace;
        track.ReactAt = MathF.Max(0.05f, at);
        track.ReactHold = Frames[clip] / 60f / pace;
        // He is already on his way by the time his arm is down.
        track.MoveAt = MathF.Max(track.MoveAt, track.ReactAt + track.ReactHold * 0.75f);
        track.ReactHeading = heading ?? (toward is null ? (double?)null : Toward(track, toward));
        _shown[track.Whistle.PlayerId] = clip;
    }

    private static double Toward(Track track, Track other)
    {
        FieldVector way = Flat(other.StopPoint) - Flat(track.StopPoint);
        return Math.Atan2(way.Y, way.X);
    }

    private void RiseWith(Track track, string clip, float scale)
    {
        string named = clip.EndsWith("Left", StringComparison.Ordinal) ? clip[..^4] : clip;
        track.RiseClip = clip;
        track.RiseScale = scale;
        track.RiseSeconds = Frames[named] / 60f / scale;
        track.MoveAt = MathF.Max(track.MoveAt, track.GetUpAt + track.RiseSeconds + 0.05f);
        _shown[track.Whistle.PlayerId] = named;
    }

    // ---- Two men ----

    private Track? Mate(Track track, float within) => Nearest(track, _tracks, within);

    /// <summary>The nearest man of his side who is standing and has nothing to do yet.</summary>
    private Track? Nearest(Track track, IEnumerable<Track> among, float within)
    {
        bool offense = OnOffense(track.Whistle.PlayerId);
        Track? best = null;
        float nearest = within;
        foreach (Track other in among)
        {
            float distance = FieldVector.Distance(Flat(other.StopPoint), Flat(track.StopPoint));
            if (other != track && other.GetUpAt < 0f && !other.Acts && other.Partner is null && OnOffense(other.Whistle.PlayerId) == offense && distance < nearest)
            {
                (best, nearest) = (other, distance);
            }
        }

        return best;
    }

    /// <summary>A teammate goes over to the man with the ball; what he does when he gets there depends on the two of them.</summary>
    private void Greet(Track carrier)
    {
        if (Mate(carrier, 7f) is { } friend && Want(friend, 0.3f + 0.4f * TemperOf(friend).Together, 66) &&
            Meet(friend, carrier, Pick(friend, 67, "TeammateBackPat", "TeammateHelmetTap", "TeammateHandSlap", "TeammateLowFive", "TeammateHighFive", "TeammateShoulderBump")))
        {
            return;
        }

        if (_setup.YardsGained >= 20f)
        {
            PlanTeammateCheck(_setup, carrier, bigPlay: true, maxDistance: 15f, walkSpeed: 2.8f);
        }
    }

    /// <summary><paramref name="goes"/> walks over and the two of them do it together, or not at all if there is no time.</summary>
    private bool Meet(Track goes, Track waits, string family, float latest = MaxHelpedSeconds)
    {
        FieldVector away = Flat(goes.StopPoint) - Flat(waits.StopPoint);
        float distance = away.Length(), gap = Meetings[family], length = Frames[family] / 60f;
        FieldVector way = distance > 0.05f ? away / distance : new FieldVector(0f, 1f);
        float ready = waits.Acts ? waits.ReactAt + waits.ReactHold : Ready(waits);
        // A man on the ground has slid from where the whistle caught him: nobody sets out before he has stopped.
        bool down = waits.GetUpAt >= 0f;
        float moves = MathF.Max(goes.CoastSeconds + 0.08f, down ? RestSeconds + 0.03f : 0f), walk = Track.WalkDuration(MathF.Abs(distance - gap), 3.1f);
        float at = MathF.Max(moves + walk - 0.1f, ready + 0.05f);
        if (at + length * 0.7f > latest)
        {
            return false;
        }

        goes.Target = waits.StopPoint + new FieldPoint(way * gap, 0f);
        goes.WalkSpeed = 3.1f;
        goes.Meets = Math.Atan2(-way.Y, -way.X);
        goes.MoveAt = moves;
        waits.ReactHeading = Math.Atan2(way.Y, way.X);
        waits.MoveAt = MathF.Max(waits.MoveAt, at + length);
        if (!waits.Acts)
        {
            (waits.ReactAt, waits.ReactHold) = (at, 0f);
        }

        Pair(goes, waits, family, at, length);
        if (down)
        {
            _meets[waits.Whistle.PlayerId] = (goes, latest);
            _cues.Add(new AfterPlayCue(RestSeconds, waits.Whistle.PlayerId, AfterPlayCueKind.Rest, AfterPlayReaction.None, 0f));
        }

        return true;
    }

    private void Pair(Track one, Track two, string family, float at, float length)
    {
        (one.Partner, two.Partner) = (two.Whistle.PlayerId, one.Whistle.PlayerId);
        one.PartedAt = two.PartedAt = at + length;
        _shown[one.Whistle.PlayerId] = family;
        _cues.Add(new AfterPlayCue(at, one.Whistle.PlayerId, AfterPlayCueKind.Together, AfterPlayReaction.None, length) { Clip = family, Partner = two.Whistle.PlayerId });
        _pairedSeconds = MathF.Max(_pairedSeconds, at + length * 0.7f);
    }

    private float _pairedSeconds;
    private readonly Dictionary<PlayerId, (Track Goes, float Latest)> _meets = [];

    /// <summary>He came to rest somewhere else than he was hit: his teammate goes there instead, or it comes to nothing if that is too far.</summary>
    private void MeetWhereHeLies(PlayerId player, Track goes, FieldVector offsetMeters, float latest)
    {
        Track waits = _tracks[_index[player]];
        int at = _cues.FindIndex(cue => cue.Kind == AfterPlayCueKind.Together && cue.Partner == player);
        if (at < 0 || !float.IsFinite(offsetMeters.LengthSquared()))
        {
            return;
        }

        AfterPlayCue cue = _cues[at];
        FieldVector body = Flat(waits.StopPoint) + offsetMeters, away = Flat(goes.StopPoint) - body;
        float distance = away.Length(), gap = Meetings[cue.Clip!];
        FieldVector way = distance > 0.05f ? away / distance : new FieldVector(0f, 1f);
        goes.Target = new FieldPoint(body + way * gap, 0f);
        goes.Meets = Math.Atan2(-way.Y, -way.X);
        goes.MoveAt = MathF.Max(goes.MoveAt, ElapsedSeconds);
        waits.ReactHeading = Math.Atan2(way.Y, way.X);
        float arrives = goes.MoveAt + Track.WalkDuration(MathF.Abs(distance - gap), goes.WalkSpeed) - 0.1f, begins = MathF.Max(cue.AtSeconds, arrives);
        goes.FinalizeWalk();
        waits.FinalizeWalk();
        if (begins + cue.HoldSeconds * 0.7f > latest)
        {
            _cues.RemoveAt(at);
            goes.PartedAt = waits.PartedAt = 0f;
            _shown.Remove(goes.Whistle.PlayerId);
            return;
        }

        _cues[at] = cue with { AtSeconds = begins };
        goes.PartedAt = waits.PartedAt = begins + cue.HoldSeconds;
        waits.MoveAt = MathF.Max(waits.MoveAt, begins + cue.HoldSeconds);
        _cues.Sort(ByTime);
        SettledSeconds = MathF.Max(SettledSeconds, MathF.Min(latest, begins + cue.HoldSeconds * 0.7f + 0.1f));
    }

    /// <summary>
    /// Somebody of his own side is near enough to give him a hand. Which way he lies is not known until he has come to rest, so
    /// who stands where is settled then (<see cref="ReportRest"/>).
    /// </summary>
    private bool PlanHelp(Track down, float chance)
    {
        if (_story.Brief || _help is not null || down.GetUpAt < 0f || Mate(down, 3.6f) is not { } helper ||
            !Want(helper, chance + 0.35f * TemperOf(helper).Together, 68))
        {
            return false;
        }

        _help = (down, helper);
        helper.MoveAt = MathF.Max(helper.MoveAt, RestSeconds + 0.05f);
        _cues.Add(new AfterPlayCue(RestSeconds, down.Whistle.PlayerId, AfterPlayCueKind.Rest, AfterPlayReaction.None, 0f));
        return true;
    }

    /// <summary>
    /// He has come to rest, this far from his spot and facing that way as he gets up. If the man who meant to help him can be in
    /// front of him in time, the two of them get him up; if not he gets up by himself.
    /// </summary>
    public void ReportRest(PlayerId player, FieldVector offsetMeters, double headingRadians, string posture)
    {
        if (_meets.Remove(player, out (Track Goes, float Latest) meet))
        {
            MeetWhereHeLies(player, meet.Goes, offsetMeters, meet.Latest);
            return;
        }

        if (_help is not { } help || help.Down.Whistle.PlayerId != player || help.Down.BodyAnchored)
        {
            return;
        }

        _help = null;
        (Track down, Track helper) = help;
        string family = "TeammateHelpUp" + posture;
        if (!Meetings.TryGetValue(family, out float gap) || !float.IsFinite(offsetMeters.LengthSquared()))
        {
            return;
        }

        FieldVector body = Flat(down.Anchor) + offsetMeters, away = Flat(helper.StopPoint) - body;
        double side = Math.Atan2(away.Y, away.X), turn = FieldCoordinates.NormalizeHeadingRadians(side - headingRadians);
        // He can turn toward the hand while he is on the ground, but not right round.
        if (Math.Abs(turn) > 1.9)
        {
            return;
        }

        side = headingRadians + Math.Clamp(turn, -1.2, 1.2);
        var spot = new FieldPoint(body + new FieldVector((float)Math.Cos(side), (float)Math.Sin(side)) * gap, 0f);
        float moves = MathF.Max(ElapsedSeconds, helper.CoastSeconds + 0.03f);
        float arrives = moves + Track.WalkDuration(FieldVector.Distance(Flat(spot), Flat(helper.StopPoint)), 3.4f);
        float at = MathF.Max(down.GetUpAt, arrives - 0.25f);
        if (at > LatestHelp)
        {
            return;
        }

        (helper.Target, helper.WalkSpeed, helper.MoveAt) = (spot, 3.4f, moves);
        helper.Meets = side + Math.PI;
        helper.FinalizeWalk();
        _cues.RemoveAll(cue => cue.Player == player && cue.Kind == AfterPlayCueKind.GetUp);
        (down.GetUpAt, down.RiseSeconds) = (at, Frames[family] / 60f / HelpPlaybackScale);
        (down.ReactHeading, down.ReactAt, down.ReactHold) = (FieldCoordinates.NormalizeHeadingRadians(side), at + 0.38f, 0f);
        if (down.ActClip is not null)
        {
            // Whatever he had to say about it he says to the man who got him up.
            _cues.RemoveAll(cue => cue.Player == player && cue.Kind == AfterPlayCueKind.Act);
            down.ActClip = null;
        }

        down.MoveAt = at + down.RiseSeconds + 0.1f;
        down.FinalizeWalk();
        Pair(helper, down, family, at, down.RiseSeconds);
        _cues.Sort(ByTime);
        SettledSeconds = MathF.Max(SettledSeconds, MathF.Min(MaxHelpedSeconds, at + down.RiseSeconds + 0.05f));
    }

    // ---- Everybody else ----

    /// <summary>Some of them take their time about it, and some are up at once.</summary>
    private void PlanRises()
    {
        foreach (Track track in _tracks)
        {
            if (track.GetUpAt < 0f || track.Rises || _help?.Down == track || track.Whistle.PlayerId == _setup.BallCarrier && _setup.Outcome == AfterPlayOutcome.Touchdown)
            {
                continue;
            }

            bool tired = !_story.Brief && Known(track).Tired > 0.45f && !track.Acts && track.Partner is null;
            if (tired && Want(track, 0.6f, 69))
            {
                RiseAt(track, "SlowGetUp", 1.4f);
            }
            else if (Want(track, _story.Brief ? 0.8f : 0.4f * TemperOf(track).Intensity * (1f - Known(track).Tired), 70))
            {
                RiseAt(track, "QuickGetUp", 0.9f);
            }
        }

        void RiseAt(Track track, string clip, float scale)
        {
            float before = track.RiseSeconds;
            track.RiseClip = Mirror(track, clip);
            track.RiseScale = scale;
            track.RiseSeconds = Frames[clip] / 60f / scale;
            if (!track.Acts && track.Partner is null)
            {
                track.MoveAt += track.RiseSeconds - before;
            }
        }
    }

    /// <summary>The way back: how a man carries himself, and now and then something he does on the way.</summary>
    private void PlanWalk()
    {
        int gestures = 0, most = _story.Brief ? 2 : 6;
        foreach (Track track in _tracks.OrderBy(track => Hash01(_setup.Seed, track.Whistle.PlayerId.Value, 71)))
        {
            AfterPlayMan man = Known(track);
            int id = track.Whistle.PlayerId.Value;
            bool offense = OnOffense(track.Whistle.PlayerId);
            float free = track.PartedAt > 0f ? track.PartedAt + 0.05f : track.Acts ? track.ReactAt + track.ReactHold + 0.05f : MathF.Max(Ready(track) + 0.15f, 0.3f);
            if (_help?.Helper == track || _help?.Down == track)
            {
                continue;
            }

            string? carriage = track.WalkSpeed > 2.2f ? "JogBackToHuddle" : offense ? "WalkBackToHuddle" : "WalkToLine";
            bool idle = !track.Acts && track.Partner is null;
            if (idle && gestures < most && Gesture(track, man, offense) is { } does)
            {
                gestures++;
                bool rests = does is "HandsOnHips" or "HandsOnKnees" or "CatchBreath";
                float hold = rests ? 1.1f + 0.5f * Hash01(_setup.Seed, id, 72) : Frames[does] / 60f;
                float at = MathF.Max(free, rests ? 0f : track.MoveAt - 0.3f * Hash01(_setup.Seed, id, 73));
                _cues.Add(new AfterPlayCue(at, track.Whistle.PlayerId, AfterPlayCueKind.Act, AfterPlayReaction.None, hold) { Clip = Free(track, does) });
                _shown[track.Whistle.PlayerId] = does;
                if (rests)
                {
                    _cues.Add(new AfterPlayCue(at + hold, track.Whistle.PlayerId, AfterPlayCueKind.Act, AfterPlayReaction.None, 0f));
                    track.MoveAt = MathF.Max(track.MoveAt, at + hold);
                }

                free = at + hold;
            }

            if (Want(track, 0.65f, 74))
            {
                _cues.Add(new AfterPlayCue(MathF.Max(free, track.MoveAt + 0.15f), track.Whistle.PlayerId, AfterPlayCueKind.Carry, AfterPlayReaction.None, 9f) { Clip = carriage });
            }
        }
    }

    private string? Gesture(Track track, AfterPlayMan man, bool offense)
    {
        float roll = Hash01(_setup.Seed, track.Whistle.PlayerId.Value, 75);
        string? does = man.Tired > 0.5f && roll < 0.7f && !_story.Brief ? roll < 0.25f ? "HandsOnKnees" : roll < 0.5f ? "HandsOnHips" : "CatchBreath"
            : track.GetUpAt >= 0f ? roll < 0.4f ? "BrushOffJersey" : roll < 0.6f ? "AdjustHelmet" : null
            : man.Role switch
            {
                "QB" => roll < 0.35f ? "LookToSideline" : roll < 0.65f ? "CommunicateAssignment" : null,
                "LB" or "MLB" or "S" when roll < 0.3f => "CommunicateAssignment",
                "LB" or "MLB" or "S" when roll < 0.45f => "LookToSideline",
                "CB" or "S" when roll < 0.6f => "TurnAndReset",
                "WR" or "CB" or "TE" or "RB" or "FB" when roll < 0.4f => "AdjustGloves",
                "C" or "G" or "T" or "DT" or "DE" when roll < 0.3f => "AdjustShoulderPads",
                "C" or "G" or "T" or "DT" or "DE" when roll < 0.5f => "ShakeOutArms",
                _ => roll > 0.93f ? "PointToTeammate" : roll > 0.86f ? "AdjustHelmet" : roll > 0.80f ? "HandsOnHips" : null
            };
        return does == man.Last ? null : does;
    }
}
