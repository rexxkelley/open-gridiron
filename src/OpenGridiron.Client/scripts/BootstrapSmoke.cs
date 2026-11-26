// SPDX-License-Identifier: GPL-3.0-only
// Note: GPL-3.0-only vs GPL-3.0-or-later is pending founder ratification (see LICENSES/README.md).

using Godot;
using OpenGridiron.Simulation;

namespace OpenGridiron.Client;

public partial class BootstrapSmoke : Control
{
    public override void _Ready()
    {
        string summary = SimulationRuntimeInfo.GetStatusSummary();

        Label? statusLabel = GetNodeOrNull<Label>("CenterContainer/StatusLabel");
        if (statusLabel is not null)
        {
            statusLabel.Text = $"{summary}\nGodot 4 .NET M0-01 Smoke Scene Ready";
        }

        GD.Print($"OPENGRIDIRON_GODOT_SMOKE_OK: {summary}");

        string[] userArgs = OS.GetCmdlineUserArgs();
        if (Array.Exists(userArgs, static arg => string.Equals(arg, "--smoke-exit", StringComparison.Ordinal)))
        {
            GetTree().Quit(0);
        }
    }
}
