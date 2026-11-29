// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Strategy;

namespace OpenGridiron.Client;

/// <summary>
/// Original pre-snap presentation of the authoritative home-field pressure cue (OGR-FILM-24). It
/// reads only the committed <see cref="ExhibitionSnapshot"/> and the shared deterministic
/// <see cref="HomeFieldPressureEvaluator"/>. The cue is text-only and never drives audio, simulation
/// state or outcomes.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the attached node tree and reference-counts its controls.")]
internal sealed class HomeFieldPressureCue
{
    private static readonly Color Accent = UiTheme.Warning;
    private readonly PanelContainer _panel;
    private readonly Label _title;
    private readonly Label _detail;

    public HomeFieldPressureCue(CanvasLayer parent)
    {
        ArgumentNullException.ThrowIfNull(parent);

        UiTheme.EnsureInstalled();
        StyleBoxFlat style = UiTheme.SidePanel(Accent, accentWidth: 4);
        style.ContentMarginLeft = 12;
        style.ContentMarginRight = 12;
        style.ContentMarginTop = 7;
        style.ContentMarginBottom = 7;

        _panel = new PanelContainer
        {
            Name = "HomeFieldPressureCue",
            AnchorLeft = 1f,
            AnchorRight = 1f,
            AnchorTop = 0f,
            AnchorBottom = 0f,
            OffsetLeft = -360,
            OffsetRight = -16,
            // Below the top-right return strip (74-146), which can share a punt pre-snap with this cue.
            OffsetTop = 154,
            OffsetBottom = 220,
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _panel.AddThemeStyleboxOverride("panel", style);
        parent.AddChild(_panel);

        var vbox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        vbox.AddThemeConstantOverride("separation", 2);
        _panel.AddChild(vbox);

        _title = new Label
        {
            Name = "HomeFieldPressureTitle",
            Text = string.Empty,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        UiTheme.Style(_title, UiTheme.Heading, 13, Accent, uppercase: true);
        vbox.AddChild(_title);

        _detail = new Label
        {
            Name = "HomeFieldPressureDetail",
            Text = string.Empty,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        UiTheme.Style(_detail, UiTheme.Body, 11, UiTheme.TextSecondary);
        vbox.AddChild(_detail);
    }

    public bool Visible => _panel.Visible;

    internal Control Panel => _panel;

    public string Text => Visible ? $"{_title.Text}\n{_detail.Text}" : string.Empty;

    /// <summary>Shows the cue for a pressured visiting pre-snap and hides it for every other context.</summary>
    public void Sync(ExhibitionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        HomeFieldPressureAssessment pressure = HomeFieldPressureEvaluator.Evaluate(snapshot);
        if (snapshot.Phase != ExhibitionPhase.PreSnap || !pressure.Applies)
        {
            Hide();
            return;
        }

        _title.Text = "ROAD CROWD · SILENT COUNT";
        _detail.Text = string.Create(CultureInfo.InvariantCulture,
            $"{pressure.Reason.Replace('-', ' ').ToUpperInvariant()} · −{pressure.CadenceSeconds:0.0}s PLAY CLOCK");
        _panel.Visible = true;
    }

    public void Hide()
    {
        _panel.Visible = false;
        _title.Text = string.Empty;
        _detail.Text = string.Empty;
    }
}
