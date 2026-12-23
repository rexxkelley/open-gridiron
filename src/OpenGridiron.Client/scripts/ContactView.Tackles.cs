// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// Tackles as <see cref="ContactView"/> presents them: committed attempts, wraps, breaks and downs open, extend and
/// close one physical interaction around the ball carrier. Reads committed facts only.
/// </summary>
internal sealed partial class ContactView
{
    private const float TrackPosesMeters = 4.5f;

    private readonly TackleTuning _tackling;
    private TackleFollowThrough? _tackleFinish;
    private PlayerId? _liveCarrier;
    private float _bumpSeconds;
    private float[] _brace = [];
    private (ContactActor Carrier, ContactActor? Tackler, bool PowerMove)? _broken;

    internal TackleFollowThrough? Tackle => _tackleFinish;

    /// <summary>Pads, landings and slides as they are seen, for sound.</summary>
    internal Action<TackleImpact>? TackleImpacted { get; set; }

    /// <summary>Stands in for <see cref="TackleSelection.Plan"/> so the lab can look at one technique at a time.</summary>
    internal Func<TackleFacts, TacklePlan>? TackleChoice { get; set; }

    private TacklePlan PlanFor(in TackleFacts facts) => TackleChoice?.Invoke(facts) ?? TackleSelection.Plan(facts);

    private bool TackleHolds(PlayerId carrier) =>
        _tackleFinish is { Settled: false } tackle && tackle.Runner.PlayerId == carrier;

    /// <summary>
    /// A committed attempt that did not miss. A wrap becomes a live interaction that lasts as long as the committed hold;
    /// a glancing hit or a beaten tackle is the same contact without the hold. An attempt that downs the carrier on its
    /// own tick is left to <see cref="StartTackleDown"/>.
    /// </summary>
    private void PresentTackleAttempt(PlayerId tackler, PlayerId carrier, TackleOutcome outcome)
    {
        if (tackler == carrier || ActorFor(tackler) is not { } defender || ActorFor(carrier) is not { } runner ||
            PoseFor(_previous, tackler) is not { } hit || PoseFor(_previous, carrier) is not { } run ||
            ContactStatusFor(carrier) == ContactStatus.Downed || runner.OnGround || defender.OnGround)
        {
            return;
        }

        if (runner.LaidOut)
        {
            // He only has to be touched.
            bool leftHand = (defender.Root.GlobalBasis.Orthonormalized().Inverse() * (runner.Root.GlobalPosition - defender.Root.GlobalPosition)).X > 0f;
            if (defender.LayerClip?.StartsWith("BreakupLow", StringComparison.Ordinal) != true)
            {
                defender.PlayLayer(leftHand ? "BreakupLowLeft" : "BreakupLow", LayerMask.Upper, 0.08f, 0.1f, 0.25f);
            }

            return;
        }

        bool holds = ContactStatusFor(carrier) == ContactStatus.Wrapped && ContactStatusFor(tackler) == ContactStatus.Wrapping;
        TackleFacts facts = TackleFollowThrough.FactsFor(runner, run, defender, hit,
            TackleSelection.Seed(_current, tackler, carrier), outcome, BalanceFor(carrier), BalanceFor(tackler),
            TackleHolds(carrier) ? _tackleFinish!.BodyCount - 1 : 0);
        if (TackleHolds(carrier))
        {
            _tackleFinish!.Join(defender, facts);
        }
        else
        {
            _tackleFinish?.Release();
            _tackleFinish = new TackleFollowThrough(runner, defender, facts, PlanFor(facts), live: true, PresentTackleImpact, _tackling);
        }

        _bumpSeconds = holds ? float.PositiveInfinity : _tackling.BumpSeconds;
    }

    /// <summary>
    /// Keeps the live interaction in step with the committed statuses: it opens when a hold exists without one (kick
    /// returns commit no events), takes in further wrappers, and lets go when the hold is gone.
    /// </summary>
    private void SyncLiveTackle(PlayerId? carrier)
    {
        if (carrier is { } holder && carrier != _liveCarrier)
        {
            ChooseBallArm(holder);
        }

        _liveCarrier = carrier;
        if (_repEnded || carrier is not { } runner)
        {
            return;
        }

        if (ContactStatusFor(runner) != ContactStatus.Wrapped)
        {
            if (_tackleFinish is { Live: true, Settled: false } && float.IsPositiveInfinity(_bumpSeconds))
            {
                ReleaseTackle();
            }

            return;
        }

        for (int i = 0; i < _contacts.Length; i++)
        {
            if (_contacts[i].Status == ContactStatus.Wrapping && _rosterActors[i] is { } wrapper &&
                (_tackleFinish is not { Settled: false } tackle || !tackle.Involves(wrapper)))
            {
                PresentTackleAttempt(wrapper.PlayerId, runner, TackleOutcome.Wrapped);
            }
        }

        if (_tackleFinish is { Live: true } live)
        {
            _bumpSeconds = float.PositiveInfinity;
            live.SetCarrierBalance(BalanceFor(runner));
        }
    }

    /// <summary>
    /// The ball goes in the arm away from the traffic: the one nearer the sideline, or either in the middle of the
    /// field. Chosen when he gets it and kept, so it never changes hands on its own. A passer always holds it right.
    /// </summary>
    private void ChooseBallArm(PlayerId carrier)
    {
        if (ActorFor(carrier) is not { Hands: { Passer: false } } runner || PoseFor(_current, carrier) is not { } pose)
        {
            return;
        }

        Vector3 out_ = PracticeField.Point(new System.Numerics.Vector3(0, pose.PositionMeters.Y, 0)) - PracticeField.Point(System.Numerics.Vector3.Zero);
        float lean = MathF.Abs(pose.PositionMeters.Y) < 4f ? 0f : out_.Dot(Vector3.Up.Cross(runner.Root.GlobalBasis.Z));
        runner.BallInLeftArm = MathF.Abs(lean) > 1f ? lean > 0f
            : TackleSelection.Roll(TackleSelection.Seed(_current, carrier, carrier), 9) < 0.4f;
    }

    private void ReleaseTackle()
    {
        if (_tackleFinish is not { Live: true } live)
        {
            return;
        }

        live.Release();
        _tackleFinish = null;
        if (_broken is { } broken)
        {
            _broken = null;
            PlayBroken(broken.Carrier, broken.Tackler, broken.PowerMove, live.Defender == broken.Tackler ? live.Plan : null);
            return;
        }

        // A bump: he staggers by how much it took out of him, and the man who gave it pulls up.
        float balance = BalanceFor(live.Runner.PlayerId);
        bool left = live.Facts.Bearing > 0f;
        if (_lost is { } lost && lost.Man == live.Runner)
        {
            _lost = null;
            PlayLoss(lost.Man, lost.Clip, lost.Body);
        }
        else if (!live.Runner.OnGround && (ContactStatusFor(live.Runner.PlayerId) == ContactStatus.Stumbled || live.Plan.Intensity > 0.35f))
        {
            // A hard hit shows, but only committed balance can bring him close to the ground.
            live.Runner.PlayStumble(Mathf.Max(1f - balance, MathF.Min(0.45f, live.Plan.Intensity * 0.6f)), left);
        }

        if (live.Defender is { OnGround: false } bumper)
        {
            if (live.Plan.Family is TackleFamily.Dive or TackleFamily.Shoestring)
            {
                bumper.PlayMiss(ContactAnimationPlan.MissDive, ContactAnimationPlan.MissDiveLandSeconds);
            }
            else
            {
                bumper.PlayStumble(live.Plan.Intensity * 0.5f, !left);
            }
        }
    }

    /// <summary>
    /// The carrier beat it. A hold that existed ends now; a tackle beaten on the very tick it arrived still has to be
    /// seen landing first, so its reactions wait for the bump to finish.
    /// </summary>
    private void PresentBrokenTackle(ContactActor carrier, ContactActor? tackler, bool completedPowerMove)
    {
        if (!TackleHolds(carrier.PlayerId))
        {
            PlayBroken(carrier, tackler, completedPowerMove);
            return;
        }

        _broken = (carrier, tackler, completedPowerMove);
        if (float.IsPositiveInfinity(_bumpSeconds))
        {
            ReleaseTackle();
        }
    }

    private void PlayBroken(ContactActor carrier, ContactActor? tackler, bool completedPowerMove, TacklePlan? held = null)
    {
        if (tackler is null || PoseFor(_current, tackler.PlayerId) is not { } hit || PoseFor(_current, carrier.PlayerId) is not { } run)
        {
            carrier.PlayBrokenTackle(completedPowerMove);
            tackler?.PlayTackleRecoil();
            return;
        }

        TackleFacts facts = TackleFollowThrough.FactsFor(carrier, run, tackler, hit,
            TackleSelection.Seed(_current, tackler.PlayerId, carrier.PlayerId), TackleOutcome.BrokenByCarrier,
            BalanceFor(carrier.PlayerId), BalanceFor(tackler.PlayerId));
        // He gets out of the tackle that was seen, not of one drawn up again from where they stand now.
        TacklePlan plan = held ?? PlanFor(facts);
        (string escape, TackleMissKind miss) = ContactAnimationPlan.EscapeClips(TackleSelection.Escape(facts, plan));
        carrier.PlayBrokenTackle(completedPowerMove, escape);
        bool left = TackleSelection.SignedAngle(facts.Tackler.Forward, facts.Carrier.Position - facts.Tackler.Position) > 0f;
        tackler.PlayMiss(ContactAnimationPlan.MissClip(miss, left),
            miss == TackleMissKind.Dive && held is { Family: TackleFamily.Dive or TackleFamily.Shoestring }
                ? ContactAnimationPlan.MissDiveLandSeconds : 0f);
    }

    /// <summary>A committed miss: how it went wrong is read from the two bodies' lines past each other.</summary>
    private void PresentMiss(ContactActor tackler, PlayerId? carrierId)
    {
        if (carrierId is not { } id || id == tackler.PlayerId || ActorFor(id) is not { } carrier ||
            PoseFor(_previous, tackler.PlayerId) is not { } hit || PoseFor(_previous, id) is not { } run)
        {
            tackler.PlayTackle(dive: false, missed: true);
            return;
        }

        TackleFacts facts = TackleFollowThrough.FactsFor(carrier, run, tackler, hit,
            TackleSelection.Seed(_current, tackler.PlayerId, id), TackleOutcome.Missed, BalanceFor(id), BalanceFor(tackler.PlayerId));
        // By the passer he stays up: the simulation has him coming again inside half a second.
        bool dived = carrier.RoleLabel != "QB" && PlanFor(facts).Family is (TackleFamily.Dive or TackleFamily.Shoestring);
        bool left = TackleSelection.SignedAngle(facts.Tackler.Forward, facts.Carrier.Position - facts.Tackler.Position) > 0f;
        tackler.PlayMiss(ContactAnimationPlan.MissClip(TackleSelection.Miss(facts, dived), left));
    }

    private void AdvanceTackle(float seconds)
    {
        if (_tackleFinish is not { } tackle)
        {
            return;
        }

        if (tackle.Live && !float.IsPositiveInfinity(_bumpSeconds) && tackle.ContactAge is not null)
        {
            _bumpSeconds -= seconds;
            if (_bumpSeconds <= 0f)
            {
                ReleaseTackle();
                return;
            }
        }

        tackle.Advance(seconds);
        if (tackle is { FellShort: true, Defender: { } diver })
        {
            tackle.Release();
            _tackleFinish = null;
            _broken = null;
            PresentMiss(diver, tackle.Runner.PlayerId);
        }
    }

    /// <summary>Pose history for whoever could be in a tackle within the next few frames.</summary>
    private void TrackPosesNearCarrier()
    {
        Vector3? ball = _liveCarrier is { } id && ActorFor(id) is { } carrier ? carrier.Root.Position : null;
        for (int i = 0; i < _rosterActors.Length; i++)
        {
            _rosterActors[i]?.SetPoseTracking(ball is { } at &&
                _rosterActors[i]!.Root.Position.DistanceSquaredTo(at) < TrackPosesMeters * TrackPosesMeters);
        }
    }

    /// <summary>
    /// How close each defender is to arriving at the ball carrier, 0..1, and how hard the carrier braces for the
    /// nearest one he can see. Read from committed positions and speeds, so nothing here promises a tackle.
    /// </summary>
    private void AnticipateContact(PlayerId? carrierId)
    {
        if (_brace.Length != _rosterActors.Length)
        {
            _brace = new float[_rosterActors.Length];
        }

        Array.Clear(_brace);
        if (_repEnded || carrierId is not { } id || RosterIndex(id) is var runner && runner < 0 ||
            PoseFor(_current, id) is not { } run || ContactStatusFor(id) == ContactStatus.Downed)
        {
            return;
        }

        float expected = 0f;
        for (int i = 0; i < _current.Players.Count; i++)
        {
            PlayerSnapshot chaser = _current.Players[i];
            int index = RosterIndex(chaser.PlayerId);
            if (chaser.TeamId == run.TeamId || index < 0 ||
                ContactStatusFor(chaser.PlayerId) is ContactStatus.Engaged or ContactStatus.Downed)
            {
                continue;
            }

            Vector3 gap = TackleSelection.Flat(PracticeField.Point(run.PositionMeters) - PracticeField.Point(chaser.PositionMeters));
            float distance = gap.Length();
            if (distance is < 0.05f or > TrackPosesMeters)
            {
                continue;
            }

            Vector3 relative = PracticeField.Point(chaser.VelocityMetersPerSecond) - PracticeField.Point(run.VelocityMetersPerSecond);
            float closing = relative.Dot(gap / distance);
            float eta = (distance - 0.75f) / MathF.Max(closing, 0.4f);
            float ready = TackleSelection.Smooth(_tackling.AnticipationSeconds, 0.07f, eta);
            _brace[index] = ready;
            // He braces for what he can see; a man running him down from behind gets little warning.
            float bearing = MathF.Abs(TackleSelection.SignedAngle(PracticeField.Point(run.VelocityMetersPerSecond), -gap));
            expected = MathF.Max(expected, ready * Mathf.Lerp(1f, 0.25f, TackleSelection.Smooth(1.5f, 2.6f, bearing)));
        }

        _brace[runner] = expected;
    }

    private float BalanceFor(PlayerId player)
    {
        int index = RosterIndex(player);
        return index >= 0 && _contacts[index].Player == player ? _contacts[index].Balance : 1f;
    }

    /// <summary>The hit, a landing or a slide, reported by the bodies at the place and moment it happened.</summary>
    private void PresentTackleImpact(TackleImpact impact)
    {
        if (impact.Part == TackleImpactPart.Pads)
        {
            // On the frame the bodies meet, not the tick that committed it.
            if (impact.Speed >= 4f)
            {
                AddCameraShake(Mathf.Clamp(impact.Speed * 0.07f, 0.3f, 0.65f));
            }
        }
        else if (impact.Part != TackleImpactPart.Hand)
        {
            _turfSpray.EmitBurst(impact.Point, impact.Velocity, Mathf.Clamp(impact.Speed / 4.5f, 0.15f, 1f));
        }

        TackleImpacted?.Invoke(impact);
    }

    /// <summary>A committed down: the live interaction becomes the takedown, or a new one begins on the hit itself.</summary>
    private void StartTackleDown(PlayerId carrierId, MatchSnapshot snapshot)
    {
        if (ActorFor(carrierId) is { LaidOut: true } diver)
        {
            // He is going down by himself, whoever has hold of him; being let go of does not interrupt it.
            string dive = diver.PlayingClip!;
            float at = diver.ClipSeconds;
            if (_tackleFinish is { Live: true })
            {
                ReleaseTackle();
                diver.PlayBodyClip(dive, at, 0.1f, 1f);
            }

            diver.PlayCarrierGiveUp(ContactActionKind.Dive);
            return;
        }

        if (ActorFor(carrierId) is { Lying: true })
        {
            // On the ball already: he only has to be touched.
            return;
        }

        if (TackleHolds(carrierId) && _tackleFinish is { Live: true } live)
        {
            JoinNearby(live, carrierId);
            live.TakeDown();
            return;
        }

        if (_tackleFinish is { Live: false } || ActorFor(carrierId) is not { } runner ||
            PoseFor(_current, carrierId) is not { } hitRunner)
        {
            ActorFor(carrierId)?.PlayTakedownFall();
            return;
        }

        ReleaseTackle();
        PlayerId? tackler = _confirmedTackle is { } pair && pair.Carrier == carrierId ? pair.Tackler
            : snapshot.Contact?.Diagnostics?.LastTackler is { } last && last != carrierId ? last
            : NearestOpponent(hitRunner, 1.8f);
        ContactActor? defender = tackler is { } id ? ActorFor(id) : null;
        PlayerSnapshot? hit = tackler is { } id2 ? PoseFor(_previous, id2) ?? PoseFor(_current, id2) : null;
        PlayerSnapshot run = PoseFor(_previous, carrierId) ?? hitRunner;
        ulong seed = TackleSelection.Seed(snapshot, tackler ?? carrierId, carrierId);
        TackleFacts facts = TackleFollowThrough.FactsFor(runner, run, defender, hit, seed, TackleOutcome.Completed,
            PreviousBalance(carrierId));
        _tackleFinish = new TackleFollowThrough(runner, defender, facts, PlanFor(facts), live: false,
            PresentTackleImpact, _tackling);
        JoinNearby(_tackleFinish, carrierId);
        _tackleFinish.TakeDown();
    }

    /// <summary>Gang tackles: wrappers and defenders already within arm's reach are part of the same collision.</summary>
    private void JoinNearby(TackleFollowThrough tackle, PlayerId carrierId)
    {
        if (PoseFor(_current, carrierId) is not { } hit)
        {
            return;
        }

        PlayerSnapshot run = PoseFor(_previous, carrierId) ?? hit;
        for (int i = 0; i < _current.Players.Count; i++)
        {
            PlayerSnapshot candidate = _current.Players[i];
            if (candidate.TeamId == hit.TeamId || ActorFor(candidate.PlayerId) is not { } actor || tackle.Involves(actor) ||
                actor.OnGround)
            {
                continue;
            }

            float dx = candidate.PositionMeters.X - hit.PositionMeters.X;
            float dy = candidate.PositionMeters.Y - hit.PositionMeters.Y;
            if (ContactStatusFor(candidate.PlayerId) == ContactStatus.Wrapping || dx * dx + dy * dy < 1.35f * 1.35f)
            {
                tackle.Join(actor, TackleFollowThrough.FactsFor(tackle.Runner, run, actor,
                    PoseFor(_previous, candidate.PlayerId) ?? candidate,
                    TackleSelection.Seed(_current, candidate.PlayerId, carrierId), TackleOutcome.Assisted, bodies: tackle.BodyCount - 1));
            }
        }
    }

    private float PreviousBalance(PlayerId player)
    {
        IReadOnlyList<PlayerContactSnapshot>? contacts = _previous.Contact?.Players;
        for (int i = 0; contacts is not null && i < contacts.Count; i++)
        {
            if (contacts[i].Player == player)
            {
                return contacts[i].Balance;
            }
        }

        return 1f;
    }

    private PlayerId? NearestOpponent(PlayerSnapshot runner, float withinMeters)
    {
        PlayerId? nearest = null;
        float best = withinMeters * withinMeters;
        for (int i = 0; i < _current.Players.Count; i++)
        {
            PlayerSnapshot candidate = _current.Players[i];
            float dx = candidate.PositionMeters.X - runner.PositionMeters.X;
            float dy = candidate.PositionMeters.Y - runner.PositionMeters.Y;
            float distance = dx * dx + dy * dy;
            if (candidate.TeamId != runner.TeamId && distance < best)
            {
                best = distance;
                nearest = candidate.PlayerId;
            }
        }

        return nearest;
    }
}
