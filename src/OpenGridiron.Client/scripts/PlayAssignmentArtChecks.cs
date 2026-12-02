// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using OpenGridiron.Simulation.Teams;
using FieldPoint = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Headless checks for the offensive assignment art and the protection/run-box read. The pure projections are
/// compared against committed PlayDrill snapshots for flipped and motioned plays, balanced and overloaded fronts,
/// and two defenses with identical alignments but different hidden assignments. The production PlayView then
/// proves label updates, receiver bindings and snap/dead-ball cleanup without requiring imported rigs.
/// </summary>
internal static class PlayAssignmentArtChecks
{
    private const float PositionToleranceMeters = 0.02f;
    private const float MotionShiftMeters = 4f;

    public static int Run(Node3D host)
    {
        ArgumentNullException.ThrowIfNull(host);
        PlaySetup setup = PlayOptionsParser.Parse(Array.Empty<string>());
        PlayDefinition slants = Load(setup, "shotgun-slants", offense: true);
        PlayDefinition verticals = Load(setup, "shotgun-verticals", offense: true);
        PlayDefinition levels = Load(setup, "shotgun-levels", offense: true);
        PlayDefinition outsideZone = Load(setup, "shotgun-outside-zone", offense: true);
        PlayDefinition bubble = Load(setup, "shotgun-bubble-rpo", offense: true);
        PlayDefinition weakCounter = Load(setup, "weak-i-counter", offense: true);
        PlayDefinition base43 = Load(setup, "base-43-cover2", offense: false);
        PlayDefinition goalLineBear = Load(setup, "goal-line-bear", offense: false);
        PlayDefinition dimePressure = Load(setup, "dime-cross-pressure", offense: false);

        int checks = 0;
        checks += CheckFront(slants, base43, attackSign: 1, DefensiveStrengthCall.Auto,
            total: 7, left: 3, right: 3, middle: 1, mike: new PlayerId(17), protectors: 5, runBlockers: 0,
            front: "PASS", runSide: "NONE");
        checks += CheckFront(slants, goalLineBear, attackSign: 1, DefensiveStrengthCall.Auto,
            total: 9, left: 3, right: 3, middle: 3, mike: new PlayerId(18), protectors: 5, runBlockers: 0,
            front: "PASS", runSide: "NONE");
        checks += CheckFront(slants, dimePressure, attackSign: 1, DefensiveStrengthCall.Auto,
            total: 7, left: 4, right: 3, middle: 0, mike: new PlayerId(16), protectors: 5, runBlockers: 0,
            front: "PASS", runSide: "NONE");
        // Detached man corners stay over their receivers, so this heavy front keeps its left overhang after the
        // front reflects. CheckStrengthFlip below isolates the pure box-side swap with the same alignment.
        checks += CheckFront(slants, dimePressure, attackSign: 1, DefensiveStrengthCall.Flip,
            total: 7, left: 4, right: 3, middle: 0, mike: new PlayerId(16), protectors: 5, runBlockers: 0,
            front: "PASS", runSide: "NONE");
        checks += CheckFront(slants, dimePressure, attackSign: -1, DefensiveStrengthCall.Auto,
            total: 7, left: 4, right: 3, middle: 0, mike: new PlayerId(16), protectors: 5, runBlockers: 0,
            front: "PASS", runSide: "NONE");
        checks += CheckFront(outsideZone, dimePressure, attackSign: 1, DefensiveStrengthCall.Auto,
            total: 7, left: 4, right: 3, middle: 0, mike: new PlayerId(16), protectors: 0, runBlockers: 9,
            front: "RUN", runSide: "LEFT");
        checks += CheckFront(weakCounter, base43, attackSign: 1, DefensiveStrengthCall.Auto,
            total: 7, left: 3, right: 3, middle: 1, mike: new PlayerId(17), protectors: 0, runBlockers: 9,
            front: "RUN", runSide: "RIGHT");

        checks += CheckHiddenAssignments(slants, base43);
        checks += CheckStrengthFlip(slants, dimePressure);
        checks += CheckMotionStrength(slants, verticals, dimePressure);
        checks += CheckProtectionSlide(slants, dimePressure);
        checks += CheckProductionView(host, slants, verticals, levels, outsideZone, bubble, base43, dimePressure);
        GD.Print(FormattableString.Invariant(
            $"OPENGRIDIRON_ASSIGNMENT_ART_OK checks={checks} balanced_box=7 overload_box=9 directions=2 fronts=2 branches=release+break"));
        return checks;
    }

    private static int CheckFront(
        PlayDefinition offense, PlayDefinition defense, int attackSign, DefensiveStrengthCall call,
        int total, int left, int right, int middle, PlayerId mike, int protectors, int runBlockers,
        string front, string runSide)
    {
        PlayOptions options = CreateOptions(offense, defense, attackSign, call);
        using MatchRunner runner = PlayDrill.Create(options);
        MatchSnapshot snapshot = runner.Snapshot;
        ProtectionRead read = PlayProtectionArt.Read(options, snapshot);
        Require(read.BoxTotal == total,
            $"{offense.Id} vs {defense.Id}: expected {total} box defenders, read {read.BoxTotal}.");
        Require(read.BoxLeft == left && read.BoxRight == right && read.BoxMiddle == middle,
            $"{offense.Id} vs {defense.Id}: expected L{left}/R{right}/M{middle}, " +
            $"read L{read.BoxLeft}/R{read.BoxRight}/M{read.BoxMiddle}.");
        Require(read.BoxLeft + read.BoxRight + read.BoxMiddle == read.BoxTotal,
            "Every box defender must be counted on exactly one side.");
        Require(read.Mike == mike,
            $"{offense.Id} vs {defense.Id}: expected Mike P{mike.Value}, read {read.MikeLabel}.");
        Require(read.Protectors == protectors,
            $"{offense.Id} vs {defense.Id}: expected {protectors} protectors, read {read.Protectors}.");
        Require(read.RunBlockers == runBlockers,
            $"{offense.Id} vs {defense.Id}: expected {runBlockers} run blockers, read {read.RunBlockers}.");
        Require(read.Front == front, $"{offense.Id} vs {defense.Id}: expected a {front} front.");
        Require(read.RunSide == runSide,
            $"{offense.Id} vs {defense.Id}: expected run side {runSide}, read {read.RunSide}.");
        if (front == "RUN")
        {
            Require(read.RunBlockersRunSide > 0 && read.RunBlockersBackSide > 0 &&
                read.RunBlockersRunSide + read.RunBlockersBackSide == read.RunBlockers,
                "Run blocking numbers must split into the run side and the back side.");
        }

        Require(!read.Banner.Contains("RUSH", StringComparison.Ordinal) &&
            !read.Banner.Contains("ZONE", StringComparison.Ordinal) &&
            !read.Banner.Contains("MAN", StringComparison.Ordinal) &&
            !read.Banner.Contains("COVER", StringComparison.Ordinal) &&
            !read.Banner.Contains("BLITZ", StringComparison.Ordinal),
            "The protection banner must not reveal defensive assignments.");
        return 1;
    }

    private static int CheckHiddenAssignments(PlayDefinition offense, PlayDefinition defense)
    {
        PlayOptions committed = CreateOptions(offense, defense, attackSign: 1, DefensiveStrengthCall.Auto);
        using MatchRunner runner = PlayDrill.Create(committed);
        MatchSnapshot snapshot = runner.Snapshot;
        PlayAssignment[] changed = [.. defense.Assignments.Select(assignment => assignment.Slot == 4
            ? assignment with { Kind = AssignmentKind.ManCover, TargetSlot = 4 }
            : assignment)];
        PlayDefinition varied = defense with { Assignments = changed };
        PlayOptions rerouted = committed with { Defense = varied };
        ProtectionRead first = PlayProtectionArt.Read(committed, snapshot);
        ProtectionRead second = PlayProtectionArt.Read(rerouted, snapshot);
        Require(first.Banner == second.Banner && first.Mike == second.Mike &&
            first.BoxTotal == second.BoxTotal && first.BoxLeft == second.BoxLeft &&
            first.BoxRight == second.BoxRight && first.BoxMiddle == second.BoxMiddle,
            "Changing a hidden defensive assignment must not change the Mike/box read.");
        return 1;
    }

    private static int CheckStrengthFlip(PlayDefinition offense, PlayDefinition defense)
    {
        PlayOptions auto = CreateOptions(offense, defense, attackSign: 1, DefensiveStrengthCall.Auto);
        using MatchRunner autoRunner = PlayDrill.Create(auto);
        ProtectionRead autoRead = PlayProtectionArt.Read(auto, autoRunner.Snapshot);
        PlayOptions flip = CreateOptions(offense, defense, attackSign: 1, DefensiveStrengthCall.Flip);
        using MatchRunner flipRunner = PlayDrill.Create(flip);
        ProtectionRead flipRead = PlayProtectionArt.Read(flip, flipRunner.Snapshot);
        Require(autoRead.Mike is not null && flipRead.Mike == autoRead.Mike,
            "A strength flip must keep the same designated Mike when the front is mirrored.");
        Require(autoRead.MikeLateralMeters > 0 && flipRead.MikeLateralMeters < 0,
            "A strength flip must mirror the Mike's lateral alignment.");
        Require(DefensiveStrength.Resolve(auto).Applied == StrengthSide.Left &&
            DefensiveStrength.Resolve(flip).Applied == StrengthSide.Right,
            "The fixture must commit both applied strengths.");
        Require(!autoRead.Banner.Contains("STRONG", StringComparison.Ordinal) &&
            autoRead.Banner == flipRead.Banner,
            "Identical visible counts must not disclose the opponent's strength call in the banner.");

        // Detached man corners keep their receiver, so this dime front's overhang stays on the left even when the
        // front reflects. An all-zone variant of the same alignment isolates the pure strength-flip count.
        PlayDefinition zoneVariant = ZoneVariant(defense);
        PlayOptions zoneAuto = CreateOptions(offense, zoneVariant, attackSign: 1, DefensiveStrengthCall.Auto);
        using MatchRunner zoneAutoRunner = PlayDrill.Create(zoneAuto);
        ProtectionRead zoneAutoRead = PlayProtectionArt.Read(
            zoneAuto, zoneAutoRunner.Snapshot);
        PlayOptions zoneFlip = CreateOptions(offense, zoneVariant, attackSign: 1, DefensiveStrengthCall.Flip);
        using MatchRunner zoneFlipRunner = PlayDrill.Create(zoneFlip);
        ProtectionRead zoneFlipRead = PlayProtectionArt.Read(
            zoneFlip, zoneFlipRunner.Snapshot);
        Require(zoneFlipRead.BoxLeft == zoneAutoRead.BoxRight &&
            zoneFlipRead.BoxRight == zoneAutoRead.BoxLeft &&
            zoneFlipRead.BoxTotal == zoneAutoRead.BoxTotal,
            "A mirrored all-zone front must swap the box counts by run side.");
        return 1;
    }

    private static int CheckProtectionSlide(PlayDefinition offense, PlayDefinition defense)
    {
        PlayOptions baseline = CreateOptions(offense, defense, attackSign: 1, DefensiveStrengthCall.Auto);
        using MatchRunner baselineRunner = PlayDrill.Create(baseline);
        ProtectionRead noSlide = PlayProtectionArt.Read(
            baseline, baselineRunner.Snapshot);
        Require(!noSlide.Banner.Contains("SLIDE", StringComparison.Ordinal),
            "An unadjusted protection call must not publish a slide tag.");

        PlayOptions left = baseline with { ProtectionSlide = ProtectionSlide.Left };
        using MatchRunner leftRunner = PlayDrill.Create(left);
        ProtectionRead leftRead = PlayProtectionArt.Read(left, leftRunner.Snapshot);
        Require(leftRead.Banner.Contains("SLIDE L", StringComparison.Ordinal),
            $"A left slide must appear in the protection read, got '{leftRead.Banner}'.");
        Require(leftRead.Protectors == noSlide.Protectors && leftRead.BoxTotal == noSlide.BoxTotal &&
            leftRead.Mike == noSlide.Mike,
            "A protection slide must not change the protector or box counts.");

        PlayOptions right = baseline with { ProtectionSlide = ProtectionSlide.Right };
        using MatchRunner rightRunner = PlayDrill.Create(right);
        ProtectionRead rightRead = PlayProtectionArt.Read(right, rightRunner.Snapshot);
        Require(rightRead.Banner.Contains("SLIDE R", StringComparison.Ordinal) &&
            !rightRead.Banner.Contains("SLIDE L", StringComparison.Ordinal),
            $"A right slide must publish only its own direction, got '{rightRead.Banner}'.");

        PlayOptions center = baseline with { ProtectionSlide = ProtectionSlide.Center };
        using MatchRunner centerRunner = PlayDrill.Create(center);
        ProtectionRead centerRead = PlayProtectionArt.Read(
            center, centerRunner.Snapshot);
        Require(centerRead.Banner.Contains("SLIDE C", StringComparison.Ordinal),
            $"A center slide must appear in the protection read, got '{centerRead.Banner}'.");
        return 1;
    }

    private static int CheckMotionStrength(
        PlayDefinition slants, PlayDefinition verticals, PlayDefinition defense)
    {
        PlayDefinition zoneVariant = ZoneVariant(defense);
        PlayOptions original = CreateOptions(verticals, zoneVariant, attackSign: 1, DefensiveStrengthCall.Auto);
        using MatchRunner originalRunner = PlayDrill.Create(original);
        ProtectionRead before = PlayProtectionArt.Read(
            original, originalRunner.Snapshot);

        PlaySlot[] motionedSlots = [.. verticals.Slots.Select(slot => slot.Slot switch
        {
            3 => slot with { AlignmentMeters = new System.Numerics.Vector2(0f, -22f) },
            5 => slot with { AlignmentMeters = new System.Numerics.Vector2(-0.5f, -9f) },
            _ => slot
        })];
        PlayDefinition motionedOffense = verticals with { Slots = motionedSlots };
        (StrengthSide side, _) = DefensiveStrength.Detect(motionedOffense);
        Require(side == StrengthSide.Right,
            "The two-receiver shift must flip the detected strength to the right.");
        PlayOptions motioned = original with { Offense = motionedOffense };
        using MatchRunner motionedRunner = PlayDrill.Create(motioned);
        DefensiveStrengthState strength = DefensiveStrength.Resolve(motioned);
        Require(strength.Mirrored, "An eligible defense must mirror the motioned strength.");
        ProtectionRead after = PlayProtectionArt.Read(motioned, motionedRunner.Snapshot);
        Require(after.BoxLeft == before.BoxRight && after.BoxRight == before.BoxLeft &&
            after.BoxTotal == before.BoxTotal,
            "Motion that flips strength must swap the box counts by run side.");
        Require(after.Mike is not null,
            "The motioned front must still publish a protection reference.");

        PlayOptions slantsOptions = CreateOptions(slants, defense, attackSign: 1, DefensiveStrengthCall.Auto);
        using MatchRunner slantsRunner = PlayDrill.Create(slantsOptions);
        ProtectionRead left = PlayProtectionArt.Read(
            slantsOptions, slantsRunner.Snapshot);
        Require(left.BoxLeft > left.BoxRight, "The dime front must overload the left side before motion.");
        return 1;
    }

    private static PlayDefinition ZoneVariant(PlayDefinition defense)
    {
        PlayAssignment[] assignments = [.. defense.Assignments.Select(assignment =>
            assignment.Kind == AssignmentKind.ManCover
                ? assignment with
                {
                    Kind = AssignmentKind.ZoneCover,
                    TargetSlot = -1,
                    ZoneCenter = new System.Numerics.Vector2(5f, 0f),
                    DepthMeters = 6f
                }
                : assignment)];
        return defense with { Assignments = assignments };
    }

    private static int CheckProductionView(
        Node3D host, PlayDefinition slants, PlayDefinition verticals, PlayDefinition levels,
        PlayDefinition outsideZone, PlayDefinition bubble, PlayDefinition base43, PlayDefinition dimePressure)
    {
        var world = new Node3D { Name = "AssignmentArtCheckWorld" };
        host.AddChild(world);
        try
        {
            PlayOptions options = CreateOptions(slants, base43, attackSign: 1, DefensiveStrengthCall.Auto);
            using MatchRunner runner = PlayDrill.Create(options);
            MatchSnapshot snapshot = runner.Snapshot;
            var motions = new Dictionary<PlayerId, PracticeMotion>();
            PlaySetup viewSetup = LiveKickPresentationSupport.CreateSetup(options);
            var view = new PlayView(world, snapshot, SimulationConfiguration.Default, viewSetup, options,
                new Color("#3c83c6"), new Color("#c55730"));
            view.SetManualControl(PlayDrill.QuarterbackId, controllingDefense: false);
            view.SetOptions(options);
            view.Reset(snapshot);
            PlayOptions current = options;
            MatchSnapshot currentSnapshot = snapshot;
            TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
            RosterPlayerDefinition rosterReceiver = catalog.Teams[0].Roster.First(
                static player => player.PrimaryRole == PositionRole.Receiver);
            RosterPlayerDefinition rosterMike = catalog.Teams[0].Roster.First(
                static player => player.PrimaryRole == PositionRole.Linebacker);
            if (!view.ActorsForCheck.TryGetValue(new PlayerId(3), out ContactActor? receiverActor) ||
                !view.ActorsForCheck.TryGetValue(new PlayerId(17), out ContactActor? mikeActor))
            {
                throw new InvalidOperationException("The receiver and Mike actors must exist for the identity checks.");
            }

            receiverActor.SetRosterIdentity(new ActorRosterIdentity(
                new PlayerId(3), rosterReceiver, "WR", 1f));
            mikeActor.SetRosterIdentity(new ActorRosterIdentity(
                new PlayerId(17), rosterMike, "LB", 1f));
            PresentPreSnap(view, current, currentSnapshot, motions, selectedTarget: new PlayerId(3));
            int checks = CheckPreSnapArt(view, currentSnapshot);
            checks += CheckReceiverBadges(view, current, rosterReceiver);
            checks += CheckInspectText(view, current, currentSnapshot, motions, rosterMike);

            // GF-11 follow-up: cutaway cameras hide every floating identity label and restore them untouched.
            bool labelBefore = receiverActor.IdentityVisible;
            view.SetIdentityLabelsVisible(false);
            Require(!view.IdentityLabelsVisible && !receiverActor.IdentityVisible && !mikeActor.IdentityVisible,
                "SetIdentityLabelsVisible(false) must hide every floating identity label.");
            view.SetIdentityLabelsVisible(true);
            Require(view.IdentityLabelsVisible && receiverActor.IdentityVisible == labelBefore,
                "SetIdentityLabelsVisible(true) must restore the label state it hid.");
            checks++;
            view.GamepadReceiverPrompts = PracticeInput.ReceiverPromptDevice(
                new InputEventJoypadButton { Pressed = true, ButtonIndex = JoyButton.A });
            PresentPreSnap(view, current, currentSnapshot, motions, selectedTarget: new PlayerId(3));
            Require(view.ReceiverBadgeText(new PlayerId(3)).StartsWith("B ", StringComparison.Ordinal),
                "Gamepad input must switch the second receiver from 2 to B.");
            view.GamepadReceiverPrompts = PracticeInput.ReceiverPromptDevice(
                new InputEventKey { Pressed = true, PhysicalKeycode = Key.Key2 });
            PresentPreSnap(view, current, currentSnapshot, motions, selectedTarget: new PlayerId(3));
            Require(view.ReceiverBadgeText(new PlayerId(3)).StartsWith("2 ", StringComparison.Ordinal),
                "Keyboard input must restore the second receiver to 2.");
            view.GamepadReceiverPrompts = null;
            checks += CheckOwnershipGating(view, current, currentSnapshot, motions);
            checks += CheckAudible(view, verticals, base43, motions);
            checks += CheckFlippedPlay(view, slants, base43, motions);
            checks += CheckMotionTrace(view, verticals, base43, motions);
            checks += CheckBranches(view, levels, base43, motions);
            checks += CheckRunArt(view, outsideZone, dimePressure, motions);

            PlayOptions option = CreateOptions(bubble, dimePressure, attackSign: -1, DefensiveStrengthCall.Auto);
            using MatchRunner optionRunner = PlayDrill.Create(option);
            view.SetOptions(option);
            view.Reset(optionRunner.Snapshot);
            PresentPreSnap(view, option, optionRunner.Snapshot, motions, selectedTarget: null);
            Require(Row(view, new PlayerId(bubble.ReadTargetSlot + 1)).Branch &&
                view.OffenseArtIconCount >= 2 && view.OffenseArtLabelCount == 0,
                "The mirrored RPO must render both the carry and the authored pass-read branch as icons, not text.");
            checks++;

            view.SetOptions(current);
            view.Reset(currentSnapshot);
            view.SetManualControl(PlayDrill.QuarterbackId, controllingDefense: false);
            view.SetFrame(new PlayFrameState(PlayPhase.Live, current, null, string.Empty, null, null)
            {
                SelectedTarget = new PlayerId(3)
            });
            view.Present(currentSnapshot, currentSnapshot, 1, motions, false, CommandRejection.None,
                "snap cleanup");
            Require(!view.OffenseAssignmentArtVisible && !view.ProtectionArtVisible &&
                view.OffenseArtLabelCount == 0 && view.OffenseArtIconCount == 0,
                "The assignment and protection art must clear on the snap.");
            string clearedBadge = view.ReceiverBadgeText(new PlayerId(3));
            Require(!clearedBadge.Contains('\n'), "Pre-snap receiver labels must clear at the snap.");
            Require(!receiverActor.IdentityVisible,
                "A live throw binding must not bring back the pre-snap roster name as a second label.");

            view.SetFrame(new PlayFrameState(PlayPhase.Result, current, null, string.Empty, null, null));
            view.Present(currentSnapshot, currentSnapshot, 1, motions, false, CommandRejection.None,
                "dead ball cleanup");
            Require(!view.OffenseAssignmentArtVisible && !view.ProtectionArtVisible &&
                view.VisibleReceiverBadgeCount == 0,
                "The art and receiver badges must be gone at the dead ball.");
            return checks;
        }
        finally
        {
            host.RemoveChild(world);
            world.QueueFree();
        }
    }

    private static int CheckPreSnapArt(PlayView view, MatchSnapshot snapshot)
    {
        Require(view.OffenseAssignmentArtVisible,
            "The human offense must see its own assignment art before the snap.");
        Require(view.ProtectionArtVisible,
            "The human offense must see the protection reference before the snap.");
        Require(view.OffenseArtRows.Count == 11,
            "A full-field play must publish one assignment row per offensive player.");
        OffenseArtRow target = Row(view, new PlayerId(3));
        Require(target.Family == OffenseArtFamily.Primary && target.Tag == "TGT" &&
            target.Route == RouteKind.Slant,
            "The selected slant must publish the primary target diamond and TGT tag.");
        Require(Row(view, new PlayerId(2)).Family == OffenseArtFamily.Checkdown &&
            Row(view, new PlayerId(2)).Tag == "CHK",
            "The running back must publish the checkdown release branch.");
        Require(Row(view, new PlayerId(4)).Family == OffenseArtFamily.Secondary &&
            Row(view, new PlayerId(4)).Tag == "SEC" && Row(view, new PlayerId(4)).Route == RouteKind.Dig,
            "The far receiver must publish the secondary dig.");
        Require(Row(view, new PlayerId(7)).Family == OffenseArtFamily.PassProtect &&
            Row(view, new PlayerId(7)).Tag == "PRO",
            "The center must publish the pass-protection marker.");
        Require(Row(view, new PlayerId(3)).Branch == false,
            "A slant is a straight stem and must not claim a break branch.");

        PlayerSnapshot committed = snapshot.Players.Single(player => player.PlayerId == new PlayerId(3));
        Require(Distance(target.AnchorMeters, committed.PositionMeters) < PositionToleranceMeters,
            "The route anchor must use the committed pre-snap pose.");
        Require(view.ProtectionBoxTotal == 7 && view.ProtectionBoxLeft == 3 &&
            view.ProtectionBoxRight == 3 && view.ProtectionBoxMiddle == 1,
            "The balanced 4-3 front must read BOX 7 · L3 R3 M1.");
        Require(view.ProtectionMike == new PlayerId(17),
            "The balanced 4-3 Mike must be the middle linebacker over the ball.");
        Require(view.ProtectionProtectors == 5,
            "The shotgun protection must publish five protectors.");
        Require(view.ProtectionMikeRingVisible && !view.ProtectionBannerVisible && !view.ProtectionMikeLabelVisible &&
            view.OffenseArtLabelCount == 0,
            "GF-10: the default pre-snap art marks the Mike with a ring and draws no BOX/MIKE/RUN text.");
        return 1;
    }

    private static int CheckInspectText(
        PlayView view, PlayOptions options, MatchSnapshot snapshot,
        IReadOnlyDictionary<PlayerId, PracticeMotion> motions, RosterPlayerDefinition rosterMike)
    {
        view.SetPlayArtInspect(true);
        PresentPreSnap(view, options, snapshot, motions, selectedTarget: new PlayerId(3));
        Require(view.ProtectionBannerVisible && view.ProtectionMikeLabelVisible &&
            view.ProtectionBannerText.Contains("MIKE", StringComparison.Ordinal) &&
            view.ProtectionBannerText.Contains("BOX 7", StringComparison.Ordinal),
            "Inspect mode must restore the Mike reference and the box count text.");
        Require(view.ProtectionMikeLabelText.Contains("MIKE", StringComparison.Ordinal) &&
            view.ProtectionMikeLabelText.Contains(
                FormattableString.Invariant($"#{rosterMike.JerseyNumber}"), StringComparison.Ordinal) &&
            view.ProtectionMikeLabelText.Contains(
                ActorRosterIdentity.FormatShortName(rosterMike.Name), StringComparison.Ordinal),
            "Inspect mode must publish the roster identity above the designated defender.");
        view.SetPlayArtInspect(false);
        PresentPreSnap(view, options, snapshot, motions, selectedTarget: new PlayerId(3));
        Require(!view.ProtectionBannerVisible && !view.ProtectionMikeLabelVisible,
            "Leaving inspect mode must hide the text again.");
        return 1;
    }

    private static int CheckReceiverBadges(
        PlayView view, PlayOptions options, RosterPlayerDefinition receiver)
    {
        IReadOnlyList<PlayerId> eligible = ForwardPassEligibility.EligibleReceivers(options);
        Require(eligible.Count == view.ReceiverBadgePlayers.Count,
            "Every eligible receiver must receive one active binding.");
        for (int index = 0; index < eligible.Count; index++)
        {
            string expected = PlayControls.ReceiverBadgeLabel(index, PracticeInput.IsJoypadConnected);
            string text = view.ReceiverBadgeText(eligible[index]);
            Require(text.StartsWith(expected + " ", StringComparison.Ordinal),
                $"Receiver P{eligible[index].Value} must start with binding '{expected}', read '{text}'.");
            Require(!text.Contains('\n') && !text.Contains('#', StringComparison.Ordinal) &&
                !text.Contains('·', StringComparison.Ordinal),
                $"GF-09: a pre-snap receiver label is binding plus last name only, read '{text}'.");
        }

        string target = view.ReceiverBadgeText(new PlayerId(3));
        string lastName = ActorRosterIdentity.FormatLastName(receiver.Name);
        Require(target.EndsWith(" " + lastName, StringComparison.Ordinal) &&
            !target.Contains("TGT", StringComparison.Ordinal) &&
            !target.Contains("SLANT", StringComparison.Ordinal),
            "The selected receiver label must be the last name only; the slant reads from the route line.");
        Require(lastName.Length > 0 && !lastName.Contains(' ', StringComparison.Ordinal) &&
            ActorRosterIdentity.FormatLastName("Miro Naylor") == "Naylor" &&
            ActorRosterIdentity.FormatLastName("Cher") == "Cher" &&
            ActorRosterIdentity.FormatLastName(" ") == "Player",
            "FormatLastName must return the final name part and fall back safely.");
        return 1;
    }

    private static int CheckOwnershipGating(
        PlayView view, PlayOptions options, MatchSnapshot snapshot,
        IReadOnlyDictionary<PlayerId, PracticeMotion> motions)
    {
        view.SetManualControl(new PlayerId(options.Offense.Slots.Count + 1), controllingDefense: true);
        view.Present(snapshot, snapshot, 1, motions, false, CommandRejection.None, "defense art");
        Require(!view.ProtectionArtVisible && !view.OffenseAssignmentArtVisible && view.DefenseArtVisible,
            "A human on defense must see defensive art only, never the offense's assignment/protection read.");
        view.SetManualControl(PlayDrill.QuarterbackId, controllingDefense: false);
        view.Present(snapshot, snapshot, 1, motions, false, CommandRejection.None, "offense art");
        Require(view.ProtectionArtVisible && view.OffenseAssignmentArtVisible,
            "Control returning to the offense must restore its assignment/protection read.");
        return 1;
    }

    private static int CheckAudible(
        PlayView view, PlayDefinition verticals, PlayDefinition defense,
        IReadOnlyDictionary<PlayerId, PracticeMotion> motions)
    {
        PlayOptions changed = CreateOptions(verticals, defense, attackSign: 1, DefensiveStrengthCall.Auto);
        using MatchRunner runner = PlayDrill.Create(changed);
        MatchSnapshot snapshot = runner.Snapshot;
        view.SetOptions(changed);
        view.Reset(snapshot);
        PresentPreSnap(view, changed, snapshot, motions, selectedTarget: new PlayerId(3));
        Require(Row(view, new PlayerId(3)).Route == RouteKind.Streak &&
            Row(view, new PlayerId(3)).Family == OffenseArtFamily.Primary &&
            Row(view, new PlayerId(3)).Tag == "TGT",
            "An audible to verticals must replace the slant with the selected streak.");
        Require(!view.OffenseArtRows.Any(
                static row => row.Kind is AssignmentKind.PassRoute or AssignmentKind.CheckRelease &&
                    row.Route == RouteKind.Slant),
            "The previous slant must disappear after the audible.");
        Require(Row(view, new PlayerId(3)).LabelText == "TGT STREAK" &&
            !view.ReceiverBadgeText(new PlayerId(3)).Contains("STREAK", StringComparison.Ordinal),
            "The route row must follow the committed audible while the badge stays name-only.");
        return 1;
    }

    private static int CheckFlippedPlay(
        PlayView view, PlayDefinition offense, PlayDefinition defense,
        IReadOnlyDictionary<PlayerId, PracticeMotion> motions)
    {
        PlayOptions flipped = CreateOptions(offense, defense, attackSign: -1, DefensiveStrengthCall.Auto);
        using MatchRunner runner = PlayDrill.Create(flipped);
        MatchSnapshot snapshot = runner.Snapshot;
        view.SetOptions(flipped);
        view.Reset(snapshot);
        view.SetManualControl(PlayDrill.QuarterbackId, controllingDefense: false);
        PresentPreSnap(view, flipped, snapshot, motions, selectedTarget: new PlayerId(3));
        OffenseArtRow target = Row(view, new PlayerId(3));
        Require(target.Route == RouteKind.Slant && target.Family == OffenseArtFamily.Primary &&
            target.Tag == "TGT" && target.AnchorMeters.Y > 10f,
            "A flipped play must mirror the committed receiver anchor and keep the primary target symbol.");
        Require(view.OffenseAssignmentArtVisible && view.ProtectionArtVisible,
            "A flipped play must keep both pre-snap overlays visible.");
        Require(view.ProtectionBoxTotal == 7 && view.ProtectionBoxLeft == 3 &&
            view.ProtectionBoxRight == 3,
            "A flipped play must keep the same play-relative box count.");
        int bindingIndex = PlayOffenseArt.BindingIndex(flipped, new PlayerId(3));
        Require(bindingIndex >= 0, "The flipped play must keep the receiver eligible.");
        string expectedBinding = PlayControls.ReceiverBadgeLabel(bindingIndex, PracticeInput.IsJoypadConnected);
        Require(view.ReceiverBadgeText(new PlayerId(3)).StartsWith(expectedBinding + " ", StringComparison.Ordinal),
            "A flipped play must keep the receiver's active binding.");

        PlayOptions mirrored = CreateOptions(offense, defense, attackSign: 1, DefensiveStrengthCall.Flip);
        using MatchRunner mirroredRunner = PlayDrill.Create(mirrored);
        MatchSnapshot mirroredSnapshot = mirroredRunner.Snapshot;
        view.SetOptions(mirrored);
        view.Reset(mirroredSnapshot);
        view.SetManualControl(PlayDrill.QuarterbackId, controllingDefense: false);
        PresentPreSnap(view, mirrored, mirroredSnapshot, motions, selectedTarget: new PlayerId(3));
        Require(view.ProtectionBannerText.Contains("BOX 7", StringComparison.Ordinal) &&
            !view.ProtectionBannerText.Contains("STRONG", StringComparison.Ordinal),
            "The protection banner must retain the committed box total after the strength flip.");
        Require(view.ProtectionMike == new PlayerId(17),
            "A mirrored 4-3 front must keep the middle linebacker as Mike.");
        Require(Row(view, new PlayerId(3)).Route == RouteKind.Slant,
            "A defensive flip must not change the committed offensive route.");
        return 1;
    }

    private static int CheckMotionTrace(
        PlayView view, PlayDefinition verticals, PlayDefinition defense, IReadOnlyDictionary<PlayerId, PracticeMotion> motions)
    {
        PlayOptions options = CreateOptions(verticals, defense, attackSign: 1, DefensiveStrengthCall.Auto);
        using MatchRunner runner = PlayDrill.Create(options);
        MatchSnapshot snapshot = runner.Snapshot;
        MatchSnapshot moved = MovePlayer(snapshot, new PlayerId(4), new FieldPoint(0f, MotionShiftMeters, 0f));
        view.SetOptions(options);
        view.Reset(moved);
        view.SetManualControl(PlayDrill.QuarterbackId, controllingDefense: false);
        PresentPreSnap(view, options, moved, motions, selectedTarget: new PlayerId(4));
        OffenseArtRow row = Row(view, new PlayerId(4));
        Require(row.MotionMeters > MotionShiftMeters - 0.05f,
            "A committed pre-snap shift must publish its planar motion distance.");
        Require(view.OffenseArtMotionTraceCount > 0,
            "A committed pre-snap shift must draw a motion trace.");
        Require(view.OffenseArtIconCount > 0 && view.OffenseArtLabelCount == 0,
            "The motion trace must draw as an icon without a MOTION text label.");
        view.SetPlayArtInspect(true);
        PresentPreSnap(view, options, moved, motions, selectedTarget: new PlayerId(4));
        Require(view.OffenseArtLabelCount > 0, "Inspect mode must restore the MOTION label.");
        view.SetPlayArtInspect(false);

        PlaySlot slot = verticals.Slots.Single(static candidate => candidate.Slot == 3);
        PlayAssignment assignment = verticals.Assignments.Single(static candidate => candidate.Slot == 3);
        MatchSnapshot crossed = MovePlayer(snapshot, new PlayerId(4),
            new FieldPoint(0f, -slot.AlignmentMeters.Y - 1f, 0f));
        Vector3[] path = PlayRouteGeometry.RouteWorldPoints(options, slot, assignment, crossed);
        Require(path[^1].Z < path[0].Z,
            "A receiver shifted across the formation must break his post back inside from the committed side.");
        return 1;
    }

    private static int CheckBranches(
        PlayView view, PlayDefinition levels, PlayDefinition defense,
        IReadOnlyDictionary<PlayerId, PracticeMotion> motions)
    {
        PlayOptions options = CreateOptions(levels, defense, attackSign: 1, DefensiveStrengthCall.Auto);
        using MatchRunner runner = PlayDrill.Create(options);
        MatchSnapshot snapshot = runner.Snapshot;
        view.SetOptions(options);
        view.Reset(snapshot);
        view.SetManualControl(PlayDrill.QuarterbackId, controllingDefense: false);
        PresentPreSnap(view, options, snapshot, motions, selectedTarget: new PlayerId(3));
        Require(Row(view, new PlayerId(2)).Family == OffenseArtFamily.Checkdown &&
            Row(view, new PlayerId(2)).Branch,
            "The check-release assignment must publish a release branch.");
        Require(view.OffenseArtRows.Any(static row => row.Kind == AssignmentKind.PassRoute && row.Branch),
            "A breaking route must publish its break branch marker.");
        Require(view.OffenseArtBranchCount >= 2,
            "The levels concept must publish both check-release and break branches.");
        return 1;
    }

    private static int CheckRunArt(
        PlayView view, PlayDefinition outsideZone, PlayDefinition defense,
        IReadOnlyDictionary<PlayerId, PracticeMotion> motions)
    {
        PlayOptions options = CreateOptions(outsideZone, defense, attackSign: 1, DefensiveStrengthCall.Auto);
        using MatchRunner runner = PlayDrill.Create(options);
        MatchSnapshot snapshot = runner.Snapshot;
        view.SetOptions(options);
        view.Reset(snapshot);
        view.SetManualControl(PlayDrill.QuarterbackId, controllingDefense: false);
        PresentPreSnap(view, options, snapshot, motions, selectedTarget: null);
        Require(view.ProtectionFront == "RUN" && view.ProtectionRunSide == "LEFT",
            "Outside zone must publish a left run side.");
        Require(view.ProtectionRunBlockers == 9 && view.ProtectionRunBlockersRunSide > 0,
            "The run concept must publish its run-blocking numbers.");
        Require(view.OffenseArtRows.Count(static row => row.Kind == AssignmentKind.RunBlock) == 9,
            "Every run blocker must publish a BLK assignment row.");
        Require(view.OffenseArtRows.Any(static row => row.Kind == AssignmentKind.Carry && row.Tag == "RUN"),
            "The carry must publish a RUN path marker.");
        Require(view.OffenseArtIconCount > 0 && view.OffenseArtLabelCount == 0 && !view.ProtectionBannerVisible,
            "The run lane must draw as lines and icons without RUN/BLK text.");
        view.SetPlayArtInspect(true);
        PresentPreSnap(view, options, snapshot, motions, selectedTarget: null);
        Require(view.OffenseArtLabelCount > 0, "Inspect mode must restore the RUN label.");
        Require(view.ProtectionBannerVisible &&
            view.ProtectionBannerText.Contains("RUN LEFT", StringComparison.Ordinal) &&
            view.ProtectionBannerText.Contains("BLK", StringComparison.Ordinal),
            "Inspect mode must publish the run side and blocking numbers.");
        view.SetPlayArtInspect(false);
        return 1;
    }

    private static void PresentPreSnap(
        PlayView view, PlayOptions options, MatchSnapshot snapshot,
        IReadOnlyDictionary<PlayerId, PracticeMotion> motions, PlayerId? selectedTarget)
    {
        view.SetFrame(new PlayFrameState(PlayPhase.PreSnap, options, null, string.Empty, null, null)
        {
            SelectedTarget = selectedTarget
        });
        view.Present(snapshot, snapshot, 1, motions, false, CommandRejection.None, "assignment art");
    }

    private static MatchSnapshot MovePlayer(MatchSnapshot snapshot, PlayerId player, FieldPoint offset)
    {
        PlayerSnapshot[] players = [.. snapshot.Players];
        for (int index = 0; index < players.Length; index++)
        {
            if (players[index].PlayerId != player)
            {
                continue;
            }

            PlayerSnapshot original = players[index];
            players[index] = new PlayerSnapshot(original.EntityId, original.PlayerId, original.TeamId,
                original.PositionMeters + offset, original.VelocityMetersPerSecond, original.HeadingRadians);
            return new MatchSnapshot(snapshot.MatchId, snapshot.Tick, players, snapshot.Passing,
                snapshot.Contact, snapshot.Intelligence);
        }

        throw new InvalidOperationException($"The committed roster does not contain P{player.Value}.");
    }

    private static OffenseArtRow Row(PlayView view, PlayerId player) =>
        view.OffenseArtRows.Single(row => row.Player == player);

    private static PlayOptions CreateOptions(
        PlayDefinition offense, PlayDefinition defense, int attackSign, DefensiveStrengthCall call)
    {
        float lineOfScrimmage = (25f - 50f) * (float)FootballUnits.MetersPerYard * attackSign;
        return new PlayOptions(offense, defense, defense.Shell ?? CoverageShell.Man, 42,
            ScriptedQuarterback: true, AbilityOverrides: null, IncludeDecisionDiagnostics: false,
            LineOfScrimmageXMeters: lineOfScrimmage, AttackSign: attackSign, FullField: true)
        {
            DefensiveStrengthCall = call
        };
    }

    private static PlayDefinition Load(PlaySetup setup, string id, bool offense) =>
        PlaybookLoader.LoadFile(Path.Combine(setup.PlaysRoot,
            id + (offense ? ".offense.json" : ".defense.json")));

    private static float Distance(FieldPoint first, FieldPoint second)
    {
        float x = first.X - second.X;
        float y = first.Y - second.Y;
        return MathF.Sqrt(x * x + y * y);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
