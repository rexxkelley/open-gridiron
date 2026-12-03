// SPDX-License-Identifier: Apache-2.0

using System.IO;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Intelligence.Coverage;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Intelligence;

internal sealed partial class PlayRuntime
{
    // Both buffers share one admitted formation. Only the runner's publish step promotes planner state.
    private sealed class LiveCoverage(CoverageDocument document, CoverageFormation formation, SnapGeometry geometry)
    {
        internal CoveragePlanner Committed = new(document, formation, geometry, 0);
        internal CoveragePlanner Staged = new(document, formation, geometry, 0);
        internal readonly CoveragePlayer[] Players = new CoveragePlayer[OffenseCount * 2];
        internal readonly DefenderDecision[] Defenders = new DefenderDecision[OffenseCount];
        internal readonly ReceiverDecision[] Receivers = new ReceiverDecision[formation.Distribution.Count];
        internal bool Ready;
    }

    private LiveCoverage? InitializeCoverage()
    {
        if (CoveragePlaybook.Resolve(_options.Defense.Id, _options.FieldFormat) is not { } install) return null;

        var poses = new CoveragePlayer[_roster.Length];
        Span<DefenderBinding> defenders = stackalloc DefenderBinding[OffenseCount];
        for (int i = 0; i < _roster.Length; i++)
        {
            PlayerSnapshot pose = _roster[i].Pose;
            poses[i] = new CoveragePlayer(pose, _physicals[i].MaxSprintSpeedMetersPerSecond);
            if (i >= OffenseCount)
                defenders[i - OffenseCount] = new DefenderBinding(pose.EntityId, _intelligence[i].Awareness);
        }
        CoverageFormation? formation = CoveragePlaybook.BindFormation(install, _options, poses,
            _rosterSlots.AsSpan(0, OffenseCount), defenders, out SnapGeometry geometry);
        return formation is not null && install.Document.Checks.Any(c => c.Distribution == formation.Distribution)
            ? new LiveCoverage(install.Document, formation, geometry)
            : null;
    }

    private void StageCoverage(MatchSnapshot world, MatchSnapshot play, ContactState contact, SimulationTick tick)
    {
        if (_coverage is not { } coverage) return;
        int inactive = 0, protecting = 0, permitted = 0;
        for (int i = 0; i < coverage.Players.Length; i++)
        {
            coverage.Players[i] = new CoveragePlayer(world.Players[i], _physicals[i].MaxSprintSpeedMetersPerSecond);
            if (contact.Statuses[i] == ContactStatus.Downed)
                inactive |= 1 << i;
            else if (i >= OffenseCount && contact.Statuses[i] == ContactStatus.Open)
                permitted |= 1 << i;
        }

        foreach (EngagementState pair in contact.Engagements)
        {
            if (pair.BlockerSlot < OffenseCount) protecting |= 1 << pair.BlockerSlot;
        }

        BallSnapshot ball = contact.Ball;
        PlayRead read = ball.Phase is BallPhase.Preparing or BallPhase.InFlight ? PlayRead.Pass : PlayRead.Undeclared;
        if (ball.Owner is { Value: > 0 and <= OffenseCount } owner &&
            DefenseCoordination.IsLiveRunOrYac(play, _initialOffenseAlignments, play.Players[owner.Value - 1], ball,
                (int)tick.Value))
        {
            read = PlayRead.Run;
        }

        using var defenseStage = new SimMath.StageScope(MathStage.PlanDefense);
        coverage.Staged.CopyCommittedState(coverage.Committed);
        coverage.Staged.Step(world.Tick.Value, coverage.Players,
            new CoverageSignals(ball, read, inactive, protecting, permitted), coverage.Defenders, coverage.Receivers);
        coverage.Ready = true;
    }

    internal void CommitCoverage()
    {
        if (_coverage is { Ready: true } coverage)
        {
            (coverage.Staged, coverage.Committed) = (coverage.Committed, coverage.Staged);
            coverage.Ready = false;
        }
    }

    private bool TryCoverageDecision(int slot, bool tippedPass, out DefenderDecision decision)
    {
        if (_coverage is not { } live || tippedPass)
        {
            decision = default;
            return false;
        }

        decision = live.Defenders[slot - OffenseCount];
        return decision.Rule.Kind != CoverageRule.Suspended;
    }

    private DefenseIntent CoverageIntent(DefenderDecision decision, ContactIntent rushContact, out PlayerDecisionDiagnostic diagnostic)
    {
        PlayerId defender = _roster[decision.Slot + OffenseCount].Pose.PlayerId;
        PlayerId? receiver = decision.ReceiverId is { } id ? new PlayerId(id.Value) : null;
        Vector2 aim = decision.Aim;
        MoveIntent move = decision.Movement;
        if (_frame is { } frame)
        {
            Vector3 play = frame.ToPlay(new Vector3(aim, 0));
            aim = new Vector2(play.X, play.Y);
            move = frame.ToWorld(move); // The half-turn is its own inverse.
        }

        DecisionReason reason = decision.Rule.Kind switch
        {
            CoverageRule.Inactive => DecisionReason.None,
            CoverageRule.Man => DecisionReason.ManLeverageTrail,
            CoverageRule.Own => DecisionReason.ZoneCarrySeam,
            CoverageRule.Match when decision.Rule.Action is Carry => DecisionReason.ZoneCarrySeam,
            CoverageRule.Match => DecisionReason.ZoneMatchThreat,
            CoverageRule.HandOff or CoverageRule.Swap or CoverageRule.ShortStopSwitch => DecisionReason.ZoneHandoff,
            CoverageRule.BreakOnBall => DecisionReason.BreakOnBall,
            CoverageRule.GreenDog => DecisionReason.RushLaneTrack,
            CoverageRule.Rush => decision.Rule.Contain ? DecisionReason.RushEdgeContain : DecisionReason.RushLaneTrack,
            _ => DecisionReason.ZoneDropLandmark
        };
        diagnostic = new PlayerDecisionDiagnostic(defender, reason, receiver, aim);
        ContactIntent contact = decision.Contact.HasValue && receiver is { } target &&
            (_coverage!.Players[target.Value - 1].Position.X - _options.LineOfScrimmageXMeters) *
                _options.AttackSign <= 5 * CoverageFormation.Yard
            ? ContactIntent.Block(target)
            : rushContact;
        return new DefenseIntent(move, contact);
    }

    private byte[] EncodeCoverage(byte[] contact, byte[] play)
    {
        if (_coverage is not { } coverage) return [.. contact, .. play];
        using var bytes = new MemoryStream(contact.Length + play.Length + 1024);
        bytes.Write(contact);
        bytes.Write(play);
        using var writer = new BinaryWriter(bytes);
        coverage.Committed.WriteCommittedState(writer);
        return bytes.ToArray();
    }
}
