// SPDX-License-Identifier: GPL-3.0-only

using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>Where the defender a move is meant for stands as it starts.</summary>
internal enum MoveMan { None, Upright, Low, Down }

/// <summary>
/// What a carrier move looks like from the committed state it starts in. Angles are radians from the way he is running,
/// positive to his left. <see cref="Seconds"/> is until the defender reaches him; metres to the goal line and to the
/// sideline on his left and right are along and across the field.
/// </summary>
internal readonly record struct MoveFacts(
    ContactActionKind Kind,
    float Speed,
    float Side,
    bool BallLeft,
    MoveMan Man = MoveMan.None,
    float Bearing = 0f,
    float Distance = 9f,
    float Seconds = 9f,
    float Power = 0f,
    float Balance = 1f,
    float GoalMeters = 99f,
    float SidelineLeft = 26f,
    float SidelineRight = 26f,
    bool Held = false,
    bool LeftFootBack = false,
    float Roll = 0f);

/// <summary>Which of the authored variants a carrier move is. Pure: the same facts always give the same clip.</summary>
internal static class CarrierMoveSelection
{
    // How far a dive still carries him: its window less what it loses on the way.
    private const float DiveSeconds = 0.35f;
    private const float PylonMeters = 7f;

    public static string? Clip(in MoveFacts facts) => facts.Kind switch
    {
        ContactActionKind.Juke => Juke(facts),
        ContactActionKind.Spin => Sided(
            facts.Man != MoveMan.None && facts.Distance < 1.15f ? "SpinContact" : facts.Speed > 4.2f ? "SpinRunning" : "SpinTight",
            facts.Side < 0f),
        // With the ball between them it is the shoulder he gets.
        ContactActionKind.StiffArm when facts.Man != MoveMan.None && facts.Bearing * (facts.BallLeft ? 1f : -1f) > 0.8f =>
            Sided("TruckGlancing", facts.Bearing > 0f),
        ContactActionKind.StiffArm => Sided(StiffArm(facts), !facts.BallLeft),
        ContactActionKind.Truck => Truck(facts),
        ContactActionKind.Hurdle => Sided(facts.Man switch
        {
            MoveMan.Down => "HurdleFallenPlayer",
            MoveMan.Upright when facts.Distance < 3.5f => "HurdleHigh",
            _ => "HurdleLow"
        }, facts.LeftFootBack),
        ContactActionKind.Dive => Sided(Dive(facts), facts.BallLeft),
        _ => null
    };

    private static string Juke(in MoveFacts facts)
    {
        bool close = facts.Man != MoveMan.None && (facts.Seconds < 0.2f || facts.Distance < 1.6f);
        string clip = facts.Speed > 6.8f ? close ? "JukeQuick" : "JukeSpeed"
            : close ? facts.Speed < 4.2f && facts.Roll < 0.45f ? "JukeJumpCut" : "JukeQuick"
            : facts.Speed < 4.5f ? facts.Roll < 0.40f ? "JukeJumpCut" : facts.Roll < 0.70f ? "JukeDeadLeg" : "JukeHesitation"
            : facts.Roll < 0.60f ? "JukeHard" : facts.Roll < 0.82f ? "JukeDeadLeg" : "JukeHesitation";
        return clip == "JukeHesitation" ? clip : Sided(clip, facts.Side < 0f);
    }

    private static string StiffArm(in MoveFacts facts) => MathF.Abs(facts.Bearing) > 1.35f ? "StiffArmGlancing"
        : facts.Power > 0.06f && facts.Speed < 6.5f ? "StiffArmPower"
        : facts.Seconds < 0.2f || facts.Distance < 1.4f ? "StiffArmQuick"
        : "StiffArmExtended";

    private static string Truck(in MoveFacts facts)
    {
        if (facts.Man != MoveMan.None && MathF.Abs(facts.Bearing) > 0.55f)
        {
            return Sided("TruckGlancing", facts.Bearing > 0f);
        }

        // The shoulder away from the ball leads.
        return Sided(facts.Speed < 3.2f || facts.GoalMeters < 3f && facts.Speed < 5f ? "TruckShortYardage"
            : facts.Speed > 6.2f ? "TruckSpeed" : "TruckPower", !facts.BallLeft);
    }

    private static string Dive(in MoveFacts facts)
    {
        if (facts.Held)
        {
            return "DiveFailed";
        }

        // He only reaches for a line the simulation is going to give him.
        float carries = MathF.Max(facts.Speed, 4.5f) * DiveSeconds;
        if (facts.GoalMeters is > 0f and < 3.5f && facts.GoalMeters < carries)
        {
            return (facts.BallLeft ? facts.SidelineLeft : facts.SidelineRight) < PylonMeters ? "DivePylon" : "DiveExtended";
        }

        bool met = facts.Man != MoveMan.None && facts.Seconds < 0.35f && MathF.Abs(facts.Bearing) < 1.2f;
        return met && facts.Man == MoveMan.Upright && facts.Roll < 0.65f ? "DiveThroughContact"
            : met || facts.Balance < 0.6f ? "DiveLow"
            : ContactAnimationPlan.CarrierDive;
    }

    private static string Sided(string clip, bool left) => left ? clip + "Left" : clip;

    /// <summary>When in a clip the shoulder or the hand arrives.</summary>
    public static float HitSeconds(string clip) => (clip.EndsWith("Left", StringComparison.Ordinal) ? clip[..^4] : clip) switch
    {
        "StiffArmQuick" => 9 / 60f,
        "StiffArmExtended" => 12 / 60f,
        "StiffArmPower" => 13 / 60f,
        "StiffArmGlancing" => 8 / 60f,
        "TruckPower" or "TruckSpeed" => 12 / 60f,
        "TruckGlancing" => 9 / 60f,
        "TruckShortYardage" => 17 / 60f,
        _ => 0f
    };
}
