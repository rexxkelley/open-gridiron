// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace OpenGridiron.Simulation.Intelligence.Coverage;

internal sealed record CoverageDocument(
    byte SchemaVersion, string Id, string Name, Applicability Applicability, Orientation OrientBy,
    Recognition Recognition, ImmutableArray<CoverageCheck> Checks);

internal sealed record Applicability(CoverageFormat Format, CoverageRuleset Ruleset, double NumbersInsetFromSidelineMeters);

internal sealed record CoverageRuleset(
    double FieldLengthMeters, double EndZoneDepthMeters, double WidthMeters, double HashInsetFromSidelineMeters,
    byte PlayersPerSide, byte MinPlayersOnLine, EligibleNumbering EligibleNumbering, ushort TickRateHz)
{
    internal double EndLine => FieldLengthMeters / 2 + EndZoneDepthMeters;
    internal double Sideline => WidthMeters / 2;
}

internal enum EligibleNumbering { Standard }
internal enum CoverageFormat { Pro11, College11, HighSchool11, EightMan, SevenOnSeven, FiveOnFiveFlag }
internal enum Orientation { PassingStrength, Field, Boundary }
internal enum CoverageSide { Call, Away }

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(NumberedReceiver), "Numbered")]
[JsonDerivedType(typeof(BackfieldReceiver), "Backfield")]
internal abstract record ReceiverKey(byte Number);

internal sealed record NumberedReceiver(CoverageSide Side, byte Number) : ReceiverKey(Number);
internal sealed record BackfieldReceiver(byte Number) : ReceiverKey(Number);

internal readonly record struct Recognition(
    double ShortDepthMeters, double VerticalDepthMeters, double DirectionMinMetersPerSecond,
    ushort ConfirmTicks, ushort EarlyReadTicks, ushort BreakReactionTicks);

internal readonly record struct Distribution(byte CallSide, byte AwaySide, byte Backfield)
{
    internal int Count => CallSide + AwaySide + Backfield;

    internal int Index(ReceiverKey key) => key switch
    {
        NumberedReceiver { Side: CoverageSide.Call } r when r.Number > 0 && r.Number <= CallSide => r.Number - 1,
        NumberedReceiver { Side: CoverageSide.Away } r when r.Number > 0 && r.Number <= AwaySide => CallSide + r.Number - 1,
        BackfieldReceiver r when r.Number > 0 && r.Number <= Backfield => CallSide + AwaySide + r.Number - 1,
        _ => -1
    };

    internal ReceiverKey Key(int index) => index < CallSide
        ? new NumberedReceiver(CoverageSide.Call, (byte)(index + 1))
        : index < CallSide + AwaySide
            ? new NumberedReceiver(CoverageSide.Away, (byte)(index - CallSide + 1))
            : new BackfieldReceiver((byte)(index - CallSide - AwaySide + 1));
}

internal sealed record CoverageCheck(
    Distribution Distribution, ImmutableArray<DefenderAssignment> Assignments,
    ImmutableArray<CoverageExchange> Exchanges = default,
    ImmutableArray<PressureReplacement> PressureReplacements = default,
    ImmutableArray<SharedDeep> SharedDeep = default,
    ImmutableArray<Stunt> Stunts = default);

internal sealed record DefenderAssignment(byte Slot, Job Job);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(ManJob), "Man")]
[JsonDerivedType(typeof(ZoneJob), "Zone")]
[JsonDerivedType(typeof(RushLane), "Rush")]
[JsonDerivedType(typeof(SpyJob), "Spy")]
internal abstract record Job;

internal sealed record ManJob(
    ReceiverKey Target, ManTechnique Technique, Leverage Leverage, double CushionMeters, RushLane? GreenDog = null) : Job;

internal sealed record ZoneJob(
    Landmark Landmark, double HalfWidthMeters, ZoneEyes Eyes, ImmutableArray<ReceiverKey> Reads,
    DeepLane? DeepLane = null, ImmutableArray<MatchRule> Rules = default) : Job;

internal sealed record RushLane(
    CoverageSide Side, RushGap Gap, bool Contain, ImmutableArray<Landmark> Path) : Job;

internal sealed record SpyJob(Landmark Landmark, double HalfWidthMeters) : Job;

internal enum ManTechnique { Press, Off, Bail }
internal readonly record struct Leverage(LeveragePosition Position, byte? HelpSlot = null);
internal enum LeveragePosition
{
    Inside, Outside, HeadUp, Trail, InsideTrail, OutsideTrail, InsideTop, OutsideTop, InsideLow, OutsideLow
}

internal readonly record struct Landmark(double DepthMeters, LateralAnchor Anchor, CoverageSide Side, double OffsetOutwardMeters);
internal enum LateralAnchor { Ball, Middle, Hash, Numbers, Sideline }
internal enum ZoneEyes { Quarterback, Release, Hot, RunPass }
internal enum DeepLane
{
    CallHalf, AwayHalf, CallThird, MiddleThird, AwayThird,
    CallOuterQuarter, CallInnerQuarter, AwayInnerQuarter, AwayOuterQuarter
}
internal enum RushGap { A, B, C, D, Edge }

internal sealed record MatchRule(RouteRead When, MatchAction Action, RouteRead? And = null);
internal readonly record struct RouteRead(ReceiverKey Receiver, RouteCue Cue);
internal enum RouteCue { Release, VerticalStem, Vertical, Out, In, Under, Flat, EarlyFlat, SettledShort, Wheel }

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Carry), "Carry")]
[JsonDerivedType(typeof(Cap), "Cap")]
[JsonDerivedType(typeof(Support), "Support")]
[JsonDerivedType(typeof(Wall), "Wall")]
[JsonDerivedType(typeof(Drive), "Drive")]
internal abstract record MatchAction(ReceiverKey Receiver);

internal sealed record Carry(ReceiverKey Receiver, Leverage Leverage) : MatchAction(Receiver);
internal sealed record Cap(ReceiverKey Receiver, Leverage Leverage) : MatchAction(Receiver);
internal sealed record Support(ReceiverKey Receiver, Leverage Leverage) : MatchAction(Receiver);
internal sealed record Wall(ReceiverKey Receiver) : MatchAction(Receiver);
internal sealed record Drive(ReceiverKey Receiver) : MatchAction(Receiver);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(HandOff), "HandOff")]
[JsonDerivedType(typeof(Swap), "Swap")]
[JsonDerivedType(typeof(BunchRotate), "BunchRotate")]
internal abstract record CoverageExchange(RouteRead When);

internal sealed record HandOff(byte FromSlot, byte ToSlot, RouteRead When) : CoverageExchange(When);
internal sealed record Swap(
    byte FirstSlot, byte SecondSlot, ReceiverKey FirstReceiver, ReceiverKey SecondReceiver,
    RouteRead When, bool RequireBunch) : CoverageExchange(When);

// Three-way bunch exchange: outside takes the first out, inside the first in, the point keeps the other.
internal sealed record BunchRotate(
    byte OutsideSlot, byte PointSlot, byte InsideSlot,
    ReceiverKey OutsideReceiver, ReceiverKey PointReceiver, ReceiverKey InsideReceiver)
    : CoverageExchange(new RouteRead(PointReceiver, RouteCue.Release));

// Paired stunt: the looper jabs at his first waypoint until the delay elapses, then loops behind the penetrator.
internal sealed record Stunt(byte PenetratorSlot, byte LooperSlot, ushort DelayTicks);

internal sealed record PressureReplacement(byte BlitzerSlot, byte DropperSlot, ReceiverKey HotRead);
internal sealed record SharedDeep(byte FirstSlot, byte SecondSlot, string Reason);
