// SPDX-License-Identifier: GPL-3.0-only

using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

internal sealed class PracticeDriver(IMatchRunner runner)
{
    internal const int MaximumTicksPerFrame = 4;
    private double _pendingTicks;

    public IMatchHost Host => runner;
    public bool Paused { get; private set; }
    public float PoseAlpha => Paused ? 1f : (float)_pendingTicks;

    public void TogglePause()
    {
        Paused = !Paused;
        _pendingTicks = 0;
    }

    public void AdvanceFrame(double seconds, Action submitInput, Action<StepResult>? onCommit = null,
        Func<bool>? stop = null)
    {
        if (Paused || !double.IsFinite(seconds) || seconds <= 0)
        {
            return;
        }

        // Drop excess wall time after a stall rather than skipping authority ticks.
        _pendingTicks = Math.Min(_pendingTicks + seconds * runner.Configuration.TickRateHz, MaximumTicksPerFrame);
        for (int i = 0; i < MaximumTicksPerFrame && _pendingTicks >= 1; i++)
        {
            StepResult result = Advance(submitInput);
            _pendingTicks--;
            onCommit?.Invoke(result);
            if (stop?.Invoke() == true)
            {
                // Do not carry committed-result frames into the next practice phase.
                _pendingTicks = 0;
                break;
            }
        }
    }

    public StepResult? StepWhilePaused(Action submitInput) => Paused ? Advance(submitInput) : null;

    private StepResult Advance(Action submitInput)
    {
        submitInput();
        return runner.AdvanceOneTick();
    }
}
