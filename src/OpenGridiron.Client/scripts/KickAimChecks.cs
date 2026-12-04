// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Teams;
using FieldPoint = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Headless evidence for issue #38. Exercises the production kick meter, the committed resolver and
/// the read-only aim guide: profile selection, keyboard/gamepad timing parity, short versus long
/// attempts, off-center input, the honest calm-wind cue, seeded make/miss and coin-toss clearance.
/// </summary>
internal static class KickAimChecks
{
    private static readonly Color Accent = new("#f7cc1c");

    public static void Run(Node3D host, ExhibitionController controller)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(controller);
        ExhibitionSnapshot baseSnapshot = controller.Match.Snapshot;
        var resolver = new SpecialTeamsResolver(
            baseSnapshot.Config.Ruleset,
            team => team == TeamSide.Home
                ? DepthChartResolver.SelectKickerPlayer(controller.HomeTeam).Kicker!
                : DepthChartResolver.SelectKickerPlayer(controller.AwayTeam).Kicker!,
            team => team == TeamSide.Home
                ? DepthChartResolver.SelectPunterPlayer(controller.HomeTeam).Kicker!
                : DepthChartResolver.SelectPunterPlayer(controller.AwayTeam).Kicker!);

        ExhibitionSnapshot fieldGoal32 = FieldGoalSnapshot(baseSnapshot, ownYards: 85);
        ExhibitionSnapshot fieldGoal45 = FieldGoalSnapshot(baseSnapshot, ownYards: 72);
        ExhibitionSnapshot fieldGoal55 = FieldGoalSnapshot(baseSnapshot, ownYards: 62);
        ExhibitionSnapshot punt = baseSnapshot with
        {
            Phase = ExhibitionPhase.PreSnap,
            Possession = TeamSide.Home,
            KickingTeam = TeamSide.Home,
            DownDistance = baseSnapshot.DownDistance with
            {
                Down = 4,
                IsKickoff = false,
                IsTryAttempt = false,
                AttackSign = 1,
                LineOfScrimmageYardsFromOwnGoal = 34
            }
        };
        ExhibitionSnapshot kickoff = baseSnapshot with
        {
            Phase = ExhibitionPhase.PreSnap,
            Possession = TeamSide.Home,
            KickingTeam = TeamSide.Home,
            DownDistance = baseSnapshot.DownDistance with { IsKickoff = true, AttackSign = 1 }
        };
        ExhibitionSnapshot extraPoint = baseSnapshot with
        {
            Phase = ExhibitionPhase.PreSnap,
            Possession = TeamSide.Home,
            KickingTeam = TeamSide.Home,
            DownDistance = baseSnapshot.DownDistance with
            {
                Down = 0,
                IsKickoff = false,
                IsTryAttempt = true,
                AttackSign = 1,
                LineOfScrimmageYardsFromOwnGoal = 85
            }
        };

        ExhibitionKickMeter meter = controller.KickMeter;
        meter.Close();
        try
        {
            CheckProfiles(meter, fieldGoal32, punt, kickoff, extraPoint);
            CheckConditionsAndDistance(meter, fieldGoal32, fieldGoal55);
            CheckAim(meter, fieldGoal45);
            CheckKeyboardGamepadParity(host, meter, fieldGoal45);
            CheckSeededAuthorityOutcomes(resolver, fieldGoal45);
            CheckAimGuide(host, fieldGoal45, resolver);
            CheckCoinTossClearance(controller, fieldGoal32);
        }
        finally
        {
            meter.Close();
            controller.Hud.HideCoinToss();
            controller.Hud.HideBanner();
        }

        GD.Print("OPENGRIDIRON_KICK_AIM_OK profiles=5 wind=calm timing=keyboard+pad " +
            "distance=short-long aim=off-center seeded=make+miss coinToss=clear");
    }

    private static void CheckProfiles(ExhibitionKickMeter meter, ExhibitionSnapshot fieldGoal,
        ExhibitionSnapshot punt, ExhibitionSnapshot kickoff, ExhibitionSnapshot extraPoint)
    {
        Require(meter.Open(fieldGoal, KickKind.FieldGoal, "32 YD FIELD GOAL", Accent), "Field goal meter must open.");
        KickMeterReadout fg = RequireReadout(meter, "field goal");
        Require(fg.Profile == "FIELD GOAL" && fg.Style == "PLACEMENT", $"Field goal profile was {fg.Profile}/{fg.Style}.");
        Require(fg.Attempt.Contains("32 YD", StringComparison.Ordinal), $"Field goal attempt text was '{fg.Attempt}'.");
        // The authority has no wind term, so the meter must read calm and never imply a speed or drift.
        Require(fg.Wind == "WIND: CALM" && !fg.Wind.Contains("MPH", StringComparison.Ordinal) &&
            !fg.Wind.Any(char.IsDigit),
            $"The meter must state the committed truth: calm, with no authoritative wind term (got '{fg.Wind}').");
        Require(!fg.HasAuthoritativeWind, "This base must not claim an authoritative wind vector.");

        Require(meter.Open(punt, KickKind.Punt, "PUNT", Accent), "Punt meter must open.");
        KickMeterReadout puntReadout = RequireReadout(meter, "punt");
        Require(puntReadout.Profile == "PUNT" && puntReadout.Style == "PLACEMENT",
            $"Punt profile was {puntReadout.Profile}/{puntReadout.Style}.");

        Require(meter.Open(kickoff, KickKind.Kickoff, "KICKOFF", Accent), "Kickoff meter must open.");
        KickMeterReadout kickoffReadout = RequireReadout(meter, "kickoff");
        Require(kickoffReadout.Profile == "KICKOFF" && kickoffReadout.Style == "DEEP",
            $"Kickoff profile was {kickoffReadout.Profile}/{kickoffReadout.Style}.");
        Require(kickoffReadout.Attempt.Contains("LANDING ZONE", StringComparison.Ordinal),
            $"Kickoff attempt text was '{kickoffReadout.Attempt}'.");

        Require(meter.Open(kickoff, KickKind.OnsideKick, "ONSIDE KICK", Accent), "Onside meter must open.");
        KickMeterReadout onside = RequireReadout(meter, "onside");
        Require(onside.Profile == "ONSIDE KICK" && onside.Style == "SQUIB",
            $"Onside profile was {onside.Profile}/{onside.Style}.");
        Require(onside.Attempt.Contains("RESTRAINING LINE", StringComparison.Ordinal),
            $"Onside attempt text was '{onside.Attempt}'.");
        KickIntent onsideIntent = ExhibitionKickMeter.BuildIntent(KickKind.OnsideKick, 1f, 0, 0);
        Require(onsideIntent.IsValid() && onsideIntent.Power <= 0.68f,
            "The onside intent must stay inside the squib power envelope.");

        Require(meter.Open(extraPoint, KickKind.ExtraPoint, "EXTRA POINT", Accent), "PAT meter must open.");
        KickMeterReadout pat = RequireReadout(meter, "PAT");
        Require(pat.Profile == "EXTRA POINT" && pat.Style == "PLACEMENT",
            $"PAT profile was {pat.Profile}/{pat.Style}.");
        Require(pat.Attempt.Contains("32 YD", StringComparison.Ordinal), $"PAT attempt text was '{pat.Attempt}'.");
    }

    private static void CheckConditionsAndDistance(ExhibitionKickMeter meter, ExhibitionSnapshot shortAttempt,
        ExhibitionSnapshot longAttempt)
    {
        Require(meter.Open(shortAttempt, KickKind.FieldGoal, "32 YD FIELD GOAL", Accent), "Short attempt meter must open.");
        meter.SetPowerForCheck(1f);
        KickMeterReadout shortReadout = RequireReadout(meter, "short attempt");

        Require(meter.Open(longAttempt, KickKind.FieldGoal, "55 YD FIELD GOAL", Accent), "Long attempt meter must open.");
        meter.SetPowerForCheck(0.70f);
        KickMeterReadout longReadout = RequireReadout(meter, "long attempt");

        Require(shortReadout.Attempt != longReadout.Attempt,
            "Distance must change the attempt label.");
        Require(shortReadout.PowerReaches && shortReadout.Verdict.Contains("REACHES", StringComparison.Ordinal),
            $"A full-power 32-yard attempt should reach: {shortReadout.Distance} / {shortReadout.Verdict}.");
        Require(!longReadout.PowerReaches && longReadout.Verdict.Contains("SHORT", StringComparison.Ordinal),
            $"A 70% 55-yard attempt should read short: {longReadout.Distance} / {longReadout.Verdict}.");
        Require(longReadout.RequiredYards > shortReadout.RequiredYards,
            "The long attempt must publish a longer required distance.");

        ExhibitionSnapshot rainy = shortAttempt with
        {
            Config = shortAttempt.Config with { WeatherProfile = "rain" }
        };
        Require(meter.Open(rainy, KickKind.FieldGoal, "32 YD FIELD GOAL", Accent), "Rain-profile meter must open.");
        KickMeterReadout rain = RequireReadout(meter, "rain profile");
        Require(rain.Weather.Contains("RAIN", StringComparison.Ordinal),
            $"The weather profile must surface from config, not be invented: '{rain.Weather}'.");
        Require(!rain.HasAuthoritativeWind,
            "Changing the weather profile must not fabricate an authoritative wind vector.");
    }

    private static void CheckAim(ExhibitionKickMeter meter, ExhibitionSnapshot fieldGoal)
    {
        Require(meter.Open(fieldGoal, KickKind.FieldGoal, "45 YD FIELD GOAL", Accent), "Aim meter must open.");
        meter.SetPowerForCheck(1f);
        meter.ConfirmForCheck();
        Require(meter.IsAccuracyStageForCheck, "The first confirm must enter the timing sweep.");
        meter.SetAccuracyForCheck(0f);
        meter.SetAimForCheck(0f);
        KickMeterReadout centered = RequireReadout(meter, "centered aim");
        Require(centered.AimOnTarget && centered.AimDetail.Contains("ON LINE", StringComparison.Ordinal),
            $"Centered aim must read on line: {centered.AimDetail}");
        Require(centered.AimDetail.Contains("POSTS", StringComparison.Ordinal),
            "The goal aim cue must publish the committed upright opening.");

        meter.SetAimForCheck(-0.18f);
        KickMeterReadout right = RequireReadout(meter, "right aim");
        Require(right.Aim.Contains("RIGHT", StringComparison.Ordinal),
            $"A negative kicker-frame aim must read right: '{right.Aim}'.");
        Require(right.AimDetail.Contains("RIGHT", StringComparison.Ordinal) &&
            right.AimDetail.Contains("OFF TARGET", StringComparison.Ordinal),
            $"An off-center kick must publish its consequence: {right.AimDetail}");
        Require(!right.AimOnTarget, "A 0.18 rad aim offset at 45 yards must leave the upright opening.");
        Require(meter.CurrentIntentForCheck.AimOffsetRadians < -0.15f,
            $"The committed intent must carry the off-center aim: {meter.CurrentIntentForCheck.AimOffsetRadians}.");

        meter.SetAimForCheck(0.18f);
        KickMeterReadout left = RequireReadout(meter, "left aim");
        Require(left.Aim.Contains("LEFT", StringComparison.Ordinal),
            $"A positive kicker-frame aim must read left: '{left.Aim}'.");
        Require(left.AimDetail.Contains("LEFT", StringComparison.Ordinal),
            $"The crossing cue must mirror the aim: {left.AimDetail}");
    }

    private static void CheckKeyboardGamepadParity(Node3D host, ExhibitionKickMeter production,
        ExhibitionSnapshot fieldGoal)
    {
        var keyboard = new ExhibitionKickMeter { PreviewSource = production.PreviewSource };
        var gamepad = new ExhibitionKickMeter { PreviewSource = production.PreviewSource };
        host.AddChild(keyboard);
        host.AddChild(gamepad);
        try
        {
            KickIntent? keyboardIntent = null;
            KickIntent? gamepadIntent = null;
            keyboard.KickSubmitted += intent => keyboardIntent = intent;
            gamepad.KickSubmitted += intent => gamepadIntent = intent;
            Require(keyboard.Open(fieldGoal, KickKind.FieldGoal, "45 YD FIELD GOAL", Accent), "Keyboard meter must open.");
            Require(gamepad.Open(fieldGoal, KickKind.FieldGoal, "45 YD FIELD GOAL", Accent), "Gamepad meter must open.");

            for (int step = 0; step < 12; step++)
            {
                keyboard.StepForCheck(1.0 / 60.0);
                gamepad.StepForCheck(1.0 / 60.0);
            }

            Require(keyboard.PowerForCheck == gamepad.PowerForCheck,
                $"Identical timing must produce identical power: {keyboard.PowerForCheck} vs {gamepad.PowerForCheck}.");
            keyboard.HandleInputForCheck(new InputEventKey { PhysicalKeycode = Key.Space, Pressed = true });
            gamepad.HandleInputForCheck(new InputEventJoypadButton { ButtonIndex = JoyButton.A, Pressed = true });
            Require(keyboard.IsAccuracyStageForCheck && gamepad.IsAccuracyStageForCheck,
                "Space and gamepad A must enter the same timing stage.");

            for (int step = 0; step < 9; step++)
            {
                keyboard.StepForCheck(1.0 / 60.0);
                gamepad.StepForCheck(1.0 / 60.0);
            }

            Require(keyboard.AccuracyForCheck == gamepad.AccuracyForCheck,
                $"Identical timing must produce identical accuracy: {keyboard.AccuracyForCheck} vs {gamepad.AccuracyForCheck}.");
            keyboard.ConfirmForCheck();
            gamepad.ConfirmForCheck();
            Require(keyboardIntent.HasValue && gamepadIntent.HasValue,
                "Both input devices must submit a kick intent.");
            KickIntent keyboardKick = keyboardIntent ?? throw new InvalidOperationException("Keyboard kick missing.");
            KickIntent gamepadKick = gamepadIntent ?? throw new InvalidOperationException("Gamepad kick missing.");
            Require(keyboardKick == gamepadKick,
                "Keyboard and gamepad timing must produce the same KickIntent.");
            Require(!keyboard.IsActive && !gamepad.IsActive, "A struck kick must close both meters.");
        }
        finally
        {
            host.RemoveChild(keyboard);
            host.RemoveChild(gamepad);
            keyboard.QueueFree();
            gamepad.QueueFree();
        }
    }

    private static void CheckSeededAuthorityOutcomes(SpecialTeamsResolver resolver, ExhibitionSnapshot fieldGoal)
    {
        var intent = new KickIntent(KickKind.FieldGoal, 0.98f, 0, 0.56f);
        var context = new KickResolutionContext(fieldGoal, TeamSide.Home, 1, intent, 1);
        KickOutcomeSnapshot? made = null;
        KickOutcomeSnapshot? missed = null;
        ulong makeSeed = 0;
        ulong missSeed = 0;
        for (ulong seed = 1; seed <= 64 && (made is null || missed is null); seed++)
        {
            KickOutcomeSnapshot outcome = resolver.Resolve(context with { Seed = seed });
            if (made is null && outcome.ResultKind == KickResultKind.Good)
            {
                makeSeed = seed;
                made = outcome;
            }
            else if (missed is null && outcome.ResultKind is KickResultKind.MissedWideLeft or
                     KickResultKind.MissedWideRight or KickResultKind.Short)
            {
                missSeed = seed;
                missed = outcome;
            }
        }

        Require(made is not null && missed is not null,
            "The bounded seeded search must find a committed make and miss at 45 yards.");
        KickOutcomeSnapshot madeOutcome = made!;
        KickOutcomeSnapshot missedOutcome = missed!;
        Require(madeOutcome.GoalpostCrossingYMeters is not null && missedOutcome.GoalpostCrossingYMeters is not null,
            "Both seeded outcomes must publish their goalpost crossing.");
        GD.Print(string.Create(CultureInfo.InvariantCulture,
            $"OPENGRIDIRON_KICK_SEEDS_OK make={makeSeed}/{madeOutcome.ResultKind} miss={missSeed}/{missedOutcome.ResultKind} " +
            $"makeY={madeOutcome.GoalpostCrossingYMeters:0.00} missY={missedOutcome.GoalpostCrossingYMeters:0.00}"));
    }

    private static void CheckAimGuide(Node3D host, ExhibitionSnapshot fieldGoal, SpecialTeamsResolver resolver)
    {
        var centeredIntent = new KickIntent(KickKind.FieldGoal, 1f, 0, 0.56f);
        KickPreviewSnapshot centeredPreview = resolver.Preview(
            new KickResolutionContext(fieldGoal, TeamSide.Home, 1, centeredIntent, 0));
        KickPreviewSnapshot rightPreview = resolver.Preview(
            new KickResolutionContext(fieldGoal, TeamSide.Home, 1, centeredIntent with { AimOffsetRadians = -0.18f }, 0));
        var view = new ExhibitionKickPresentation(host, TeamSide.Home, Colors.Blue, Colors.Red);
        try
        {
            view.Preview(fieldGoal, KickKind.FieldGoal);
            view.ShowAimGuide(centeredPreview, onTarget: true);
            Require(view.AimGuideVisibleForCheck, "The read-only aim guide must be visible while the meter is open.");
            FieldPoint centeredEnd = view.AimGuideEndForCheck ??
                throw new InvalidOperationException("The centered aim guide did not publish an end point.");
            float endLine = (float)FieldDimensions.Reference.EndLineXMeters;
            Require(MathF.Abs(MathF.Abs(centeredEnd.X) - endLine) < 0.01f,
                $"The goal aim guide must end at the committed end line: {centeredEnd.X}.");
            view.ShowAimGuide(rightPreview, onTarget: false);
            FieldPoint rightEnd = view.AimGuideEndForCheck ??
                throw new InvalidOperationException("The off-center aim guide did not publish an end point.");
            Require(rightEnd.Y < centeredEnd.Y - 1f, "The aim guide must mirror off-center input.");
            view.HideAimGuide();
            Require(!view.AimGuideVisibleForCheck, "Closing the meter must clear the aim guide.");
        }
        finally
        {
            view.Free();
        }
    }

    private static void CheckCoinTossClearance(ExhibitionController controller, ExhibitionSnapshot fieldGoal)
    {
        ExhibitionSnapshot coinToss = fieldGoal with { Phase = ExhibitionPhase.CoinToss };
        Require(!controller.KickMeter.Open(coinToss, KickKind.FieldGoal, "45 YD FIELD GOAL", Accent),
            "The kick meter must refuse to open over the coin toss.");
        controller.KickMeter.SettleFadeForCheck();
        Require(!controller.KickMeter.IsActive && !controller.KickMeter.Visible,
            "A refused coin-toss open must leave the meter hidden.");

        controller.Hud.ShowCoinToss(controller.AwayTeam, isOvertime: false);
        Require(controller.Hud.IsCoinTossVisible, "The coin toss must be visible for the clearance check.");
        Require(!controller.KickMeter.Visible && !controller.KickMeter.IsActive,
            "The kick meter must never be visible while the coin toss is on screen.");
        Require(!controller.Hud.BannerVisible, "The phase banner must not overlap the coin toss.");

        controller.Hud.HideCoinToss();
        controller.Hud.ShowBanner("FIELD GOAL", "expired notification", Accent, 0.10);
        controller.Hud.AdvanceNotificationsForCheck(0.25);
        Require(!controller.Hud.BannerVisible, "An expired phase notification must clear.");

        Require(controller.KickMeter.Open(fieldGoal, KickKind.FieldGoal, "45 YD FIELD GOAL", Accent),
            "The meter must open after the coin toss clears.");
        float viewportHeight = ViewportHeight(controller);
        float meterTop = viewportHeight + ExhibitionKickMeter.PanelTopOffsetForCheck;
        float scorebugBottom = controller.Hud.ScorebugRectForCheck.End.Y;
        Require(meterTop > MathF.Max(scorebugBottom, 64f) + 8f,
            $"The meter must sit below the scorebug and banner: top={meterTop}, scorebugBottom={scorebugBottom}.");
        Vector2 viewport = controller.GetViewport().GetVisibleRect().Size;
        Rect2 panel = controller.KickMeter.PanelRectForCheck;
        var kickerArea = new Rect2(viewport.X * 0.40f, viewport.Y * 0.38f, viewport.X * 0.20f, viewport.Y * 0.50f);
        Require(!panel.Intersects(kickerArea),
            $"The meter must leave the kicker, holder and tee visible: panel={panel}, kicker area={kickerArea}.");
        foreach (KickKind kind in new[]
                 {
                     KickKind.Kickoff, KickKind.OnsideKick, KickKind.Punt, KickKind.FieldGoal, KickKind.ExtraPoint
                 })
        {
            ExhibitionKickMeter meter = controller.KickMeter;
            Require(meter.Open(fieldGoal, kind, kind.ToString(), Accent), $"The meter must open for {kind}.");
            bool canCancel = kind is KickKind.FieldGoal or KickKind.Punt;
            Require(meter.ControlsForCheck.Contains("Lock power", StringComparison.Ordinal) &&
                    meter.ControlsForCheck.Contains("Cancel", StringComparison.Ordinal) == canCancel &&
                    !meter.ShowsTimingNeedleForCheck,
                $"The {kind} meter must show only the available power-stage controls.");
            meter.ConfirmForCheck();
            Require(meter.ControlsForCheck.Contains("Space/A Kick", StringComparison.Ordinal) &&
                    meter.ControlsForCheck.Contains("Cancel", StringComparison.Ordinal) == canCancel &&
                    meter.ShowsTimingNeedleForCheck,
                $"The {kind} meter must show the kick prompt and timing needle once power is locked.");
            meter.Close();
        }
    }

    private static float ViewportHeight(ExhibitionController controller) =>
        controller.GetViewport().GetVisibleRect().Size.Y;

    private static ExhibitionSnapshot FieldGoalSnapshot(ExhibitionSnapshot snapshot, float ownYards) =>
        snapshot with
        {
            Phase = ExhibitionPhase.PreSnap,
            Possession = TeamSide.Home,
            KickingTeam = TeamSide.Home,
            DownDistance = snapshot.DownDistance with
            {
                Down = 4,
                IsKickoff = false,
                IsTryAttempt = false,
                AttackSign = 1,
                LineOfScrimmageYardsFromOwnGoal = ownYards
            }
        };

    private static KickMeterReadout RequireReadout(ExhibitionKickMeter meter, string label) =>
        meter.ReadoutForCheck ??
        throw new InvalidOperationException($"The {label} meter did not publish a readout.");

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
