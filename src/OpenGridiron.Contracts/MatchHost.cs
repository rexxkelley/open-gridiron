// SPDX-License-Identifier: Apache-2.0

namespace OpenGridiron.Contracts;

/// <summary>Consumer capability for reading committed state and submitting input.</summary>
public interface IMatchHost
{
    SimulationConfiguration Configuration { get; }
    MatchSnapshot Snapshot { get; }

    /// <summary>
    /// Attempts to schedule input using a controller identity established by the calling adapter.
    /// Admission never advances a tick.
    /// </summary>
    CommandReceipt Submit(ControllerId submittingController, in CommandEnvelope command);
}

/// <summary>Driver capability for a match initialized at tick zero.</summary>
public interface IMatchRunner : IMatchHost
{
    /// <summary>Commits exactly one fixed step. The driver serializes calls with admission.</summary>
    StepResult AdvanceOneTick();
}
