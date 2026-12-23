// SPDX-License-Identifier: GPL-3.0-only

using OpenGridiron.Contracts;
using FieldPoint = System.Numerics.Vector3;
using FieldVector = System.Numerics.Vector2;

namespace OpenGridiron.Client;

/// <summary>How the play ended, as far as the after-the-whistle presentation cares.</summary>
internal enum AfterPlayOutcome
{
    Tackle,
    Incomplete,
    Touchdown,
    Safety,
    OutOfBounds,
    Other
}

/// <summary>An authored dead-ball reaction or procedural after-play ground cue.</summary>
internal enum AfterPlayReaction
{
    None,
    CelebrateScore,
    CelebrateTeam,
    CelebrateTurnover,
    Dejected,
    PileFall
}

internal enum AfterPlayCueKind
{
    GetUp,
    React,

    /// <summary>A named clip, from the hips up over whatever his legs are doing.</summary>
    Act,

    /// <summary>The same, held for as long as he walks.</summary>
    Carry,

    /// <summary>He and his partner, on one clock.</summary>
    Together,

    /// <summary>He has come to rest: somebody wants to know how he lies.</summary>
    Rest
}

/// <summary>A timed presentation cue: a downed player starts to rise, or a standing player reacts.</summary>
internal readonly record struct AfterPlayCue(float AtSeconds, PlayerId Player, AfterPlayCueKind Kind,
    AfterPlayReaction Reaction, float HoldSeconds)
{
    /// <summary>The clip, or the family of clips for a pair; null for what the kind and the reaction already say.</summary>
    public string? Clip { get; init; }
    public PlayerId? Partner { get; init; }
    public float Pace { get; init; } = 1f;
}

/// <summary>Committed facts at the whistle that seed the after-play. Nothing here is written back.</summary>
internal sealed record AfterPlaySetup(
    MatchSnapshot Whistle,
    int OffenseSlots,
    AfterPlayOutcome Outcome,
    FieldPoint SpotMeters,
    int AttackSign,
    bool PossessionChanged,
    bool FirstDown,
    float YardsGained,
    bool OffenseScored,
    PlayerId? BallCarrier,
    PlayerId? IntendedReceiver,
    PlayerId? PassDefender,
    bool Interception,
    IReadOnlyCollection<PlayerId> Grounded,
    ulong Seed,
    MatchSnapshot? Previous = null,
    TeamId? OffenseTeam = null,
    AfterPlayStory? Story = null);

/// <summary>
/// Presentation-only motion between the whistle and the huddle. Seeded from the last committed play snapshot, it
/// lets every player coast out of his committed velocity and pull up, lets downed players rise after a beat, plays
/// score and breakup reactions, and then walks everyone toward his next huddle. It is a pure function of the setup,
/// the elapsed presentation time and the resting points the renderer reports when a downed body starts to rise.
/// It never writes gameplay state and is discarded when the next committed huddle or pre-snap snapshot arrives.
/// </summary>
internal sealed partial class AfterPlayChoreography
{
    public const float GetUpSeconds = 1.3f / GetUpPlaybackScale;
    public const float GetUpPlaybackScale = 1.15f;
    /// <summary>Upper bound for the everyone-standing point, which keeps the existing between-play pace.</summary>
    public const float MaxSettleSeconds = 2.9f;
    public const float MaxTouchdownSeconds = 5.5f;
    public const float MaxCoastSeconds = 1.8f;
    private const float RiseSpacingMeters = 0.75f;
    private const float MaxRestingOffsetMeters = 4.2f;
    private const float AverageCoastDeceleration = 4.8f;
    private const float MinimumCoastSeconds = 0.45f;
    private const float WalkRampSeconds = 0.55f;
    private const float TurnSeconds = 0.6f;
    private const float MaxCommittedSpeed = 11f;
    private const float CelebrateScoreSeconds = 2.3f;
    private const float CelebrateTeamSeconds = 1.8f;
    private const float CelebrateTurnoverSeconds = 1.9f;
    private const float MinimumTeamReactionSeconds = 1.3f;
    private const float ScoreReactionDelay = 0.65f;
    private const float LongTouchdownYards = 30f;
    private const float LongTouchdownJoinDistance = 7f;
    private const int MaxPilePlayers = 4;
    private const float MaxPileCoastSeconds = 0.65f;
    private const float PileCoastDeceleration = 13f;

    private readonly Track[] _tracks;
    private readonly Dictionary<PlayerId, int> _index = [];
    private readonly List<AfterPlayCue> _cues = [];
    private readonly MatchSnapshot _whistle;
    private readonly DeadBallMotion? _deadBall;
    private readonly int _offenseSlots;
    private readonly TeamId? _offenseTeam;

    public AfterPlayChoreography(AfterPlaySetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        _whistle = setup.Whistle;
        _offenseSlots = setup.OffenseSlots;
        _offenseTeam = setup.OffenseTeam;
        IReadOnlyList<PlayerSnapshot> players = setup.Whistle.Players;
        _tracks = new Track[players.Count];
        for (int i = 0; i < players.Count; i++)
        {
            _index[players[i].PlayerId] = i;
            _tracks[i] = new Track(players[i], setup.Grounded.Contains(players[i].PlayerId));
        }

        Outcome = setup.Outcome;
        _deadBall = PlanDeadBall(setup);
        PlanPile(setup);
        PlanCoasts(setup);
        PlanGetUps(setup);
        PlanDestinations(setup);
        PlanReactions(setup);
        foreach (Track track in _tracks)
        {
            track.FinalizeWalk();
        }

        float settle = 0;
        foreach (Track track in _tracks)
        {
            if (track.InPile && !track.InitiallyGrounded)
            {
                float hold = track.GetUpAt > track.FallAt ? MathF.Max(0.45f, track.GetUpAt - track.FallAt) : 0.75f;
                _cues.Add(new AfterPlayCue(track.FallAt, track.Whistle.PlayerId, AfterPlayCueKind.React,
                    AfterPlayReaction.PileFall, hold));
            }

            if (track.GetUpAt >= 0)
            {
                _cues.Add(new AfterPlayCue(track.GetUpAt, track.Whistle.PlayerId, AfterPlayCueKind.GetUp,
                    AfterPlayReaction.None, track.RiseSeconds)
                { Clip = track.RiseClip, Pace = track.RiseScale });
                settle = MathF.Max(settle, track.GetUpAt + track.RiseSeconds);
            }

            if (track.Then is { } then)
            {
                _cues.Add(new AfterPlayCue(track.GetUpAt + then.After, track.Whistle.PlayerId, AfterPlayCueKind.Act, AfterPlayReaction.None,
                    track.RiseSeconds - then.After)
                { Clip = then.Clip });
            }

            if (track.ActClip is { } act)
            {
                _cues.Add(new AfterPlayCue(track.ReactAt, track.Whistle.PlayerId, AfterPlayCueKind.Act, AfterPlayReaction.None, track.ReactHold)
                { Clip = act, Pace = track.ActPace });
                settle = MathF.Max(settle, MathF.Min(track.ReactAt + track.ReactHold * 0.75f, (_story.Brief ? MaxSettleSeconds : MaxHelpedSeconds) - 0.1f));
            }

            if (track.Reaction != AfterPlayReaction.None)
            {
                _cues.Add(new AfterPlayCue(track.ReactAt, track.Whistle.PlayerId, AfterPlayCueKind.React,
                    track.Reaction, track.ReactHold));
                if (Outcome == AfterPlayOutcome.Touchdown &&
                    track.Reaction is AfterPlayReaction.CelebrateScore or AfterPlayReaction.CelebrateTeam
                        or AfterPlayReaction.CelebrateTurnover)
                {
                    settle = MathF.Max(settle, track.ReactAt + track.ReactHold);
                }
            }

            settle = MathF.Max(settle, MathF.Min(track.CoastSeconds, MaxCoastSeconds));
        }

        _cues.Sort(ByTime);
        float playerSettle = MathF.Min(MathF.Max(settle, _pairedSeconds) + 0.1f,
            Outcome == AfterPlayOutcome.Touchdown ? MaxTouchdownSeconds : _pairedSeconds > 0f || settle > MaxSettleSeconds ? MaxHelpedSeconds : MaxSettleSeconds);
        SettledSeconds = MathF.Max(playerSettle, _deadBall?.DurationSeconds ?? 0f);
        // Nobody starts tidying himself up with the huddle about to form: he would be cut off halfway.
        foreach (AfterPlayCue late in _cues.Where(cue => cue is { Kind: AfterPlayCueKind.Act, Clip: { } clip } && _tracks[_index[cue.Player]] is { Then: null } track &&
            track.ActClip != clip && cue.AtSeconds + cue.HoldSeconds * 0.6f > SettledSeconds).ToArray())
        {
            _cues.Remove(late);
            _shown.Remove(late.Player);
        }
    }

    public AfterPlayOutcome Outcome { get; }
    public float ElapsedSeconds { get; private set; }
    /// <summary>When the runners, reactions and any dead-ball motion are ready for the next setup.</summary>
    public float SettledSeconds { get; private set; }
    public bool Settled => ElapsedSeconds >= SettledSeconds;
    public bool HasDeadBallMotion => _deadBall is not null;
    public bool BallStillMoving => _deadBall is not null && ElapsedSeconds < _deadBall.DurationSeconds;
    public bool Skipped { get; private set; }
    public IReadOnlyList<AfterPlayCue> Cues => _cues;
    public MatchSnapshot Whistle => _whistle;

    private static int ByTime(AfterPlayCue a, AfterPlayCue b) => a.AtSeconds != b.AtSeconds ? a.AtSeconds.CompareTo(b.AtSeconds)
        : a.Player.Value != b.Player.Value ? a.Player.Value.CompareTo(b.Player.Value)
        : a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind)
        : a.Reaction.CompareTo(b.Reaction);

    /// <summary>The user skipped the dead-ball presentation; the controller moves on to the huddle.</summary>
    public void Skip() => Skipped = true;

    /// <summary>Advances presentation time and returns the cues that became due, in a stable order.</summary>
    public IReadOnlyList<AfterPlayCue> Advance(double seconds)
    {
        float from = ElapsedSeconds;
        if (Skipped || !double.IsFinite(seconds) || seconds <= 0)
        {
            return Array.Empty<AfterPlayCue>();
        }

        ElapsedSeconds = from + (float)seconds;
        List<AfterPlayCue>? due = null;
        foreach (AfterPlayCue cue in _cues)
        {
            if (cue.AtSeconds > from && cue.AtSeconds <= ElapsedSeconds)
            {
                (due ??= []).Add(cue);
            }
        }

        return due is null ? Array.Empty<AfterPlayCue>() : due;
    }

    /// <summary>
    /// Moves a downed player's anchor to where his body actually came to rest (the presentation tackle can carry a
    /// body a little past its committed spot) just before he rises, so the root lands under the body.
    /// </summary>
    public void AnchorRestingBody(PlayerId player, FieldVector offsetMeters, double? headingRadians)
    {
        if (!_index.TryGetValue(player, out int i) || _tracks[i] is not { GetUpAt: >= 0, BodyAnchored: false } track ||
            ElapsedSeconds >= track.GetUpAt + track.RiseSeconds || !float.IsFinite(offsetMeters.X) ||
            !float.IsFinite(offsetMeters.Y))
        {
            return;
        }

        track.BodyAnchored = true;
        // A tackler reaches the carrier from up to an attempt's length away and then rides him down.
        FieldVector clamped = offsetMeters.Length() > MaxRestingOffsetMeters
            ? FieldVector.Normalize(offsetMeters) * MaxRestingOffsetMeters : offsetMeters;
        track.Anchor += new FieldPoint(clamped, 0);
        foreach (Track other in _tracks)
        {
            if (other != track && other.BodyAnchored && ElapsedSeconds < other.MoveAt)
            {
                track.RiseStep += StepClear(Flat(track.StopPoint), Flat(other.StopPoint));
            }
        }

        if (headingRadians is { } heading && double.IsFinite(heading))
        {
            track.GroundHeading = FieldCoordinates.NormalizeHeadingRadians(heading);
        }

        track.FinalizeWalk();
    }

    /// <summary>
    /// The short sidestep that keeps a man from standing up inside another who rose from the same spot; zero when
    /// they already have room.
    /// </summary>
    internal static FieldVector StepClear(FieldVector at, FieldVector other)
    {
        FieldVector away = at - other;
        float distance = away.Length();
        return distance >= RiseSpacingMeters ? default
            : (distance > 0.05f ? away / distance : new FieldVector(0, 1)) * (RiseSpacingMeters - distance);
    }

    public bool IsGrounded(PlayerId player) =>
        _index.TryGetValue(player, out int i) && _tracks[i].GetUpAt >= 0 && ElapsedSeconds < _tracks[i].GetUpAt;

    public bool IsInitiallyGrounded(PlayerId player) =>
        _index.TryGetValue(player, out int i) && _tracks[i].InitiallyGrounded;

    public bool IsInPile(PlayerId player) =>
        _index.TryGetValue(player, out int i) && (_tracks[i].InitiallyGrounded || _tracks[i].InPile);

    public float FallAt(PlayerId player) =>
        _index.TryGetValue(player, out int i) && _tracks[i].InPile && !_tracks[i].InitiallyGrounded
            ? _tracks[i].FallAt
            : -1;

    public bool IsUpright(PlayerId player) =>
        _index.TryGetValue(player, out int i) &&
        (_tracks[i].GetUpAt < 0 || ElapsedSeconds >= _tracks[i].GetUpAt + _tracks[i].RiseSeconds);

    public float GetUpAt(PlayerId player) => _index.TryGetValue(player, out int i) ? _tracks[i].GetUpAt : -1;

    /// <summary>
    /// The player at whistle index <paramref name="index"/> is on his feet and walking off: past his coast, get-up
    /// and any reaction, so a presentation spacing layer may step him around others without fighting a clip.
    /// </summary>
    public bool IsWalkingOff(int index)
    {
        if (index < 0 || index >= _tracks.Length)
        {
            return false;
        }

        Track track = _tracks[index];
        float t = ElapsedSeconds;
        bool upright = track.GetUpAt < 0 || t >= track.GetUpAt + track.RiseSeconds;
        bool reacting = track.Reaction != AfterPlayReaction.None && t >= track.ReactAt &&
            t < track.ReactAt + track.ReactHold || t < track.PartedAt;
        return upright && !reacting && t >= track.MoveAt && t >= track.CoastSeconds;
    }

    public AfterPlayReaction ReactionFor(PlayerId player) =>
        _index.TryGetValue(player, out int i) ? _tracks[i].Reaction : AfterPlayReaction.None;

    /// <summary>Samples every player's presentation pose at the current elapsed time.</summary>
    public MatchSnapshot Sample() => SampleAt(ElapsedSeconds);

    public MatchSnapshot SampleAt(float seconds)
    {
        var players = new PlayerSnapshot[_tracks.Length];
        for (int i = 0; i < _tracks.Length; i++)
        {
            players[i] = _tracks[i].Sample(Math.Max(0, seconds));
        }

        PassingSnapshot? passing = _whistle.Passing;
        if (_deadBall is not null && passing is not null)
        {
            passing = passing with { Ball = _deadBall.Sample(MathF.Max(0, seconds)) };
        }

        return new MatchSnapshot(_whistle.MatchId, _whistle.Tick, players, passing, _whistle.Contact,
            _whistle.Intelligence);
    }

    private static DeadBallMotion? PlanDeadBall(AfterPlaySetup setup)
    {
        if (setup.Outcome != AfterPlayOutcome.Incomplete ||
            setup.Whistle.Passing?.Ball is not { Phase: BallPhase.Dead, Owner: null } dead ||
            setup.Previous?.Passing?.Ball is not { Phase: BallPhase.InFlight or BallPhase.Loose, Owner: null } live)
        {
            return null;
        }

        // The rulings for ball out and grounded incompletions zero velocity on the terminal frame.
        // Resume visually from the exact ruled position using the final live momentum.
        bool startsAtImpact = dead.PositionMeters.Z <= FootballProperties.Reference.RadiusMeters + 0.001f;
        return new DeadBallMotion(dead with
        {
            VelocityMetersPerSecond = live.VelocityMetersPerSecond,
            AngularVelocityRadiansPerSecond = live.AngularVelocityRadiansPerSecond
        }, startsAtImpact);
    }

    /// <summary>
    /// On tackle plays, pulls nearby involved tacklers and engaged defenders near the tackle spot into the pile
    /// deterministically so they go to the turf before staggered get-ups.
    /// </summary>
    private void PlanPile(AfterPlaySetup setup)
    {
        if (setup.Outcome != AfterPlayOutcome.Tackle)
        {
            return;
        }

        FieldPoint focus = setup.BallCarrier is { } carrierId && _index.TryGetValue(carrierId, out int carrierIndex)
            ? _tracks[carrierIndex].Whistle.PositionMeters
            : setup.SpotMeters;
        int groundedCount = _tracks.Count(static track => track.InitiallyGrounded);
        if (groundedCount >= MaxPilePlayers)
        {
            return;
        }

        ContactSnapshot? contact = setup.Whistle.Contact;
        PlayerId? lastTackler = contact?.Diagnostics?.LastTackler;
        Dictionary<PlayerId, ContactStatus>? statuses = null;
        HashSet<PlayerId>? nearEngagement = null;
        if (contact is not null)
        {
            statuses = new Dictionary<PlayerId, ContactStatus>(contact.Players.Count);
            foreach (PlayerContactSnapshot player in contact.Players)
            {
                statuses[player.Player] = player.Status;
            }

            nearEngagement = [];
            foreach (EngagementSnapshot engagement in contact.Engagements)
            {
                bool near = engagement.Blocker == setup.BallCarrier || engagement.Defender == setup.BallCarrier ||
                    (_index.TryGetValue(engagement.Blocker, out int bi) &&
                     FieldVector.DistanceSquared(Flat(_tracks[bi].Whistle.PositionMeters), Flat(focus)) <= 2.6f * 2.6f) ||
                    (_index.TryGetValue(engagement.Defender, out int di) &&
                     FieldVector.DistanceSquared(Flat(_tracks[di].Whistle.PositionMeters), Flat(focus)) <= 2.6f * 2.6f);
                if (near)
                {
                    nearEngagement.Add(engagement.Blocker);
                    nearEngagement.Add(engagement.Defender);
                }
            }
        }

        bool carrierOnOffense = setup.BallCarrier is { } bc ? OnOffense(bc) : !setup.PossessionChanged;
        var candidates = new List<(int Priority, float DistSq, Track Track)>();
        foreach (Track track in _tracks)
        {
            PlayerId id = track.Whistle.PlayerId;
            if (track.InitiallyGrounded || id == setup.BallCarrier)
            {
                continue;
            }

            float distSq = FieldVector.DistanceSquared(Flat(track.Whistle.PositionMeters), Flat(focus));
            float dist = MathF.Sqrt(distSq);
            bool defender = OnOffense(id) != carrierOnOffense;
            ContactStatus status = statuses is not null && statuses.TryGetValue(id, out ContactStatus st)
                ? st
                : ContactStatus.Open;
            bool involved = nearEngagement?.Contains(id) == true;

            int priority;
            if (defender && lastTackler == id && dist <= 3.1f)
            {
                priority = 0;
            }
            else if (defender && status is ContactStatus.Downed or ContactStatus.Wrapping or ContactStatus.Wrapped
                         or ContactStatus.Stumbled && dist <= 2.6f)
            {
                priority = 1;
            }
            else if (defender && (status == ContactStatus.Engaged || involved) && dist <= 2.35f)
            {
                priority = 2;
            }
            else if (defender && dist <= 2.15f)
            {
                priority = 3;
            }
            else if (!defender && (status == ContactStatus.Downed ||
                                   (involved && dist <= 1.75f && Hash01(setup.Seed, id.Value, 11) > 0.25f)))
            {
                priority = 4;
            }
            else
            {
                continue;
            }

            candidates.Add((priority, distSq, track));
        }

        candidates.Sort(static (a, b) => a.Priority != b.Priority ? a.Priority.CompareTo(b.Priority)
            : a.DistSq != b.DistSq ? a.DistSq.CompareTo(b.DistSq)
            : a.Track.Whistle.PlayerId.Value.CompareTo(b.Track.Whistle.PlayerId.Value));

        int order = 0;
        foreach ((_, _, Track track) in candidates)
        {
            if (groundedCount >= MaxPilePlayers)
            {
                break;
            }

            track.InPile = true;
            track.FallAt = 0.02f + 0.03f * order;
            order++;
            groundedCount++;
        }
    }

    private void PlanCoasts(AfterPlaySetup setup)
    {
        foreach (Track track in _tracks)
        {
            if (track.InitiallyGrounded)
            {
                continue;
            }

            FieldVector velocity = Flat(track.Whistle.VelocityMetersPerSecond);
            if (setup.Outcome == AfterPlayOutcome.Touchdown && setup.BallCarrier == track.Whistle.PlayerId &&
                setup.Previous?.Passing?.Ball is { Phase: BallPhase.InFlight or BallPhase.Loose } &&
                velocity.LengthSquared() < 0.09f &&
                setup.Previous.Players.FirstOrDefault(player => player.PlayerId == track.Whistle.PlayerId) is { } approach)
            {
                // A catch that scores in the same tick publishes a stopped receiver. Keep the stride that
                // led into the catch, starting at the committed scoring point.
                velocity = Flat(approach.VelocityMetersPerSecond);
            }

            float speed = velocity.Length();
            if (!float.IsFinite(speed) || speed < 0.3f)
            {
                continue;
            }

            if (speed > MaxCommittedSpeed)
            {
                velocity *= MaxCommittedSpeed / speed;
                speed = MaxCommittedSpeed;
            }

            if (track.InPile)
            {
                float pileCoast = Math.Clamp(speed / PileCoastDeceleration, 0.26f, MaxPileCoastSeconds);
                track.V0 = velocity;
                track.CoastSeconds = pileCoast;
                track.CoastHeading = Math.Atan2(velocity.Y, velocity.X);
                track.GroundHeading = track.CoastHeading;
                continue;
            }

            float jitter = 0.9f + 0.2f * Hash01(setup.Seed, track.Whistle.PlayerId.Value, 1);
            float seconds = Math.Clamp(speed / AverageCoastDeceleration * jitter, MinimumCoastSeconds, MaxCoastSeconds);

            // A pursuer pulls up short of a pile instead of coasting through a player on the turf.
            FieldVector direction = velocity / speed;
            FieldVector start = new(track.Whistle.PositionMeters.X, track.Whistle.PositionMeters.Y);
            float coast = speed * seconds * 0.5f;
            foreach (Track other in _tracks)
            {
                if ((!other.InitiallyGrounded && !other.InPile) || ReferenceEquals(other, track))
                {
                    continue;
                }

                FieldVector toOther = new FieldVector(other.Whistle.PositionMeters.X, other.Whistle.PositionMeters.Y) - start;
                float along = FieldVector.Dot(toOther, direction);
                float lateral = MathF.Abs(direction.X * toOther.Y - direction.Y * toOther.X);
                if (along > 0 && lateral < 1.1f && along - 1.3f < coast)
                {
                    coast = MathF.Max(0.35f, along - 1.3f);
                }
            }

            float minCoast = MathF.Max(MinimumCoastSeconds, speed / 18f);
            track.V0 = velocity;
            track.CoastSeconds = MathF.Max(minCoast, Math.Min(seconds, 2 * coast / speed));
            track.CoastHeading = Math.Atan2(velocity.Y, velocity.X);
        }
    }

    private void PlanGetUps(AfterPlaySetup setup)
    {
        PlayerId? carrier = setup.BallCarrier;
        FieldPoint focus = carrier is { } carrierId && _index.TryGetValue(carrierId, out int ci)
            ? _tracks[ci].Whistle.PositionMeters
            : setup.SpotMeters;

        Track? carrierTrack = null;
        var nonCarriers = new List<(int Tier, float DistSq, Track Track)>();
        foreach (Track track in _tracks)
        {
            if (!track.InitiallyGrounded && !track.InPile)
            {
                continue;
            }

            if (track.Whistle.PlayerId == carrier)
            {
                carrierTrack = track;
            }
            else
            {
                float distSq = FieldVector.DistanceSquared(Flat(track.Whistle.PositionMeters), Flat(focus));
                nonCarriers.Add((track.InitiallyGrounded ? 0 : 1, distSq, track));
            }
        }

        nonCarriers.Sort(static (a, b) => a.Tier != b.Tier ? a.Tier.CompareTo(b.Tier)
            : a.DistSq != b.DistSq ? a.DistSq.CompareTo(b.DistSq)
            : a.Track.Whistle.PlayerId.Value.CompareTo(b.Track.Whistle.PlayerId.Value));

        float maxNonCarrierGetUp = 0;
        for (int i = 0; i < nonCarriers.Count; i++)
        {
            Track track = nonCarriers[i].Track;
            float hash = Hash01(setup.Seed, track.Whistle.PlayerId.Value, 2);
            float stagger = MathF.Min(0.28f, i * 0.10f + 0.06f * hash);
            float minAfterCoast = track.CoastSeconds > 0 ? track.CoastSeconds + 0.20f : 0f;
            // The physical fall and the roll out of the pile are over by now; nobody starts up in the middle of them.
            track.GetUpAt = MathF.Max(1.12f + stagger, minAfterCoast);
            maxNonCarrierGetUp = MathF.Max(maxNonCarrierGetUp, track.GetUpAt);
        }

        if (carrierTrack is not null)
        {
            // Tacklers and pile bodies roll off first; the ball carrier rises cleanly a beat later.
            float hash = Hash01(setup.Seed, carrierTrack.Whistle.PlayerId.Value, 2);
            float minAfterCoast = carrierTrack.CoastSeconds > 0 ? carrierTrack.CoastSeconds + 0.25f : 0f;
            float afterTacklers = maxNonCarrierGetUp > 0 ? maxNonCarrierGetUp + 0.10f : 1.18f;
            carrierTrack.GetUpAt = MathF.Min(1.48f, MathF.Max(1.32f + 0.16f * hash, MathF.Max(minAfterCoast, afterTacklers)));
        }
    }

    private void PlanDestinations(AfterPlaySetup setup)
    {
        // Next huddles mirror ExhibitionHuddleTransition.Gather around the dead-ball spot. After a change of
        // possession the play's defense becomes the next offense and the attack direction flips.
        int sign = setup.AttackSign < 0 ? -1 : 1;
        int nextSign = setup.PossessionChanged ? -sign : sign;
        float spot = setup.SpotMeters.X;
        float limit = (float)FieldDimensions.Reference.EndLineXMeters - 2.5f;
        float nextOffense = Math.Clamp(spot - nextSign * 6.9f, -limit, limit);
        float nextDefense = Math.Clamp(spot + nextSign * 5.0f, -limit, limit);
        // Approximate next lateral spot (dead ball moved inside the hashes); the huddle break settles the exact one.
        float hash = FieldLayout.Reference.BallSpotHashYMeters;
        float lateral = float.IsFinite(setup.SpotMeters.Y) ? Math.Clamp(setup.SpotMeters.Y, -hash, hash) : 0f;

        var groundedTracks = _tracks.Where(static track => track.GetUpAt >= 0)
            .OrderBy(static track => track.GetUpAt)
            .ThenBy(static track => track.Whistle.PlayerId.Value)
            .ToArray();
        var pileWalkSlots = new Dictionary<PlayerId, int>(groundedTracks.Length);
        for (int i = 0; i < groundedTracks.Length; i++)
        {
            pileWalkSlots[groundedTracks[i].Whistle.PlayerId] = i;
        }

        int offenseRank = 0;
        int defenseRank = 0;
        for (int i = 0; i < _tracks.Length; i++)
        {
            Track track = _tracks[i];
            bool playOffense = OnOffense(track.Whistle.PlayerId);
            bool nextOnOffense = playOffense != setup.PossessionChanged;
            float centerX = nextOnOffense ? nextOffense : nextDefense;
            int slot = playOffense ? offenseRank++ : defenseRank++;
            float angle = slot * MathF.Tau / 11 + 0.4f * (Hash01(setup.Seed, track.Whistle.PlayerId.Value, 3) - 0.5f);
            float radius = 3.2f + 0.8f * Hash01(setup.Seed, track.Whistle.PlayerId.Value, 4);
            track.Target = new FieldPoint(centerX + radius * MathF.Cos(angle), lateral + radius * MathF.Sin(angle), 0);
            track.WalkSpeed = 1.25f + 0.45f * Hash01(setup.Seed, track.Whistle.PlayerId.Value, 5);
            float walkBeat = pileWalkSlots.TryGetValue(track.Whistle.PlayerId, out int rank)
                ? 0.08f * MathF.Min(3, rank)
                : 0f;
            track.MoveAt = track.GetUpAt >= 0
                ? track.GetUpAt + GetUpSeconds + 0.1f + walkBeat
                : track.CoastSeconds + 0.2f + 0.45f * Hash01(setup.Seed, track.Whistle.PlayerId.Value, 6);
        }
    }

    private void PlanReactions(AfterPlaySetup setup)
    {
        if (setup.Story is { } story)
        {
            PlanStory(setup, story);
            return;
        }

        switch (setup.Outcome)
        {
            case AfterPlayOutcome.Touchdown:
            case AfterPlayOutcome.Safety:
                PlanScore(setup);
                break;
            case AfterPlayOutcome.Incomplete:
                if (Standing(setup.PassDefender) is { } breakup &&
                    !OnOffense(breakup.Whistle.PlayerId))
                {
                    React(breakup, AfterPlayReaction.CelebrateTeam, breakup.CoastSeconds + 0.1f, CelebrateTeamSeconds);
                }

                if (Standing(setup.IntendedReceiver) is { } receiver &&
                    OnOffense(receiver.Whistle.PlayerId))
                {
                    React(receiver, AfterPlayReaction.Dejected, receiver.CoastSeconds + 0.15f, 1.1f);
                }

                break;
            default:
                if (setup.Interception || setup.PossessionChanged)
                {
                    PlanTurnover(setup);
                }
                else if (setup.BallCarrier is { } carrier && _index.TryGetValue(carrier, out int carrierIndex))
                {
                    if (setup.FirstDown || setup.YardsGained >= 15)
                    {
                        PlanTeammateCheck(setup, _tracks[carrierIndex], bigPlay: setup.YardsGained >= 20,
                            maxDistance: 15f, walkSpeed: 2.8f);
                    }
                    else if (setup.Outcome == AfterPlayOutcome.Tackle &&
                             _tracks.Count(static track => track.GetUpAt >= 0) >= 2)
                    {
                        // A run-play pile draws the nearest teammate over as a help-up / check-in beat.
                        PlanTeammateCheck(setup, _tracks[carrierIndex], bigPlay: false,
                            maxDistance: 8.5f, walkSpeed: 2.45f);
                    }
                }

                break;
        }
    }

    /// <summary>
    /// The scorer celebrates where he pulls up, nearby teammates jog over and join in, and the nearest players on
    /// the other side hang their heads before walking off.
    /// </summary>
    private void PlanScore(AfterPlaySetup setup)
    {
        bool scorerOnOffense = setup.OffenseScored;
        Track? scorer = setup.Outcome == AfterPlayOutcome.Touchdown && setup.BallCarrier is { } scoringPlayer &&
            _index.TryGetValue(scoringPlayer, out int scorerIndex)
                ? _tracks[scorerIndex]
                : null;
        FieldPoint focus = scorer?.StopPoint ?? setup.SpotMeters with { Z = 0 };
        if (scorer is not null)
        {
            float readyAt = scorer.GetUpAt >= 0 ? scorer.GetUpAt + GetUpSeconds : scorer.CoastSeconds + 0.05f;
            React(scorer, AfterPlayReaction.CelebrateScore, MathF.Max(readyAt, ScoreReactionDelay), CelebrateScoreSeconds);
        }

        var nearby = _tracks.Where(track => track != scorer && track.GetUpAt < 0)
            .OrderBy(track => FieldVector.DistanceSquared(Flat(track.StopPoint), Flat(focus)))
            .ThenBy(track => track.Whistle.PlayerId.Value);
        int joined = 0;
        int dejected = 0;
        foreach (Track track in nearby)
        {
            int id = track.Whistle.PlayerId.Value;
            bool scoringTeam = OnOffense(track.Whistle.PlayerId) == scorerOnOffense;
            bool withinReach = setup.YardsGained < LongTouchdownYards ||
                FieldVector.DistanceSquared(Flat(track.StopPoint), Flat(focus)) <=
                LongTouchdownJoinDistance * LongTouchdownJoinDistance;
            if (scoringTeam && scorer is not null && joined < 3 && withinReach &&
                PlanScorerApproach(setup.Seed, track, scorer, focus))
            {
                joined++;
            }
            else if (scoringTeam && scorer is null && joined < 3)
            {
                React(track, AfterPlayReaction.CelebrateTeam, track.CoastSeconds + 0.1f, CelebrateTeamSeconds);
                joined++;
            }
            else if (!scoringTeam)
            {
                if (dejected++ < 3)
                {
                    React(track, AfterPlayReaction.Dejected, track.CoastSeconds + 0.2f, 1.6f);
                }

                track.WalkSpeed = 1.05f + 0.3f * Hash01(setup.Seed, id, 9);
            }
        }
    }

    private static bool PlanScorerApproach(ulong seed, Track teammate, Track scorer, FieldPoint focus)
    {
        int id = teammate.Whistle.PlayerId.Value;
        FieldVector away = Flat(teammate.StopPoint) - Flat(focus);
        float distance = away.Length();
        float variation = Hash01(seed, id, 7);
        float ring = 1.8f + 0.7f * Hash01(seed, id, 8);
        float readyAt = MathF.Max(scorer.ReactAt + 0.15f, teammate.CoastSeconds + 0.1f + 0.2f * variation);
        float deadline = MaxTouchdownSeconds - 0.1f;
        if (distance <= ring + 0.3f)
        {
            React(teammate, AfterPlayReaction.CelebrateTeam, readyAt, CelebrateTeamSeconds);
            scorer.MoveAt = MathF.Max(scorer.MoveAt, teammate.ReactAt + teammate.ReactHold);
            return true;
        }

        // Preserve the whistle coast. Join only when the approach leaves time for the teammate's hop and fist pump.
        float angle = MathF.Atan2(away.Y, away.X) + 0.5f * (variation - 0.5f);
        FieldPoint target = focus + new FieldPoint(ring * MathF.Cos(angle), ring * MathF.Sin(angle), 0);
        float speed = 5.2f + 0.6f * variation;
        float moveAt = teammate.CoastSeconds + 0.1f;
        float travel = Track.WalkDuration(FieldVector.Distance(Flat(target), Flat(teammate.StopPoint)), speed);
        float reactAt = MathF.Max(readyAt, moveAt + travel);
        if (reactAt > deadline - MinimumTeamReactionSeconds)
        {
            return false;
        }

        teammate.Target = target;
        teammate.WalkSpeed = speed;
        teammate.MoveAt = moveAt;
        teammate.Reaction = AfterPlayReaction.CelebrateTeam;
        teammate.ReactAt = reactAt;
        teammate.ReactHold = MathF.Min(CelebrateTeamSeconds, deadline - reactAt);
        scorer.MoveAt = MathF.Max(scorer.MoveAt, reactAt + teammate.ReactHold);
        return true;
    }

    /// <summary>
    /// After a non-scoring takeaway, the recoverer/interceptor strikes a turnover pose, nearby teammates celebrate
    /// and the losing side reacts dejectedly before jogging to their huddles.
    /// </summary>
    private void PlanTurnover(AfterPlaySetup setup)
    {
        Track? recoverer = setup.BallCarrier is { } heroId && _index.TryGetValue(heroId, out int heroIndex)
            ? _tracks[heroIndex]
            : null;
        bool recoveringOnOffense = recoverer is not null
            ? OnOffense(recoverer.Whistle.PlayerId)
            : !setup.PossessionChanged;
        FieldPoint focus = recoverer?.StopPoint ?? setup.SpotMeters with { Z = 0 };
        if (recoverer is not null)
        {
            float at = recoverer.GetUpAt >= 0
                ? recoverer.GetUpAt + GetUpSeconds + 0.05f
                : recoverer.CoastSeconds + 0.10f;
            float hold = recoverer.GetUpAt >= 0 ? 1.35f : CelebrateTurnoverSeconds;
            React(recoverer, AfterPlayReaction.CelebrateTurnover, at, hold);
        }

        var nearby = _tracks.Where(track => track != recoverer && track.GetUpAt < 0)
            .OrderBy(track => FieldVector.DistanceSquared(Flat(track.StopPoint), Flat(focus)))
            .ThenBy(track => track.Whistle.PlayerId.Value);
        int joined = 0;
        int dejected = 0;
        foreach (Track track in nearby)
        {
            int id = track.Whistle.PlayerId.Value;
            bool sameTeam = OnOffense(track.Whistle.PlayerId) == recoveringOnOffense;
            if (sameTeam && joined < 3)
            {
                React(track, AfterPlayReaction.CelebrateTeam, track.CoastSeconds + 0.12f + 0.08f * joined,
                    CelebrateTeamSeconds);
                joined++;
            }
            else if (!sameTeam && dejected < 3)
            {
                React(track, AfterPlayReaction.Dejected, track.CoastSeconds + 0.18f, 1.6f);
                track.WalkSpeed = 1.05f + 0.25f * Hash01(setup.Seed, id, 12);
                dejected++;
            }
        }
    }

    /// <summary>On a first down, big gain or run-play pile the nearest standing teammate jogs over to the carrier.</summary>
    private void PlanTeammateCheck(AfterPlaySetup setup, Track carrier, bool bigPlay, float maxDistance, float walkSpeed)
    {
        bool carrierOnOffense = OnOffense(carrier.Whistle.PlayerId);
        Track? nearest = null;
        float best = maxDistance;
        foreach (Track track in _tracks)
        {
            if (ReferenceEquals(track, carrier) || track.GetUpAt >= 0 ||
                OnOffense(track.Whistle.PlayerId) != carrierOnOffense)
            {
                continue;
            }

            float distance = FieldVector.Distance(Flat(track.StopPoint), Flat(carrier.StopPoint));
            if (distance < best)
            {
                best = distance;
                nearest = track;
            }
        }

        if (nearest is null)
        {
            return;
        }

        FieldVector away = Flat(nearest.StopPoint) - Flat(carrier.StopPoint);
        float angle = away.LengthSquared() > 0.01f ? MathF.Atan2(away.Y, away.X) : 0;
        nearest.Target = carrier.StopPoint + new FieldPoint(1.3f * MathF.Cos(angle), 1.3f * MathF.Sin(angle), 0);
        nearest.WalkSpeed = walkSpeed;
        nearest.MoveAt = nearest.CoastSeconds + 0.1f;
        if (bigPlay)
        {
            nearest.ReactOnArrival = AfterPlayReaction.CelebrateTeam;
            nearest.ReactHold = CelebrateTeamSeconds;
        }
    }

    /// <summary>Scrimmage slot ids put the offense first; a live kick's roster ids interleave, so it names the team.</summary>
    private bool OnOffense(PlayerId player) => _offenseTeam is { } team
        ? _index.TryGetValue(player, out int i) && _tracks[i].Whistle.TeamId == team
        : player.Value <= _offenseSlots;

    private Track? Standing(PlayerId? player) =>
        player is { } id && _index.TryGetValue(id, out int i) && _tracks[i].GetUpAt < 0 ? _tracks[i] : null;

    private static void React(Track track, AfterPlayReaction reaction, float at, float hold)
    {
        track.Reaction = reaction;
        track.ReactAt = MathF.Max(0.05f, at);
        track.ReactHold = hold;
        track.MoveAt = MathF.Max(track.MoveAt, track.ReactAt + hold);
    }

    private static FieldVector Flat(FieldPoint point) => new(point.X, point.Y);

    /// <summary>Stable per-play, per-player variation without a shared random stream.</summary>
    internal static float Hash01(ulong seed, int player, int salt)
    {
        unchecked
        {
            ulong z = seed + 0x9E3779B97F4A7C15UL * (ulong)(uint)player + 0xBF58476D1CE4E5B9UL * (ulong)(uint)salt;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z ^= z >> 31;
            return (z >> 40) / (float)(1UL << 24);
        }
    }

    private static float SmoothStep(float x) => x <= 0 ? 0 : x >= 1 ? 1 : x * x * (3 - 2 * x);

    private static double LerpAngle(double from, double to, float t)
    {
        double delta = FieldCoordinates.NormalizeHeadingRadians(to - from);
        return FieldCoordinates.NormalizeHeadingRadians(from + delta * t);
    }

    private sealed class Track(PlayerSnapshot whistle, bool grounded)
    {
        public PlayerSnapshot Whistle { get; } = whistle;
        public bool InitiallyGrounded { get; } = grounded;
        public bool InPile;
        public float FallAt;
        public FieldPoint Anchor = whistle.PositionMeters with { Z = 0 };
        public FieldVector V0;
        public float CoastSeconds;
        public double CoastHeading = whistle.HeadingRadians;
        public double GroundHeading = whistle.HeadingRadians;
        public float GetUpAt = -1;
        public bool BodyAnchored;
        public FieldVector RiseStep;
        public float MoveAt;
        public FieldPoint Target;
        public float WalkSpeed = 1.4f;
        public AfterPlayReaction Reaction;
        public float ReactAt;
        public float ReactHold;
        public AfterPlayReaction ReactOnArrival;
        /// <summary>A named reaction, played over his legs at <see cref="ReactAt"/>.</summary>
        public string? ActClip;
        public float ActPace = 1f;
        /// <summary>Which way he faces for it.</summary>
        public double? ReactHeading;
        /// <summary>He has walked over to somebody: the way that man is, once he gets there.</summary>
        public double? Meets;
        public string? RiseClip;
        public float RiseScale = GetUpPlaybackScale;
        public float RiseSeconds = GetUpSeconds;
        /// <summary>What his rise goes on into, this long after it starts.</summary>
        public (string Clip, float After)? Then;
        public PlayerId? Partner;
        public float PartedAt;

        public bool Acts => Reaction != AfterPlayReaction.None || ActClip is not null;
        public bool Rises => RiseClip is not null;
        /// <summary>He is on his way to somebody.</summary>
        public bool Walks => ReactOnArrival != AfterPlayReaction.None || Partner is not null;

        private FieldVector _walkDirection;
        private float _walkLength;
        private float _walkCruise;
        private float _cruiseSeconds;
        private double _walkHeading;

        public FieldPoint StopPoint => Anchor + new FieldPoint(V0 * (CoastSeconds * 0.5f) + RiseStep, 0);

        private double RestHeading => GetUpAt >= 0 ? GroundHeading : CoastHeading;

        /// <summary>
        /// He turns toward his walk once he has stopped, risen and finished any reaction that comes before the walk,
        /// starting up to one turn early so the walk begins already facing its path.
        /// </summary>
        private float TurnStart
        {
            get
            {
                float restEnd = GetUpAt >= 0 ? MoveAt
                    : Reaction != AfterPlayReaction.None && ReactAt < MoveAt ? ReactAt + ReactHold
                    : ReactHeading is not null ? MathF.Min(MoveAt, MathF.Max(ReactAt + ReactHold, PartedAt))
                    : CoastSeconds;
                return MathF.Max(restEnd, MoveAt - TurnSeconds);
            }
        }

        /// <summary>From how he stopped or lay, round to whatever he reacts to, and then to the way he walks off.</summary>
        private double Turning(float t)
        {
            double from = RestHeading;
            if (ReactHeading is { } toward)
            {
                float starts = GetUpAt >= 0 && ReactAt > GetUpAt + 0.45f ? MathF.Max(GetUpAt + 0.55f * RiseSeconds, ReactAt - 0.45f) : ReactAt - 0.45f;
                from = LerpAngle(from, toward, SmoothStep((t - MathF.Max(starts, GetUpAt >= 0 ? GetUpAt : CoastSeconds * 0.7f)) / 0.45f));
            }

            if (Meets is not { } him)
            {
                return LerpAngle(from, _walkHeading, SmoothStep((t - TurnStart) / TurnSeconds));
            }

            // A step back to make room is taken facing him.
            bool backs = Math.Abs(FieldCoordinates.NormalizeHeadingRadians(_walkHeading - him)) > 1.6;
            float there = backs ? MathF.Max(CoastSeconds * 0.7f, MoveAt - 0.3f) : MoveAt + WalkDuration(_walkLength, WalkSpeed) - 0.55f;
            return LerpAngle(backs ? from : LerpAngle(from, _walkHeading, SmoothStep((t - TurnStart) / TurnSeconds)), him, SmoothStep((t - there) / 0.45f));
        }

        public static float WalkDuration(float distance, float speed) =>
            distance <= 0.001f ? 0 : WalkRampSeconds + MathF.Max(WalkRampSeconds, distance / speed);

        /// <summary>Resolves the walk profile once the stop point and target are final.</summary>
        public void FinalizeWalk()
        {
            FieldVector path = Flat(Target) - Flat(StopPoint);
            _walkLength = path.Length();
            _walkDirection = _walkLength > 0.001f ? path / _walkLength : default;
            _walkHeading = _walkLength > 0.05f ? Math.Atan2(path.Y, path.X) : RestHeading;
            _walkCruise = _walkLength <= 0.001f ? 0 : MathF.Min(MathF.Max(0.1f, WalkSpeed), _walkLength / WalkRampSeconds);
            _cruiseSeconds = _walkCruise <= 0 ? 0 : MathF.Max(0, (_walkLength - _walkCruise * WalkRampSeconds) / _walkCruise);
            if (ReactOnArrival != AfterPlayReaction.None)
            {
                Reaction = ReactOnArrival;
                ReactAt = MoveAt + WalkDuration(_walkLength, WalkSpeed);
            }
        }

        public PlayerSnapshot Sample(float t)
        {
            FieldPoint position;
            FieldVector velocity = default;
            double heading;
            if (GetUpAt >= 0 && t < CoastSeconds)
            {
                float s = t / CoastSeconds;
                float travelled = CoastSeconds * (s - s * s * s + 0.5f * s * s * s * s);
                position = Anchor + new FieldPoint(V0 * travelled, 0);
                velocity = V0 * (1 - SmoothStep(s));
                heading = LerpAngle(Whistle.HeadingRadians, CoastHeading,
                    SmoothStep(t / MathF.Min(TurnSeconds, CoastSeconds)));
            }
            else if (GetUpAt >= 0 && t < MoveAt)
            {
                // The sidestep out of a pile belongs to the rise, not to the body on the turf.
                position = StopPoint - new FieldPoint(RiseStep * (1 - SmoothStep((t - GetUpAt) / RiseSeconds)), 0);
                heading = ReactHeading is null ? GroundHeading : Turning(t);
            }
            else if (t < CoastSeconds)
            {
                float s = t / CoastSeconds;
                // Velocity falls along 1 - smoothstep: no jerk at the whistle and no snap to a stop.
                float travelled = CoastSeconds * (s - s * s * s + 0.5f * s * s * s * s);
                position = Anchor + new FieldPoint(V0 * travelled, 0);
                velocity = V0 * (1 - SmoothStep(s));
                heading = LerpAngle(Whistle.HeadingRadians, CoastHeading,
                    SmoothStep(t / MathF.Min(TurnSeconds, CoastSeconds)));
            }
            else if (t < MoveAt)
            {
                position = StopPoint;
                heading = Turning(t);
            }
            else
            {
                (float distance, float speed) = Walk(t - MoveAt);
                position = StopPoint + new FieldPoint(_walkDirection * distance, 0);
                velocity = _walkDirection * speed;
                heading = Turning(t);
            }

            return new PlayerSnapshot(Whistle.EntityId, Whistle.PlayerId, Whistle.TeamId,
                position with { Z = Whistle.PositionMeters.Z }, new FieldPoint(velocity, 0),
                FieldCoordinates.NormalizeHeadingRadians(heading));
        }

        /// <summary>Smoothstep ramp up to the cruise speed, cruise, and a smoothstep stop exactly at the target.</summary>
        private (float Distance, float Speed) Walk(float tau)
        {
            float w = _walkCruise;
            float r = WalkRampSeconds;
            if (w <= 0 || tau <= 0)
            {
                return (0, 0);
            }

            if (tau < r)
            {
                float x = tau / r;
                return (w * r * (x * x * x - 0.5f * x * x * x * x), w * SmoothStep(x));
            }

            if (tau < r + _cruiseSeconds)
            {
                return (w * r * 0.5f + w * (tau - r), w);
            }

            if (tau < 2 * r + _cruiseSeconds)
            {
                float x = (tau - r - _cruiseSeconds) / r;
                float g = x * x * x - 0.5f * x * x * x * x;
                return (w * r * 0.5f + w * _cruiseSeconds + w * r * (x - g), w * (1 - SmoothStep(x)));
            }

            return (_walkLength, 0);
        }
    }
}
