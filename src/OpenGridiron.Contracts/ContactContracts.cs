// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;

namespace OpenGridiron.Contracts;

public enum ContactActionKind
{
    None, Tackle, Block, Shed, ProtectBall, Recover,

    /// <summary>Ball-carrier sidestep. Aggressiveness sign picks the side: negative left, positive right, 0 away from pursuit.</summary>
    Juke,

    /// <summary>Ball-carrier spin away from contact. Aggressiveness sign picks the side like <see cref="Juke"/>.</summary>
    Spin,

    /// <summary>Ball-carrier arm extension against a side or frontal tackle.</summary>
    StiffArm,

    /// <summary>Ball-carrier lowered-shoulder run through a frontal tackle.</summary>
    Truck,

    /// <summary>Ball-carrier forward lunge that ends with the carrier down where he lands.</summary>
    Dive,

    /// <summary>Quarterback feet-first slide: the carrier gives himself up at the spot where the slide begins.</summary>
    Slide,

    /// <summary>Ball-carrier leap over a low tackler. He cannot steer in the air, and an upright man catches him there.</summary>
    Hurdle
}

/// <summary>Tackle commitment. Wrap is conservative, Aggressive trades balance for closing force.</summary>
public enum TackleStyle { Standard, Wrap, Aggressive }

/// <summary>
/// Authoritative per-player contact status. Downed is a rep-terminal fact. Floored is a man a block has put on
/// the ground: he is out of the play until his balance returns and he is up again.
/// </summary>
public enum ContactStatus { Open, Engaged, Wrapping, Wrapped, Stumbled, Downed, Floored }

public enum EngagementLeverage { Neutral, BlockerAdvantage, DefenderAdvantage }

/// <summary>How a block that one of the two has already won comes to its end.</summary>
public enum BlockFinishKind
{
    /// <summary>Driven straight back off his base.</summary>
    DriveBack,

    /// <summary>A rusher lifted and set down by a protector who has got under him.</summary>
    Leverage,

    /// <summary>Turned and put down on the side the winner is working to.</summary>
    Sideways,

    /// <summary>The defender threw his weight at a man who was no longer there.</summary>
    Overextended,

    /// <summary>Caught at speed by somebody he was not set for.</summary>
    OpenField,

    /// <summary>Two blockers on one man.</summary>
    DoubleTeam,

    /// <summary>The defender walks the blocker back until he goes down.</summary>
    BlockerCollapse,

    /// <summary>The defender throws the blocker aside; he keeps his feet, barely.</summary>
    BlockerThrown,

    /// <summary>Neither keeps his feet.</summary>
    Both
}

/// <summary>
/// The last half second of a block. The outcome is decided on the first tick; the loser is off his feet on the last, or
/// earlier when somebody else runs into them.
/// </summary>
/// <param name="Side">Which way the loser goes, seen by the winner: 1 to his left, -1 to his right, 0 straight.</param>
public readonly record struct BlockFinishSnapshot(
    BlockFinishKind Kind, int Side, SimulationTick StartedTick, SimulationTick DownTick)
{
    /// <summary>The defender is the one who has won.</summary>
    [JsonIgnore]
    public bool DefenderWins => Kind is BlockFinishKind.BlockerCollapse or BlockFinishKind.BlockerThrown;

    internal bool IsValid(SimulationTick started) => Enum.IsDefined(Kind) && Side is >= -1 and <= 1 &&
        StartedTick.Value >= started.Value && DownTick.Value > StartedTick.Value;
}

/// <summary>How a blocked defender is working to beat his blocker this tick.</summary>
public enum RushTechnique { None, Bull, Speed, Rip }

public enum TackleOutcome
{
    None, Missed, Glancing, CarrierStumbled, BrokenByCarrier, Wrapped, DraggingCarrier, Completed, Assisted
}

public enum TackleReason
{
    None, OutsideReach, PoorAngle, Outrun, WeakGrip, CarrierStrength, DefenderImbalance, WrapHeld, CarrierDowned
}

public enum ContestOutcome
{
    None, UncontestedCatch, ContestedCatch, Interception, PassDeflected, DroppedContest, ContactIncompletion
}

public enum FumbleReason { None, TackleStrip, CollisionStrip, HitWhilePreparing }

public enum ContactRepState { Live, Ended }

/// <summary>One contact action accompanies the player's optional movement and ball action for this tick.</summary>
/// <remarks>
/// Tackle, Shed and ProtectBall address the carrier, the player's current engagement and the carried football
/// respectively and take no target. Block requires an explicit target player. Aggressiveness is in [-1, 1]:
/// at most -0.5 selects a conservative wrap tackle, at least 0.5 an aggressive committed tackle.
/// </remarks>
public readonly record struct ContactIntent(
    ContactActionKind Kind, PlayerId? Target = null, float Aggressiveness = 0)
{
    /// <summary>How a block is meant. Chosen by the play for its own blockers; not something a command may ask for.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public BlockStyle Style { get; init; }

    public static ContactIntent Tackle(float aggressiveness = 0) => new(ContactActionKind.Tackle, null, aggressiveness);
    public static ContactIntent Block(PlayerId target, float aggressiveness = 0) =>
        new(ContactActionKind.Block, target, aggressiveness);
    public static ContactIntent Shed(float aggressiveness = 0) => new(ContactActionKind.Shed, null, aggressiveness);
    public static ContactIntent ProtectBall() => new(ContactActionKind.ProtectBall);
    public static ContactIntent Recover() => new(ContactActionKind.Recover);
    public static ContactIntent Juke(float side = 0) => new(ContactActionKind.Juke, null, side);
    public static ContactIntent Spin(float side = 0) => new(ContactActionKind.Spin, null, side);
    public static ContactIntent StiffArm() => new(ContactActionKind.StiffArm);
    public static ContactIntent Truck() => new(ContactActionKind.Truck);
    public static ContactIntent Dive() => new(ContactActionKind.Dive);
    public static ContactIntent Slide() => new(ContactActionKind.Slide);
    public static ContactIntent Hurdle() => new(ContactActionKind.Hurdle);

    /// <summary>True for the ball-carrier move actions (juke through hurdle).</summary>
    public static bool IsCarrierMove(ContactActionKind kind) =>
        kind is ContactActionKind.Juke or ContactActionKind.Spin or ContactActionKind.StiffArm or
            ContactActionKind.Truck or ContactActionKind.Dive or ContactActionKind.Slide or ContactActionKind.Hurdle;

    internal bool IsCanonical() => (Style == BlockStyle.Hold || Kind == ContactActionKind.Block && Enum.IsDefined(Style)) && Kind switch
    {
        ContactActionKind.None => this == default,
        ContactActionKind.Tackle => Target is null && IsCanonicalEffort(),
        ContactActionKind.Block => Target is { Value: > 0 } && IsCanonicalEffort(),
        ContactActionKind.Shed => Target is null && IsCanonicalEffort(),
        ContactActionKind.ProtectBall => Target is null && Aggressiveness == 0,
        ContactActionKind.Recover => Target is null && Aggressiveness == 0,
        ContactActionKind.Juke or ContactActionKind.Spin => Target is null && Aggressiveness is -1 or 0 or 1,
        ContactActionKind.StiffArm or ContactActionKind.Truck or ContactActionKind.Dive or ContactActionKind.Slide or
            ContactActionKind.Hurdle =>
            Target is null && Aggressiveness == 0,
        _ => false
    };

    private bool IsCanonicalEffort() => Aggressiveness is >= -1 and <= 1;
}

/// <summary>
/// Match-start contact capabilities. Strength fields are normalized technique/force multipliers applied to the
/// player's SI mass; reach and collision geometry are SI meters. The kernel derives effective contact mass and
/// force from mass, ground traction and these values. All normalized fields are in [0, 1].
/// </summary>
public sealed record ContactAttributes(
    float Strength = 0.7f,
    float TackleTechnique = 0.7f,
    float BlockTechnique = 0.7f,
    float ShedTechnique = 0.6f,
    float Balance = 0.75f,
    float ContactStability = 0.75f,
    float TackleReachMeters = 1.05f,
    float Grip = 0.7f,
    float Anticipation = 0.7f,
    float BallSecurity = 0.8f,
    float MomentumRetention = 0.7f,
    float CollisionRadiusMeters = 0.36f)
{
    public static ContactAttributes Reference { get; } = new();

    public void Validate()
    {
        if (!(Strength is >= 0 and <= 1 && TackleTechnique is >= 0 and <= 1 && BlockTechnique is >= 0 and <= 1 &&
              ShedTechnique is >= 0 and <= 1 && Balance is >= 0 and <= 1 && ContactStability is >= 0 and <= 1 &&
              Grip is >= 0 and <= 1 && Anticipation is >= 0 and <= 1 && BallSecurity is >= 0 and <= 1 &&
              MomentumRetention is >= 0 and <= 1 &&
              TackleReachMeters is >= 0.6f and <= 1.6f && CollisionRadiusMeters is >= 0.2f and <= 0.6f))
        {
            throw new ArgumentOutOfRangeException(nameof(ContactAttributes), "Invalid contact attributes.");
        }
    }
}

/// <summary>Committed contact projection for one player. Balance is in [0, 1].</summary>
public readonly record struct PlayerContactSnapshot(PlayerId Player, ContactStatus Status, float Balance)
{
    internal void Validate()
    {
        if (Player.Value <= 0 || !Enum.IsDefined(Status) || !(Balance is >= 0 and <= 1))
        {
            throw new ArgumentException("A player contact projection needs a valid status and bounded balance.");
        }
    }
}

/// <summary>One active blocking engagement. Leverage describes who is winning the sustained contact.</summary>
public readonly record struct EngagementSnapshot(
    PlayerId Blocker, PlayerId Defender, EngagementLeverage Leverage, SimulationTick StartedTick)
{
    /// <summary>Full-field contact retained an opponent outside the blocker frame during an active escape attempt.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Restrained { get; init; }

    /// <summary>
    /// What the defender's shed attempt used, for presentation. It describes the resolved tick and decides nothing, so
    /// it is not serialized and never enters a state hash.
    /// </summary>
    [JsonIgnore]
    public RushTechnique Rush { get; init; }

    /// <summary>The side the defender is working toward: -1 his left, +1 his right, 0 when not rushing.</summary>
    [JsonIgnore]
    public float RushSide { get; init; }

    /// <summary>Set once one of the two has lost it; only in a play with <see cref="PlayOptions.SkilledMovement"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BlockFinishSnapshot? Finish { get; init; }

    internal void Validate()
    {
        if (Finish is { } finish && !finish.IsValid(StartedTick))
        {
            throw new ArgumentException("A block finish needs a defined kind and a down after its start.");
        }

        if (Blocker.Value <= 0 || Defender.Value <= 0 || Blocker == Defender || !Enum.IsDefined(Leverage) ||
            StartedTick.Value < 0 || !Enum.IsDefined(Rush) || RushSide is not (-1 or 0 or 1))
        {
            throw new ArgumentException("An engagement needs two distinct players and a defined leverage state.");
        }
    }
}

/// <summary>Rep-level contact facts for diagnostics, replay and the client debug overlay.</summary>
public readonly record struct ContactDiagnostics(
    ContactRepState RepState,
    PlayerId? LastTackler,
    TackleOutcome LastTackleOutcome,
    TackleReason LastTackleReason,
    float LastClosingSpeedMetersPerSecond,
    PlayerId? LastFumbleCarrier,
    FumbleReason LastFumbleReason,
    PlayerId? LastRecoverer,
    PlayerId? LastContestWinner,
    ContestOutcome LastContestOutcome)
{
    internal void Validate()
    {
        if (!Enum.IsDefined(RepState) || !Enum.IsDefined(LastTackleOutcome) || !Enum.IsDefined(LastTackleReason) ||
            !Enum.IsDefined(LastFumbleReason) || !Enum.IsDefined(LastContestOutcome) ||
            !float.IsFinite(LastClosingSpeedMetersPerSecond) || LastClosingSpeedMetersPerSecond < 0)
        {
            throw new ArgumentException("Contact diagnostics must use defined states and finite values.");
        }
    }
}

/// <summary>Published contact state when a drill enables physical confrontation.</summary>
public sealed record ContactSnapshot(
    IReadOnlyList<PlayerContactSnapshot> Players, IReadOnlyList<EngagementSnapshot> Engagements)
{
    public ContactDiagnostics? Diagnostics { get; init; }

    /// <summary>Ball-carrier move and stamina projection while a carrier possesses the ball, otherwise null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CarrierMoveSnapshot? CarrierMove { get; init; }

    /// <summary>The scramble for a fumble, from when it is out to the end of the play; only with <see cref="PlayOptions.SkilledMovement"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LooseBallSnapshot? LooseBall { get; init; }

    /// <summary>The chips and cuts of the backs so far, in the order they were thrown; only with <see cref="PlayOptions.SkilledMovement"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<BackBlockSnapshot>? BackBlocks { get; init; }

    internal void Validate(IReadOnlyList<PlayerSnapshot> roster, SimulationTick tick)
    {
        LooseBall?.Validate(tick);
        foreach (BackBlockSnapshot block in BackBlocks ?? [])
        {
            block.Validate(tick);
        }

        CarrierMove?.Validate(tick);
        ArgumentNullException.ThrowIfNull(Players);
        ArgumentNullException.ThrowIfNull(Engagements);
        int lastPlayerId = 0;
        foreach (PlayerContactSnapshot player in Players)
        {
            player.Validate();
            if (player.Player.Value <= lastPlayerId)
            {
                throw new ArgumentException("Contact players must be sorted by ascending player ID.");
            }

            lastPlayerId = player.Player.Value;
        }

        (int, int) lastPair = (0, 0);
        foreach (EngagementSnapshot engagement in Engagements)
        {
            engagement.Validate();
            if (engagement.StartedTick.Value > tick.Value ||
                engagement.Blocker.Value < lastPair.Item1 ||
                (engagement.Blocker.Value == lastPair.Item1 && engagement.Defender.Value <= lastPair.Item2))
            {
                throw new ArgumentException(
                    "Engagements must be sorted by blocker then defender and belong to this tick.");
            }

            lastPair = (engagement.Blocker.Value, engagement.Defender.Value);
        }

        HashSet<PlayerId> present = [];
        foreach (PlayerSnapshot player in roster)
        {
            present.Add(player.PlayerId);
        }

        if (Players.Any(player => !present.Contains(player.Player)) ||
            Engagements.Any(engagement => !present.Contains(engagement.Blocker) || !present.Contains(engagement.Defender)))
        {
            throw new ArgumentException("Contact projections must reference the committed roster.");
        }

        foreach (PlayerContactSnapshot player in Players)
        {
            if (player.Status == ContactStatus.Downed && Diagnostics?.RepState != ContactRepState.Ended)
            {
                // Under the M3 practice policy the whistle blows when the carrier is downed; a fumble at the
                // down moment is committed but cannot be returned within the same repetition.
                throw new ArgumentException("A downed player requires an ended contact rep state.");
            }
        }

        Diagnostics?.Validate();
    }
}

/// <summary>Contact practice scenario selector. Each kind fixes roster composition and scripted participants.</summary>
public enum ContactDrillKind { OpenFieldTackle, LineBattle, ContestedPassing, CarrierContact }

/// <summary>
/// Configurable contact practice scenario. The authority resolves roster composition, initial poses and
/// scripted defender movement from the drill kind, seed and these bounded inputs.
/// </summary>
public sealed record ContactOptions(
    ContactDrillKind Drill = ContactDrillKind.OpenFieldTackle,
    ulong Seed = 42,
    int Defenders = 1,
    int Blockers = 0,
    ContactAttributes? Carrier = null,
    ContactAttributes? Defender = null,
    ContactAttributes? Blocker = null,
    float ApproachAngleDegrees = 0,
    float CarrierStartSpeedFactor = 1,
    ContactAttributes? Receiver = null,
    CatchAttributes? Catching = null)
{
    public void Validate()
    {
        if (!Enum.IsDefined(Drill) || Defenders is < 1 or > 21 || Blockers is < 0 or > 3 ||
            !(ApproachAngleDegrees is >= -90 and <= 90) || !(CarrierStartSpeedFactor is >= 0 and <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(ContactOptions), "Invalid contact drill options.");
        }

        Carrier?.Validate();
        Defender?.Validate();
        Blocker?.Validate();
        Receiver?.Validate();
        Catching?.Validate();
    }
}
