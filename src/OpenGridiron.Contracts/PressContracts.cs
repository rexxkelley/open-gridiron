// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;

namespace OpenGridiron.Contracts;

/// <summary>How a coverage defender plays the receiver in front of him at the snap.</summary>
public enum PressTechnique
{
    /// <summary>A yard away, hands ready.</summary>
    Press,

    /// <summary>A step further back: mirrors first and gets a hand on him if he comes close.</summary>
    SoftPress,

    /// <summary>Lines up like press and is gone at the snap.</summary>
    Bail,

    /// <summary>Waits flat-footed a few yards off and meets the receiver there.</summary>
    Catch
}

/// <summary>Where the defender has lined up on his receiver, seen from the ball.</summary>
public enum PressLeverage { HeadUp, Inside, Outside }

/// <summary>What a receiver does with his feet to get off the line.</summary>
public enum ReleaseFootwork { Speed, FootFire, Split, Hesitation, Diamond, DoubleMove }

/// <summary>What he does about the hands on him.</summary>
public enum ReleaseHands { None, Swipe, Swim, Rip, Power }

/// <summary>The hands a defender uses.</summary>
public enum JamKind { None, TwoHand, InsideHand, OutsideHand }

public enum PressPhase
{
    /// <summary>Before anybody has moved, and until the defender has seen it.</summary>
    Set,

    /// <summary>The defender stays in front of him.</summary>
    Mirror,

    /// <summary>His hands are on the way; they land on <see cref="PressSnapshot.ContactTick"/>.</summary>
    Jam,

    /// <summary>Hands on. Both are moved by it.</summary>
    Fight,

    /// <summary>It is over and the loser is still getting his balance back.</summary>
    Recover,

    /// <summary>The route and the coverage go on by themselves.</summary>
    Done
}

public enum PressOutcome
{
    None,

    /// <summary>He got past without being touched.</summary>
    Avoided,

    /// <summary>The hands came and found nothing.</summary>
    Missed,

    /// <summary>He threw the hands off and is by him.</summary>
    CleanRelease,

    /// <summary>He got the side he wanted, with a man on his hip.</summary>
    ReceiverLeverage,

    /// <summary>Nobody won; they run on side by side.</summary>
    Even,

    /// <summary>He was moved off the side he wanted.</summary>
    Redirected,

    /// <summary>He was stopped at the line.</summary>
    Pinned,

    /// <summary>Somebody else, the throw or the five yards ended it.</summary>
    Broken
}

/// <summary>A receiver and the man over him at the line, from the snap until the coverage is on its own.</summary>
/// <param name="ReleaseSide">The side the receiver means to go by: 1 the offense's left, -1 its right.</param>
/// <param name="ContactTick">When the hands land or landed; zero when they have not been thrown.</param>
public sealed record PressSnapshot(
    PlayerId Defender, PlayerId Receiver, PressTechnique Technique, PressLeverage Leverage, PressPhase Phase,
    SimulationTick PhaseStartedTick, ReleaseFootwork Footwork, ReleaseHands Hands, JamKind Jam, PressOutcome Outcome,
    int ReleaseSide, SimulationTick ContactTick)
{
    /// <summary>He is holding on to a man who has beaten him, or past the five yards.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Holding { get; init; }

    /// <summary>Who is getting the better of it while hands are on: 1 the receiver, -1 the defender, 0 nobody yet.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Edge { get; init; }

    /// <summary>The tick on which a release stops faking and goes.</summary>
    public static int DriveTick(ReleaseFootwork footwork) => footwork switch
    {
        ReleaseFootwork.FootFire => 17,
        ReleaseFootwork.Split => 9,
        ReleaseFootwork.Hesitation => 19,
        ReleaseFootwork.Diamond => 15,
        ReleaseFootwork.DoubleMove => 21,
        _ => 0
    };

    internal void Validate(SimulationTick tick)
    {
        if (Defender.Value <= 0 || Receiver.Value <= 0 || Defender == Receiver || !Enum.IsDefined(Technique) ||
            !Enum.IsDefined(Leverage) || !Enum.IsDefined(Phase) || !Enum.IsDefined(Footwork) || !Enum.IsDefined(Hands) ||
            !Enum.IsDefined(Jam) || !Enum.IsDefined(Outcome) || ReleaseSide is not (1 or -1) ||
            PhaseStartedTick.Value < 0 || PhaseStartedTick.Value > tick.Value || ContactTick.Value < 0)
        {
            throw new ArgumentException("A press needs two players, defined states and a release side.");
        }
    }
}

/// <summary>What a drill asks for at the line. Anything left null is up to the players.</summary>
public sealed record PressLook(
    PressTechnique? Technique = null, PressLeverage? Leverage = null, ReleaseFootwork? Footwork = null,
    ReleaseHands? Hands = null)
{
    /// <summary>Everybody plays off.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Off { get; init; }

    internal void Validate()
    {
        if (Technique is { } technique && !Enum.IsDefined(technique) || Leverage is { } leverage && !Enum.IsDefined(leverage) ||
            Footwork is { } footwork && !Enum.IsDefined(footwork) || Hands is { } hands && !Enum.IsDefined(hands))
        {
            throw new ArgumentException("A press look must use defined values.");
        }
    }
}
