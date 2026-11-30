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

/// <summary>An authored dead-ball reaction clip.</summary>
internal enum AfterPlayReaction
{
    None,
    CelebrateScore,
    CelebrateTeam,
    Dejected
}

internal enum AfterPlayCueKind
{
    GetUp,
    React
}

/// <summary>A timed presentation cue: a downed player starts to rise, or a standing player reacts.</summary>
internal readonly record struct AfterPlayCue(float AtSeconds, PlayerId Player, AfterPlayCueKind Kind,
    AfterPlayReaction Reaction, float HoldSeconds);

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
    ulong Seed);

/// <summary>
/// Presentation-only motion between the whistle and the huddle. Seeded from the last committed play snapshot, it
/// lets every player coast out of his committed velocity and pull up, lets downed players rise after a beat, plays
/// score and breakup reactions, and then walks everyone toward his next huddle. It is a pure function of the setup,
/// the elapsed presentation time and the resting points the renderer reports when a downed body starts to rise.
/// It never writes gameplay state and is discarded when the next committed huddle or pre-snap snapshot arrives.
/// </summary>
internal sealed class AfterPlayChoreography
{
    public const float GetUpSeconds = 1.3f / GetUpPlaybackScale;
    public const float GetUpPlaybackScale = 1.15f;
    /// <summary>Upper bound for the everyone-standing point, which keeps the existing between-play pace.</summary>
    public const float MaxSettleSeconds = 2.9f;
    public const float MaxTouchdownSeconds = 5.5f;
    public const float MaxCoastSeconds = 1.8f;
    private const float AverageCoastDeceleration = 4.8f;
    private const float MinimumCoastSeconds = 0.45f;
    private const float WalkRampSeconds = 0.55f;
    private const float TurnSeconds = 0.6f;
    private const float MaxCommittedSpeed = 11f;
    private const float CelebrateScoreSeconds = 2.3f;
    private const float CelebrateTeamSeconds = 1.8f;
    private const float MinimumTeamReactionSeconds = 1.3f;
    private const float ScoreReactionDelay = 1.65f;

    private readonly Track[] _tracks;
    private readonly Dictionary<PlayerId, int> _index = [];
    private readonly List<AfterPlayCue> _cues = [];
    private readonly MatchSnapshot _whistle;

    public AfterPlayChoreography(AfterPlaySetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        _whistle = setup.Whistle;
        IReadOnlyList<PlayerSnapshot> players = setup.Whistle.Players;
        _tracks = new Track[players.Count];
        for (int i = 0; i < players.Count; i++)
        {
            _index[players[i].PlayerId] = i;
            _tracks[i] = new Track(players[i], setup.Grounded.Contains(players[i].PlayerId));
        }

        Outcome = setup.Outcome;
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
            if (track.GetUpAt >= 0)
            {
                _cues.Add(new AfterPlayCue(track.GetUpAt, track.Whistle.PlayerId, AfterPlayCueKind.GetUp,
                    AfterPlayReaction.None, GetUpSeconds));
                settle = MathF.Max(settle, track.GetUpAt + GetUpSeconds);
            }

            if (track.Reaction != AfterPlayReaction.None)
            {
                _cues.Add(new AfterPlayCue(track.ReactAt, track.Whistle.PlayerId, AfterPlayCueKind.React,
                    track.Reaction, track.ReactHold));
                if (Outcome == AfterPlayOutcome.Touchdown &&
                    track.Reaction is AfterPlayReaction.CelebrateScore or AfterPlayReaction.CelebrateTeam)
                {
                    settle = MathF.Max(settle, track.ReactAt + track.ReactHold);
                }
            }

            settle = MathF.Max(settle, MathF.Min(track.CoastSeconds, MaxCoastSeconds));
        }

        _cues.Sort(static (a, b) => a.AtSeconds != b.AtSeconds ? a.AtSeconds.CompareTo(b.AtSeconds)
            : a.Player.Value != b.Player.Value ? a.Player.Value.CompareTo(b.Player.Value)
            : a.Kind.CompareTo(b.Kind));
        SettledSeconds = MathF.Min(settle + 0.1f,
            Outcome == AfterPlayOutcome.Touchdown ? MaxTouchdownSeconds : MaxSettleSeconds);
    }

    public AfterPlayOutcome Outcome { get; }
    public float ElapsedSeconds { get; private set; }
    /// <summary>When every downed player is back on his feet and every runner has pulled up.</summary>
    public float SettledSeconds { get; }
    public bool Settled => ElapsedSeconds >= SettledSeconds;
    public bool Skipped { get; private set; }
    public IReadOnlyList<AfterPlayCue> Cues => _cues;
    public MatchSnapshot Whistle => _whistle;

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
            ElapsedSeconds >= track.GetUpAt + GetUpSeconds || !float.IsFinite(offsetMeters.X) ||
            !float.IsFinite(offsetMeters.Y))
        {
            return;
        }

        track.BodyAnchored = true;
        FieldVector clamped = offsetMeters.Length() > 2.5f ? FieldVector.Normalize(offsetMeters) * 2.5f : offsetMeters;
        track.Anchor += new FieldPoint(clamped, 0);
        if (headingRadians is { } heading && double.IsFinite(heading))
        {
            track.GroundHeading = FieldCoordinates.NormalizeHeadingRadians(heading);
        }

        track.FinalizeWalk();
    }

    public bool IsGrounded(PlayerId player) =>
        _index.TryGetValue(player, out int i) && _tracks[i].GetUpAt >= 0 && ElapsedSeconds < _tracks[i].GetUpAt;

    public bool IsUpright(PlayerId player) =>
        _index.TryGetValue(player, out int i) &&
        (_tracks[i].GetUpAt < 0 || ElapsedSeconds >= _tracks[i].GetUpAt + GetUpSeconds);

    public float GetUpAt(PlayerId player) => _index.TryGetValue(player, out int i) ? _tracks[i].GetUpAt : -1;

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

        return new MatchSnapshot(_whistle.MatchId, _whistle.Tick, players, _whistle.Passing, _whistle.Contact,
            _whistle.Intelligence);
    }

    private void PlanCoasts(AfterPlaySetup setup)
    {
        foreach (Track track in _tracks)
        {
            if (track.GetUpAt >= 0 || track.Grounded)
            {
                continue;
            }

            FieldVector velocity = new(track.Whistle.VelocityMetersPerSecond.X, track.Whistle.VelocityMetersPerSecond.Y);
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

            float jitter = 0.9f + 0.2f * Hash01(setup.Seed, track.Whistle.PlayerId.Value, 1);
            float seconds = Math.Clamp(speed / AverageCoastDeceleration * jitter, MinimumCoastSeconds, MaxCoastSeconds);

            // A pursuer pulls up short of a pile instead of coasting through a player on the turf.
            FieldVector direction = velocity / speed;
            FieldVector start = new(track.Whistle.PositionMeters.X, track.Whistle.PositionMeters.Y);
            float coast = speed * seconds * 0.5f;
            foreach (Track other in _tracks)
            {
                if (!other.Grounded || ReferenceEquals(other, track))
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

            track.V0 = velocity;
            track.CoastSeconds = MathF.Max(MinimumCoastSeconds, Math.Min(seconds, 2 * coast / speed));
            track.CoastHeading = Math.Atan2(velocity.Y, velocity.X);
        }
    }

    private void PlanGetUps(AfterPlaySetup setup)
    {
        PlayerId? carrier = setup.BallCarrier;
        foreach (Track track in _tracks)
        {
            if (!track.Grounded)
            {
                continue;
            }

            // Tacklers and pile bodies roll off first; the ball carrier takes a beat longer.
            float hash = Hash01(setup.Seed, track.Whistle.PlayerId.Value, 2);
            track.GetUpAt = track.Whistle.PlayerId == carrier ? 1.15f + 0.3f * hash : 0.9f + 0.35f * hash;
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
        for (int i = 0; i < _tracks.Length; i++)
        {
            Track track = _tracks[i];
            bool playOffense = track.Whistle.PlayerId.Value <= setup.OffenseSlots;
            bool nextOnOffense = playOffense != setup.PossessionChanged;
            float centerX = nextOnOffense ? nextOffense : nextDefense;
            int slot = playOffense ? track.Whistle.PlayerId.Value - 1 : track.Whistle.PlayerId.Value - setup.OffenseSlots - 1;
            float angle = slot * MathF.Tau / 11 + 0.4f * (Hash01(setup.Seed, track.Whistle.PlayerId.Value, 3) - 0.5f);
            float radius = 3.2f + 0.8f * Hash01(setup.Seed, track.Whistle.PlayerId.Value, 4);
            track.Target = new FieldPoint(centerX + radius * MathF.Cos(angle), radius * MathF.Sin(angle), 0);
            track.WalkSpeed = 1.25f + 0.45f * Hash01(setup.Seed, track.Whistle.PlayerId.Value, 5);
            track.MoveAt = track.GetUpAt >= 0
                ? track.GetUpAt + GetUpSeconds + 0.1f
                : track.CoastSeconds + 0.2f + 0.45f * Hash01(setup.Seed, track.Whistle.PlayerId.Value, 6);
        }
    }

    private void PlanReactions(AfterPlaySetup setup)
    {
        switch (setup.Outcome)
        {
            case AfterPlayOutcome.Touchdown:
            case AfterPlayOutcome.Safety:
                PlanScore(setup);
                break;
            case AfterPlayOutcome.Incomplete:
                if (Standing(setup.PassDefender) is { } breakup &&
                    breakup.Whistle.PlayerId.Value > setup.OffenseSlots)
                {
                    React(breakup, AfterPlayReaction.CelebrateTeam, breakup.CoastSeconds + 0.1f, CelebrateTeamSeconds);
                }

                if (Standing(setup.IntendedReceiver) is { } receiver &&
                    receiver.Whistle.PlayerId.Value <= setup.OffenseSlots)
                {
                    React(receiver, AfterPlayReaction.Dejected, receiver.CoastSeconds + 0.15f, 1.1f);
                }

                break;
            default:
                if (setup.Interception && Standing(setup.BallCarrier) is { } interceptor)
                {
                    React(interceptor, AfterPlayReaction.CelebrateTeam, interceptor.CoastSeconds + 0.1f,
                        CelebrateTeamSeconds);
                }

                if ((setup.FirstDown || setup.YardsGained >= 15) && !setup.PossessionChanged &&
                    setup.BallCarrier is { } carrier && _index.TryGetValue(carrier, out int carrierIndex))
                {
                    PlanTeammateCheck(setup, _tracks[carrierIndex], bigPlay: setup.YardsGained >= 20);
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
            bool scoringTeam = (id <= setup.OffenseSlots) == scorerOnOffense;
            if (scoringTeam && scorer is not null && joined < 3 && PlanScorerApproach(setup.Seed, track, scorer, focus))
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

    /// <summary>On a first down or big gain the nearest standing teammate jogs over to the ball carrier.</summary>
    private void PlanTeammateCheck(AfterPlaySetup setup, Track carrier, bool bigPlay)
    {
        Track? nearest = null;
        float best = 15f;
        foreach (Track track in _tracks)
        {
            if (ReferenceEquals(track, carrier) || track.GetUpAt >= 0 ||
                track.Whistle.PlayerId.Value > setup.OffenseSlots)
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
        nearest.WalkSpeed = 2.8f;
        nearest.MoveAt = nearest.CoastSeconds + 0.1f;
        if (bigPlay)
        {
            nearest.ReactOnArrival = AfterPlayReaction.CelebrateTeam;
            nearest.ReactHold = CelebrateTeamSeconds;
        }
    }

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
        public bool Grounded { get; } = grounded;
        public FieldPoint Anchor = whistle.PositionMeters with { Z = 0 };
        public FieldVector V0;
        public float CoastSeconds;
        public double CoastHeading = whistle.HeadingRadians;
        public double GroundHeading = whistle.HeadingRadians;
        public float GetUpAt = -1;
        public bool BodyAnchored;
        public float MoveAt;
        public FieldPoint Target;
        public float WalkSpeed = 1.4f;
        public AfterPlayReaction Reaction;
        public float ReactAt;
        public float ReactHold;
        public AfterPlayReaction ReactOnArrival;

        private FieldVector _walkDirection;
        private float _walkLength;
        private float _walkCruise;
        private float _cruiseSeconds;
        private double _walkHeading;

        public FieldPoint StopPoint => Anchor + new FieldPoint(V0 * (CoastSeconds * 0.5f), 0);

        private double RestHeading => GetUpAt >= 0 ? GroundHeading : CoastHeading;

        /// <summary>
        /// He turns toward his walk once he has stopped, risen and finished any reaction that comes before the walk,
        /// starting up to one turn early so the walk begins already facing its path.
        /// </summary>
        private float TurnStart
        {
            get
            {
                float restEnd = Reaction != AfterPlayReaction.None && ReactAt < MoveAt ? ReactAt + ReactHold
                    : GetUpAt >= 0 ? MoveAt
                    : CoastSeconds;
                return MathF.Max(restEnd, MoveAt - TurnSeconds);
            }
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
            if (GetUpAt >= 0 && t < MoveAt)
            {
                position = Anchor;
                heading = GroundHeading;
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
                heading = LerpAngle(RestHeading, _walkHeading, SmoothStep((t - TurnStart) / TurnSeconds));
            }
            else
            {
                (float distance, float speed) = Walk(t - MoveAt);
                position = StopPoint + new FieldPoint(_walkDirection * distance, 0);
                velocity = _walkDirection * speed;
                heading = LerpAngle(RestHeading, _walkHeading, SmoothStep((t - TurnStart) / TurnSeconds));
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
