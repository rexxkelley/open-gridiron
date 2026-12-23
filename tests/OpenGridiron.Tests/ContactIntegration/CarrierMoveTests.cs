// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Tests.Rules;
using Xunit;

namespace OpenGridiron.Tests.ContactIntegration;

/// <summary>
/// Seeded scenarios for issue #30 ball-carrier moves. Each rig drives the authoritative contact runtime with the
/// kernel locomotion integrator, a quarterback carrier in slot 0 and scripted defenders, then rules the play with
/// the production officiating so spots, downs and scores come from the same path as an exhibition game.
/// </summary>
public sealed class CarrierMoveTests
{
    private const int Rate = 60;
    private const float Step = 1f / Rate;
    private static readonly Vector2 Field = new((float)FieldDimensions.Reference.EndLineXMeters,
        (float)FieldDimensions.Reference.SidelineYMeters);
    private static readonly float Goal = (float)FieldDimensions.Reference.GoalLineXMeters;
    private static readonly PlayerId Carrier = new(1);
    private static readonly SimulationEventKind[] SlideFacts =
    [
        SimulationEventKind.CarrierMoveStarted, SimulationEventKind.CarrierGaveUp,
        SimulationEventKind.CarrierDowned, SimulationEventKind.PracticeRepEnded
    ];

    [Fact]
    public void SprintBurstAcceleratesHarderAndCostsStamina()
    {
        PlayerPhysicalProperties physical = LocomotionProfiles.Quarterback;
        var rest = new PlayerSnapshot(new EntityId(1), Carrier, new TeamId(1), Vector3.Zero, Vector3.Zero, 0);
        PlayerSnapshot burst = rest;
        PlayerSnapshot plain = rest;
        var sprint = new MoveIntent(1, 0, true);
        for (int tick = 0; tick < 30; tick++)
        {
            burst = PlayerLocomotion.Advance(burst, sprint, physical, Step, Field, carrierBurst: true);
            plain = PlayerLocomotion.Advance(plain, sprint, physical, Step, Field, carrierBurst: false);
        }

        Assert.True(burst.VelocityMetersPerSecond.X > plain.VelocityMetersPerSecond.X + 0.3f,
            $"burst {burst.VelocityMetersPerSecond.X} vs plain {plain.VelocityMetersPerSecond.X}");

        // Two seconds at sprint speed drains the documented rate; jogging recovers it.
        var rig = new Rig(Situation.Midfield, defenders: []);
        rig.Players[0] = rig.Pose(0, new Vector3(-5, 0, 0), new Vector3(physical.MaxSprintSpeedMetersPerSecond, 0, 0));
        for (int tick = 0; tick < 120; tick++)
        {
            rig.Run(new MoveIntent(1, 0, true));
        }

        float drained = rig.State.StaminaOf(0);
        Assert.InRange(drained, 1 - CarrierMoves.SprintDrainPerSecond * 2 - 0.01f, 1 - CarrierMoves.SprintDrainPerSecond * 2 + 0.02f);
        Assert.True(ContactRuntime.HasBurst(rig.State, 0));
        Assert.Equal(drained, rig.Projection.Stamina, 4);

        // An exhausted carrier loses the burst and the moves he cannot pay for.
        rig.State = rig.State with { Stamina = [0.09f, .. Enumerable.Repeat(1f, rig.Players.Length - 1)] };
        Assert.False(ContactRuntime.HasBurst(rig.State, 0));
        Assert.False(rig.Allows(ContactIntent.Juke(1)));
        Assert.False(rig.Allows(ContactIntent.Truck()));
        Assert.True(rig.Allows(ContactIntent.StiffArm()));
        Assert.True(rig.Allows(ContactIntent.Dive()));
    }

    [Fact]
    public void JukeCutsLaterallyChargesStaminaAndCannotRepeatUntilCooldown()
    {
        var rig = new Rig(Situation.Midfield, defenders: []);
        rig.Players[0] = rig.Pose(0, new Vector3(-5, 0, 0), new Vector3(7, 0, 0));
        Assert.True(rig.Allows(ContactIntent.Juke(-1)));
        List<SimulationEvent> facts = rig.Run(new MoveIntent(1, 0, true), ContactIntent.Juke(-1));

        Assert.Contains(facts, fact => fact.Kind == SimulationEventKind.CarrierMoveStarted && fact.PlayerId == Carrier);
        Vector3 velocity = rig.Players[0].VelocityMetersPerSecond;
        Assert.True(velocity.Y > 2.5f, $"a left juke moves toward +Y, got {velocity}");
        Assert.True(velocity.X is > 4f and < 7f, $"a juke keeps most forward speed, got {velocity}");
        Assert.Equal(ContactActionKind.Juke, rig.Projection.Move);
        Assert.Equal(CarrierMoveOutcome.Active, rig.Projection.Outcome);
        Assert.Equal(-1f, rig.Projection.Side);
        Assert.True(rig.State.StaminaOf(0) < 0.91f);
        Assert.False(rig.Allows(ContactIntent.Spin()));
        Assert.Equal(CarrierMoveAvailability.None,
            rig.Projection.Available & (CarrierMoveAvailability.Juke | CarrierMoveAvailability.Spin));

        int cooldown = CarrierMoves.Ticks(CarrierMoves.Tuning(ContactActionKind.Juke).CooldownSeconds, Rate);
        for (int tick = 1; tick < cooldown; tick++)
        {
            rig.Run(new MoveIntent(1, 0, true));
        }

        Assert.Equal(CarrierMoveOutcome.Expired, rig.Projection.Outcome);
        Assert.True(rig.Allows(ContactIntent.Juke(1)));
    }

    [Fact]
    public void HurdleNeedsTheOptionAndARunAndCannotBeSteered()
    {
        var plain = new Rig(Situation.Midfield, defenders: []);
        plain.Players[0] = plain.Pose(0, new Vector3(-5, 0, 0), new Vector3(7, 0, 0));
        plain.Run(new MoveIntent(1, 0, true));
        Assert.False(plain.Allows(ContactIntent.Hurdle()), "Reference plays have no hurdle.");

        var standing = new Rig(Situation.Midfield, defenders: [], skilled: true);
        standing.Run(default);
        Assert.False(standing.Allows(ContactIntent.Hurdle()), "Not from a stand.");

        var rig = new Rig(Situation.Midfield, defenders: [], skilled: true);
        rig.Players[0] = rig.Pose(0, new Vector3(-5, 0, 0), new Vector3(7, 0, 0));
        rig.Run(new MoveIntent(1, 0, true));
        Assert.True(rig.Allows(ContactIntent.Hurdle()));
        rig.Run(new MoveIntent(1, 0, true), ContactIntent.Hurdle());
        int air = CarrierMoves.Ticks(CarrierMoves.Tuning(ContactActionKind.Hurdle).WindowSeconds, Rate);
        for (int tick = 1; tick < air; tick++)
        {
            Assert.Equal(CarrierMoveOutcome.Active, rig.Projection.Outcome);
            Assert.False(rig.Allows(ContactIntent.Juke(1)), "Nothing starts in the air.");
            rig.Run(new MoveIntent(0, 1, true));
            Assert.Equal(0f, rig.Players[0].VelocityMetersPerSecond.Y, 3);
            Assert.True(rig.Players[0].VelocityMetersPerSecond.X > 6f);
        }

        rig.Run(new MoveIntent(0, 1, true));
        rig.Run(new MoveIntent(0, 1, true));
        Assert.Equal(CarrierMoveOutcome.Expired, rig.Projection.Outcome);
        Assert.True(rig.Players[0].VelocityMetersPerSecond.Y > 0f, "On his feet he steers again.");
    }

    [Fact]
    public void HurdleBeatsAManAtTheKneesAndNotOneStanding()
    {
        ContactBody carrier = Body(1, 1, new Vector2(7, 0), balance: 1f);
        ContactBody standing = Body(2, 2, new Vector2(-3, 0), balance: 1f);
        ContactBody falling = Body(2, 2, new Vector2(-3, 0), balance: 0.3f);

        float upright = CarrierMoves.CounterChance(ContactActionKind.Hurdle, carrier, standing, 0.1f, 10, 30);
        float dived = CarrierMoves.CounterChance(ContactActionKind.Hurdle, carrier, standing, 0.1f, 10, 30, diving: true);
        float low = CarrierMoves.CounterChance(ContactActionKind.Hurdle, carrier, falling, 0.1f, 10, 30);

        Assert.True(upright <= 0.1f, $"upright {upright}");
        Assert.True(dived > 0.5f && low > 0.5f, $"dived {dived}, low {low}");
        Assert.Equal(0f, CarrierMoves.CounterChance(ContactActionKind.Hurdle, carrier, falling, 1.4f, 10, 30, diving: true));

        static ContactBody Body(int id, int team, Vector2 velocity, float balance) => ContactBody.Create(id - 1,
            new PlayerSnapshot(new EntityId(id), new PlayerId(id), new TeamId(team), Vector3.Zero, new Vector3(velocity, 0), 0),
            LocomotionProfiles.Linebacker, ContactProfiles.Linebacker, ContactStatus.Open, balance);
    }

    [Fact]
    public void AWonTruckCarriesTheTacklerBackAndCanPutHimDown()
    {
        (int won, int floored) = Trucks(skilled: true);
        Assert.True(won > 10, $"Only {won} trucks won.");
        Assert.InRange(floored, 1, won - 1);
        (int before, int none) = Trucks(skilled: false);
        Assert.True(before > 10);
        Assert.Equal(0, none);

        static (int Won, int Floored) Trucks(bool skilled)
        {
            int won = 0, floored = 0;
            for (ulong seed = 1; seed <= 120; seed++)
            {
                // From easily shrugged off to run over: the meeting is at five to eight metres a second.
                var rig = new Rig(Situation.Midfield, [new Vector3(0, 0, 0)], seed, skilled: skilled);
                rig.Players[0] = rig.Pose(0, new Vector3(-2.2f, 0, 0), new Vector3(5f + seed % 4, 0, 0));
                rig.Run(new MoveIntent(1, 0, true), ContactIntent.Truck());
                for (int tick = 0; tick < 24 && rig.State.Projection.CarrierMove?.Outcome == CarrierMoveOutcome.Active; tick++)
                {
                    rig.Run(new MoveIntent(1, 0, true));
                }

                if (rig.State.Projection.CarrierMove?.Outcome != CarrierMoveOutcome.Broke)
                {
                    continue;
                }

                won++;
                ContactStatus tackler = rig.State.Projection.Players[1].Status;
                Assert.True(tackler is ContactStatus.Stumbled or ContactStatus.Floored, $"{tackler}");
                floored += tackler == ContactStatus.Floored ? 1 : 0;
                if (skilled)
                {
                    Assert.True(rig.Players[1].VelocityMetersPerSecond.X > 1f, "He goes the way he was hit.");
                }
            }

            return (won, floored);
        }
    }

    [Fact]
    public void AMoveThatDidNotFailRunsIntoADifferentOne()
    {
        int window = CarrierMoves.Ticks(CarrierMoves.Tuning(ContactActionKind.Juke).WindowSeconds, Rate);
        foreach (bool skilled in new[] { false, true })
        {
            var rig = new Rig(Situation.Midfield, defenders: [], skilled: skilled);
            rig.Players[0] = rig.Pose(0, new Vector3(-5, 0, 0), new Vector3(7, 0, 0));
            rig.Run(new MoveIntent(1, 0, true), ContactIntent.Juke(-1));
            for (int tick = 0; tick <= window; tick++)
            {
                rig.Run(new MoveIntent(1, 0, true));
            }

            Assert.Equal(CarrierMoveOutcome.Expired, rig.Projection.Outcome);
            Assert.Equal(skilled, rig.Allows(ContactIntent.Spin(1)));
            Assert.False(rig.Allows(ContactIntent.Juke(1)), "The same move still has to wait.");
        }
    }

    [Fact]
    public void QuarterbackSlideIsDownAtTheSpotWhereItBeginsWithoutFumbleOrLaterHit()
    {
        var rig = new Rig(Situation.Midfield, defenders: [new Vector3(9, 0.4f, 0)]);
        rig.Players[0] = rig.Pose(0, new Vector3(4, 0, 0), new Vector3(7, 0, 0));
        rig.Run(new MoveIntent(1, 0, true));
        Assert.True(rig.Allows(ContactIntent.Slide()));
        List<SimulationEvent> facts = rig.Run(new MoveIntent(1, 0, true), ContactIntent.Slide());
        float slideX = rig.Players[0].PositionMeters.X;

        Assert.Equal(SlideFacts, facts.Select(fact => fact.Kind).ToArray());
        Assert.Equal(ContactStatus.Downed, rig.State.Statuses[0]);
        Assert.Equal(CarrierMoveOutcome.GaveUp, rig.Projection.Outcome);
        Assert.Equal(Carrier, rig.State.Ball.Owner);
        Assert.Equal(TackleOutcome.None, rig.State.Projection.Diagnostics!.Value.LastTackleOutcome);

        // The whistle has blown: the closing defender cannot hit the slider and nothing moves the spot.
        Assert.False(rig.Allows(ContactIntent.Tackle(), new PlayerId(2)));
        ContactState frozen = rig.State;
        rig.Run(new MoveIntent(1, 0, true));
        Assert.Same(frozen, rig.State);

        PlayRuling ruling = rig.Rule();
        Assert.Equal(DeadBallReason.DownByContact, ruling.DeadBallReason);
        Assert.Equal(PlayOutcomeKind.Run, ruling.OutcomeKind);
        Assert.Equal(slideX, ruling.SpotMeters.X, 3);
        Assert.False(ruling.PossessionChanged);
        Assert.Equal(0, ruling.PointsAwarded);
    }

    [Fact]
    public void SlideBelongsToTheQuarterbackOfAScrimmagePlayOnly()
    {
        var practice = new Rig(Situation.Midfield, defenders: [], playOffense: false);
        practice.Players[0] = practice.Pose(0, Vector3.Zero, new Vector3(5, 0, 0));
        practice.Run(new MoveIntent(1, 0, false));
        Assert.False(practice.Allows(ContactIntent.Slide()));
        Assert.True(practice.Allows(ContactIntent.Dive()));
        Assert.Equal(CarrierMoveAvailability.None, practice.Projection.Available & CarrierMoveAvailability.Slide);

        List<SimulationEvent> facts = practice.Run(new MoveIntent(1, 0, false), ContactIntent.Slide());
        Assert.DoesNotContain(facts, fact => fact.Kind == SimulationEventKind.CarrierGaveUp);
        Assert.Equal(ContactStatus.Open, practice.State.Statuses[0]);
    }

    [Fact]
    public void GoalLineDiveScoresExactlyOnceAndAShortDiveIsSpottedWhereItLands()
    {
        var score = new Rig(Situation.GoalLine, defenders: []);
        score.Players[0] = score.Pose(0, new Vector3(Goal - 1.0f, 0, 0), new Vector3(2, 0, 0));
        List<SimulationEvent> all = score.RunUntilEnded(ContactIntent.Dive());

        Assert.Single(all, fact => fact.Kind == SimulationEventKind.Touchdown);
        Assert.Single(all, fact => fact.Kind == SimulationEventKind.PracticeRepEnded);
        Assert.DoesNotContain(all, fact => fact.Kind is SimulationEventKind.CarrierDowned or
            SimulationEventKind.PossessionAcquired or SimulationEventKind.PossessionReleased);
        PlayRuling scored = score.Rule(all);
        Assert.Equal(ScoringKind.Touchdown, scored.ScoringKind);
        Assert.Equal(6, scored.PointsAwarded);

        // Without the dive the same jog stops short of the plane when the whistle is forced at the same tick.
        var walk = new Rig(Situation.GoalLine, defenders: []);
        walk.Players[0] = walk.Pose(0, new Vector3(Goal - 1.0f, 0, 0), new Vector3(2, 0, 0));
        for (int tick = 0; tick < score.Ticks; tick++)
        {
            walk.Run(new MoveIntent(0.3f, 0, false));
        }

        Assert.True(walk.Players[0].PositionMeters.X < Goal, $"jog reached {walk.Players[0].PositionMeters.X}");

        var shortDive = new Rig(Situation.GoalLine, defenders: []);
        float startX = Goal - 7f;
        shortDive.Players[0] = shortDive.Pose(0, new Vector3(startX, 0, 0), new Vector3(3, 0, 0));
        List<SimulationEvent> landed = shortDive.RunUntilEnded(ContactIntent.Dive());
        Assert.Contains(landed, fact => fact.Kind == SimulationEventKind.CarrierGaveUp);
        Assert.Single(landed, fact => fact.Kind == SimulationEventKind.CarrierDowned);
        Assert.DoesNotContain(landed, fact => fact.Kind == SimulationEventKind.Touchdown);
        float landX = shortDive.Players[0].PositionMeters.X;
        Assert.InRange(landX - startX, 1.2f, 2.6f);
        PlayRuling spotted = shortDive.Rule(landed);
        Assert.Equal(landX, spotted.SpotMeters.X, 3);
        Assert.Equal(ScoringKind.None, spotted.ScoringKind);
    }

    [Fact]
    public void FallForwardMovesATackledCarrierAheadOfContactAndIsBounded()
    {
        ContactAttributes strong = ContactAttributes.Reference with { Strength = 1 };
        PlayerSnapshot running = new(new EntityId(1), Carrier, new TeamId(1), Vector3.Zero, new Vector3(6, 0, 0), 0);
        PlayerSnapshot retreating = new(new EntityId(1), Carrier, new TeamId(1), Vector3.Zero, new Vector3(-6, 0, 0), 0);
        float fall = CarrierMoves.FallForwardMeters(running, 1, strong);
        Assert.InRange(fall, 0.2f, CarrierMoves.MaximumFallForwardMeters);
        Assert.Equal(0f, CarrierMoves.FallForwardMeters(retreating, 1, strong));
        Assert.Equal(0f, CarrierMoves.FallForwardMeters(running, -1, strong));
        Assert.True(CarrierMoves.FallForwardMeters(running, 1, strong with { Strength = 0 }) < fall);

        // Integrated: a carrier tackled while running forward is spotted at least the lean ahead of his last stride.
        int downs = 0;
        for (ulong seed = 1; seed <= 60 && downs < 3; seed++)
        {
            var rig = new Rig(Situation.Midfield, defenders: [new Vector3(8, 1.2f, 0)], seed: seed);
            rig.Players[0] = rig.Pose(0, new Vector3(0, 0, 0), new Vector3(6, 0, 0));
            List<SimulationEvent> facts = rig.RunUntilEnded(default, maximumTicks: 240);
            if (!facts.Any(fact => fact.Kind == SimulationEventKind.CarrierDowned))
            {
                continue;
            }

            downs++;
            PlayerSnapshot before = rig.History[^2].Players[0];
            float lean = CarrierMoves.FallForwardMeters(before, 1, rig.CarrierAttributes);
            PlayRuling ruling = rig.Rule(facts);
            Assert.True(ruling.SpotMeters.X >= rig.Players[0].PositionMeters.X - 0.001f);
            if (lean > 0)
            {
                Assert.True(ruling.SpotMeters.X > before.PositionMeters.X,
                    $"seed {seed}: spot {ruling.SpotMeters.X} behind last stride {before.PositionMeters.X}");
            }
        }

        Assert.True(downs > 0, "no seed produced a down; the scenario no longer exercises a tackle");
    }

    [Fact]
    public void FallForwardAcrossTheGoalLineIsOneTouchdownNotADown()
    {
        int scores = 0;
        for (ulong seed = 1; seed <= 80 && scores == 0; seed++)
        {
            var rig = new Rig(Situation.GoalLine, defenders: [new Vector3(Goal + 0.4f, 0.3f, 0)], seed: seed);
            rig.Players[0] = rig.Pose(0, new Vector3(Goal - 0.35f, 0, 0), new Vector3(6, 0, 0));
            List<SimulationEvent> facts = rig.RunUntilEnded(default, maximumTicks: 120);
            Assert.True(facts.Count(fact => fact.Kind == SimulationEventKind.Touchdown) <= 1);
            Assert.False(facts.Any(fact => fact.Kind == SimulationEventKind.Touchdown) &&
                facts.Any(fact => fact.Kind == SimulationEventKind.CarrierDowned),
                $"seed {seed} produced both a touchdown and a down");
            Assert.Single(facts, fact => fact.Kind == SimulationEventKind.PracticeRepEnded);
            if (facts.Any(fact => fact.Kind == SimulationEventKind.Touchdown))
            {
                scores++;
                Assert.Equal(ScoringKind.Touchdown, rig.Rule(facts).ScoringKind);
            }
        }

        Assert.True(scores > 0, "a point-blank tackle just short of the plane should fall forward into the end zone");
    }

    [Fact]
    public void WrongAngleJukeFailsAndStaysPunishable()
    {
        // A tackler arriving from behind the carrier's shoulder is outside the juke gate: the move cannot win, the
        // carrier pays the balance penalty and the tackle attempt still resolves against him.
        var rig = new Rig(Situation.Midfield, defenders: [new Vector3(-0.55f, -0.75f, 0)], seed: 7);
        rig.Players[0] = rig.Pose(0, Vector3.Zero, new Vector3(3, 0, 0));
        rig.Players[1] = rig.Pose(1, new Vector3(-0.55f, -0.75f, 0), new Vector3(5, 3, 0), heading: 0.94);
        List<SimulationEvent> facts = rig.Run(new MoveIntent(1, 0, false), ContactIntent.Juke(1));
        for (int tick = 0; tick < 20 && !facts.Any(fact => fact.Kind == SimulationEventKind.TackleAttempted); tick++)
        {
            facts.AddRange(rig.Run(new MoveIntent(1, 0, false)));
        }

        Assert.Contains(facts, fact => fact.Kind == SimulationEventKind.TackleAttempted);
        Assert.Contains(facts, fact => fact.Kind == SimulationEventKind.CarrierMoveFailed && fact.PlayerId == Carrier);
        Assert.DoesNotContain(facts, fact => fact.Kind == SimulationEventKind.TackleMissed);
        Assert.Equal(CarrierMoveOutcome.Failed, rig.State.CarrierMove.Outcome);
        Assert.True(rig.State.Balances[0] <= 1 - CarrierMoves.Tuning(ContactActionKind.Juke).FailBalancePenalty + 0.05f,
            $"failed juke balance {rig.State.Balances[0]}");
        Assert.Equal(Carrier, rig.State.Ball.Owner);
    }

    [Fact]
    public void WellTimedJukeCanBeatAFrontalTacklerWithoutChangingPossession()
    {
        ContactAttributes slow = ContactAttributes.Reference with { Anticipation = 0.2f, TackleTechnique = 0.3f };
        int evaded = 0;
        for (ulong seed = 1; seed <= 40 && evaded == 0; seed++)
        {
            var rig = new Rig(Situation.Midfield, defenders: [new Vector3(3.2f, 0, 0)], seed: seed, defender: slow);
            rig.Players[0] = rig.Pose(0, Vector3.Zero, new Vector3(5, 0, 0));
            rig.Players[1] = rig.Pose(1, new Vector3(3.2f, 0, 0), new Vector3(-3, 0, 0), heading: -Math.PI);
            List<SimulationEvent> facts = [];
            for (int tick = 0; tick < 40 && rig.State.RepEndTick < 0; tick++)
            {
                float gap = rig.Players[1].PositionMeters.X - rig.Players[0].PositionMeters.X;
                ContactIntent move = gap < 2.2f && rig.State.CarrierMove.Kind == ContactActionKind.None
                    ? ContactIntent.Juke(1) : default;
                facts.AddRange(rig.Run(new MoveIntent(1, 0, false), move));
                if (rig.State.CarrierMove.Outcome is CarrierMoveOutcome.Evaded)
                {
                    break;
                }
            }

            if (rig.State.CarrierMove.Outcome != CarrierMoveOutcome.Evaded)
            {
                continue;
            }

            evaded++;
            Assert.Contains(facts, fact => fact.Kind == SimulationEventKind.TackleMissed &&
                fact.PlayerId == new PlayerId(2));
            Assert.Equal(ContactStatus.Stumbled, rig.State.Statuses[1]);
            Assert.Equal(Carrier, rig.State.Ball.Owner);
            Assert.DoesNotContain(facts, fact => fact.Kind is SimulationEventKind.PossessionAcquired or
                SimulationEventKind.PossessionReleased or SimulationEventKind.FumbleForced);

            // The same seed replays the same contest exactly.
            var replay = new Rig(Situation.Midfield, defenders: [new Vector3(3.2f, 0, 0)], seed: seed, defender: slow);
            replay.Players[0] = replay.Pose(0, Vector3.Zero, new Vector3(5, 0, 0));
            replay.Players[1] = replay.Pose(1, new Vector3(3.2f, 0, 0), new Vector3(-3, 0, 0), heading: -Math.PI);
            List<SimulationEvent> again = [];
            for (int tick = 0; tick < 40 && replay.State.RepEndTick < 0; tick++)
            {
                float gap = replay.Players[1].PositionMeters.X - replay.Players[0].PositionMeters.X;
                ContactIntent move = gap < 2.2f && replay.State.CarrierMove.Kind == ContactActionKind.None
                    ? ContactIntent.Juke(1) : default;
                again.AddRange(replay.Run(new MoveIntent(1, 0, false), move));
                if (replay.State.CarrierMove.Outcome is CarrierMoveOutcome.Evaded)
                {
                    break;
                }
            }

            Assert.Equal(facts.Select(f => (f.Tick, f.Kind, f.PlayerId)), again.Select(f => (f.Tick, f.Kind, f.PlayerId)));
            Assert.Equal(rig.Hash(), replay.Hash());
        }

        Assert.True(evaded > 0, "no seed produced an evasion against a poor tackler");
    }

    [Fact]
    public void CarrierMoveIntentsAreCanonicalAndTheProjectionRoundTrips()
    {
        Assert.Equal(new ContactIntent(ContactActionKind.Juke, null, -1), ContactIntent.Juke(-1));
        Assert.True(ContactIntent.IsCarrierMove(ContactActionKind.Slide));
        Assert.False(ContactIntent.IsCarrierMove(ContactActionKind.ProtectBall));

        var command = new CommandEnvelope(ContractVersion.Current, new MatchId(1), new ControllerId(1), 1,
            new SimulationTick(1), Carrier, new MoveIntent(1, 0, true), default, ContactIntent.Spin(1));
        Assert.True(CommandValidation.ValidateAdmission(command, new MatchId(1), new SimulationTick(0),
            new ControllerId(1), 0, new PlayerControl(Carrier, new ControllerId(1)), out _).IsScheduled);
        CommandEnvelope halfSide = command with { Contact = new ContactIntent(ContactActionKind.Juke, null, 0.5f) };
        Assert.Equal(CommandRejection.Malformed, CommandValidation.ValidateAdmission(halfSide, new MatchId(1),
            new SimulationTick(0), new ControllerId(1), 0, new PlayerControl(Carrier, new ControllerId(1)), out _).Rejection);
        CommandEnvelope targeted = command with { Contact = new ContactIntent(ContactActionKind.Dive, new PlayerId(2)) };
        Assert.Equal(CommandRejection.Malformed, CommandValidation.ValidateAdmission(targeted, new MatchId(1),
            new SimulationTick(0), new ControllerId(1), 0, new PlayerControl(Carrier, new ControllerId(1)), out _).Rejection);

        var snapshot = new CarrierMoveSnapshot(Carrier, ContactActionKind.StiffArm, CarrierMoveOutcome.Broke,
            new SimulationTick(4), 0.5f, CarrierMoveAvailability.Burst | CarrierMoveAvailability.Dive);
        string json = JsonSerializer.Serialize(snapshot);
        Assert.Equal(snapshot, JsonSerializer.Deserialize<CarrierMoveSnapshot>(json));

        var legacy = new ContactSnapshot([], []);
        Assert.DoesNotContain("CarrierMove", JsonSerializer.Serialize(legacy), StringComparison.Ordinal);
    }

    private enum Situation { Midfield, GoalLine }

    /// <summary>Two-team contact rig: slot 0 is the offensive quarterback carrier, later slots are defenders.</summary>
    private sealed class Rig
    {
        private readonly ContactRuntime _runtime;
        private readonly PlayerInitialization[] _roster;
        private long _tick;

        public Rig(Situation situation, Vector3[] defenders, ulong seed = 42, bool playOffense = true,
            ContactAttributes? defender = null, bool skilled = false)
        {
            float los = situation == Situation.GoalLine ? Goal - 8 * 0.9144f : 0;
            _roster = new PlayerInitialization[1 + defenders.Length];
            _roster[0] = new PlayerInitialization(
                new PlayerSnapshot(new EntityId(1), Carrier, new TeamId(1), new Vector3(los - 3, 0, 0), Vector3.Zero, 0),
                LocomotionProfiles.Quarterback, new ControllerId(1));
            for (int i = 0; i < defenders.Length; i++)
            {
                int id = i + 2;
                _roster[id - 1] = new PlayerInitialization(
                    new PlayerSnapshot(new EntityId(id), new PlayerId(id), new TeamId(2), defenders[i], Vector3.Zero,
                        -Math.PI), LocomotionProfiles.Linebacker, null);
            }

            CarrierAttributes = ContactProfiles.Quarterback;
            ContactAttributes[] attributes = [CarrierAttributes,
                .. Enumerable.Repeat(defender ?? ContactProfiles.Linebacker, defenders.Length)];
            _runtime = new ContactRuntime(ContactDrill.Resolve(new ContactOptions(ContactDrillKind.CarrierContact,
                    Seed: seed)), _roster, Field + Vector2.One, Rate, attributes,
                playOffense: playOffense ? RulesFixture.Offense : null, fieldBounds: Field,
                scrimmage: new ScrimmageFrame(los, 1), skilledMovement: skilled);
            State = _runtime.Initialize();
            Players = Array.ConvertAll(_roster, player => player.Pose);
            History = [Frame()];
            Down = situation == Situation.GoalLine ? RulesFixture.Down(yards: 92, target: 100) : RulesFixture.Down();
        }

        public ContactAttributes CarrierAttributes { get; }
        public ContactState State { get; set; }
        public PlayerSnapshot[] Players { get; }
        public List<MatchSnapshot> History { get; }
        public DownDistanceState Down { get; }
        public int Ticks => (int)_tick;
        public CarrierMoveSnapshot Projection => State.Projection.CarrierMove ??
            throw new InvalidOperationException("No carrier projection yet.");

        public PlayerSnapshot Pose(int slot, Vector3 position, Vector3 velocity, double? heading = null) =>
            new(_roster[slot].Pose.EntityId, _roster[slot].Pose.PlayerId, _roster[slot].Pose.TeamId,
                position, velocity, heading ?? (velocity == Vector3.Zero ? _roster[slot].Pose.HeadingRadians
                    : FieldCoordinates.NormalizeHeadingRadians(Math.Atan2(velocity.Y, velocity.X))));

        public bool Allows(ContactIntent intent, PlayerId? player = null) =>
            _runtime.Allows(State, new CommandEnvelope(ContractVersion.Current, new MatchId(1), new ControllerId(1),
                _tick + 1, new SimulationTick(_tick + 1), player ?? Carrier, default, default, intent));

        /// <summary>One authoritative tick: kernel locomotion for everyone, then the contact runtime.</summary>
        public List<SimulationEvent> Run(MoveIntent carrierMove, ContactIntent carrierAction = default)
        {
            if (_tick == 0)
            {
                History[0] = Frame();
            }

            _tick++;
            MatchSnapshot previous = History[^1];
            var intents = new ContactIntent[Players.Length];
            intents[0] = carrierAction;
            for (int slot = 0; slot < Players.Length; slot++)
            {
                MoveIntent move = carrierMove;
                if (slot > 0)
                {
                    Vector3 toward = previous.Players[0].PositionMeters - previous.Players[slot].PositionMeters;
                    float length = new Vector2(toward.X, toward.Y).Length();
                    move = length < 0.01f ? default : new MoveIntent(toward.X / length, toward.Y / length, true);
                    intents[slot] = ContactIntent.Tackle();
                }

                Players[slot] = PlayerLocomotion.Advance(previous.Players[slot], move, _roster[slot].PhysicalProperties,
                    Step, Field + Vector2.One, carrierBurst: slot == 0);
            }

            List<SimulationEvent> facts = [];
            ContactState before = State;
            State = _runtime.Advance(State, previous, Players, new SimulationTick(_tick), default, intents, facts);
            if (ReferenceEquals(before, State) && before.RepEndTick >= 0)
            {
                // The runtime froze the projection at the whistle; keep the committed poses frozen too.
                for (int slot = 0; slot < Players.Length; slot++)
                {
                    Players[slot] = previous.Players[slot];
                }
            }

            History.Add(Frame());
            Events.AddRange(facts);
            return facts;
        }

        public List<SimulationEvent> Events { get; } = [];

        public List<SimulationEvent> RunUntilEnded(ContactIntent firstAction, int maximumTicks = 90)
        {
            List<SimulationEvent> all = Run(new MoveIntent(1, 0, firstAction.Kind == ContactActionKind.None),
                firstAction);
            while (State.RepEndTick < 0 && _tick < maximumTicks)
            {
                all.AddRange(Run(new MoveIntent(1, 0, true)));
            }

            return all;
        }

        public PlayRuling Rule(List<SimulationEvent>? facts = null) =>
            PlayOfficiating.Rule(History, facts ?? Events, RulesetCatalog.Pro2025, Down, TeamSide.Home,
                RulesFixture.Clock());

        public byte[] Hash() => _runtime.EncodeForHash(State, []);

        private MatchSnapshot Frame() => new(new MatchId(1), new SimulationTick(_tick), Players.ToArray(),
            ContactRuntime.BallProjection(State), State.Projection);
    }
}
