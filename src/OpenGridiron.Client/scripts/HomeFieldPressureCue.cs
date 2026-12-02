// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Strategy;

namespace OpenGridiron.Client;

/// <summary>
/// Original pre-snap crowd-noise meter presenting the authoritative home-field pressure cue
/// (OGR-FILM-24 / GF-07). Reads only the committed <see cref="ExhibitionSnapshot"/> and the shared
/// deterministic <see cref="HomeFieldPressureEvaluator"/>. Subtle and shown only on 3rd and 4th down
/// for the visiting offense when authoritative pressure applies; never drives audio, simulation state
/// or outcomes.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the attached node tree and reference-counts its controls.")]
internal sealed class HomeFieldPressureCue
{
    internal const int MeterBarCount = 9;
    private const int BaseDecibels = 88;
    private const int DecibelsPerHeat = 8;

    private static readonly Color WarningAccent = UiTheme.Warning;
    private static readonly Color PeakAccent = UiTheme.Danger;
    private static readonly Color UnlitBarColor = new("#ffffff1c");

    private readonly PanelContainer _panel;
    private readonly StyleBoxFlat _panelStyle;
    private readonly Label _title;
    private readonly Label _decibelLabel;
    private readonly ColorRect[] _meterBars;
    private readonly Label _detail;

    public HomeFieldPressureCue(CanvasLayer parent)
    {
        ArgumentNullException.ThrowIfNull(parent);

        UiTheme.EnsureInstalled();
        _panelStyle = UiTheme.SidePanel(WarningAccent, accentWidth: 4);
        _panelStyle.ContentMarginLeft = 10;
        _panelStyle.ContentMarginRight = 10;
        _panelStyle.ContentMarginTop = 6;
        _panelStyle.ContentMarginBottom = 6;

        _panel = new PanelContainer
        {
            Name = "HomeFieldPressureCue",
            AnchorLeft = 1f,
            AnchorRight = 1f,
            AnchorTop = 0f,
            AnchorBottom = 0f,
            OffsetLeft = -276,
            OffsetRight = -16,
            // Below the top-right return strip (74-146), which can share a 4th-down punt pre-snap with this cue.
            OffsetTop = 154,
            OffsetBottom = 224,
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _panel.AddThemeStyleboxOverride("panel", _panelStyle);
        parent.AddChild(_panel);

        var vbox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        vbox.AddThemeConstantOverride("separation", 4);
        _panel.AddChild(vbox);

        var headerRow = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        headerRow.AddThemeConstantOverride("separation", 6);
        vbox.AddChild(headerRow);

        _title = new Label
        {
            Name = "HomeFieldPressureTitle",
            Text = string.Empty,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        UiTheme.Style(_title, UiTheme.Label, 10, WarningAccent, uppercase: true);
        headerRow.AddChild(_title);

        _decibelLabel = new Label
        {
            Name = "HomeFieldPressureDecibels",
            Text = string.Empty,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        UiTheme.Style(_decibelLabel, UiTheme.Display, 13, WarningAccent);
        headerRow.AddChild(_decibelLabel);

        var meterRow = new HBoxContainer
        {
            Name = "HomeFieldPressureMeter",
            CustomMinimumSize = new Vector2(0, 14),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        meterRow.AddThemeConstantOverride("separation", 3);
        vbox.AddChild(meterRow);

        _meterBars = new ColorRect[MeterBarCount];
        for (int i = 0; i < MeterBarCount; i++)
        {
            float height = 6f + (8f * i / (MeterBarCount - 1));
            var bar = new ColorRect
            {
                Name = string.Create(CultureInfo.InvariantCulture, $"NoiseBar{i + 1}"),
                CustomMinimumSize = new Vector2(0, height),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ShrinkEnd,
                Color = UnlitBarColor,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            meterRow.AddChild(bar);
            _meterBars[i] = bar;
        }

        _detail = new Label
        {
            Name = "HomeFieldPressureDetail",
            Text = string.Empty,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        UiTheme.Style(_detail, UiTheme.Label, 9, UiTheme.TextSecondary, uppercase: true);
        vbox.AddChild(_detail);
    }

    public bool Visible => _panel.Visible;

    internal Control Panel => _panel;

    internal int ActiveHeat { get; private set; }

    internal int ActiveCadenceTicks { get; private set; }

    internal int ActiveDecibels { get; private set; }

    internal int LitBarCount { get; private set; }

    public string Text => Visible ? $"{_title.Text} · {_decibelLabel.Text}\n{_detail.Text}" : string.Empty;

    internal static bool ShouldDisplay(ExhibitionSnapshot snapshot, HomeFieldPressureAssessment pressure)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(pressure);
        return snapshot.Phase == ExhibitionPhase.PreSnap && pressure.Applies && pressure.PressureDown;
    }

    internal static int DecibelsForHeat(int heat) =>
        heat <= 0 ? 0 : BaseDecibels + Math.Clamp(heat, 1, HomeFieldPressureEvaluator.MaxHeat) * DecibelsPerHeat;

    internal static int LitBarsForHeat(int heat)
    {
        if (heat <= 0)
        {
            return 0;
        }

        int clamped = Math.Clamp(heat, 1, HomeFieldPressureEvaluator.MaxHeat);
        return Math.Clamp((int)MathF.Round(clamped / (float)HomeFieldPressureEvaluator.MaxHeat * MeterBarCount),
            1, MeterBarCount);
    }

    /// <summary>
    /// Shows the crowd-noise meter on 3rd and 4th down for a pressured visiting pre-snap and hides it
    /// on early downs, home possessions, neutral sites, and every other phase.
    /// </summary>
    public void Sync(ExhibitionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        HomeFieldPressureAssessment pressure = HomeFieldPressureEvaluator.Evaluate(snapshot);
        if (!ShouldDisplay(snapshot, pressure))
        {
            Hide();
            return;
        }

        int heat = Math.Clamp(pressure.Heat, 1, HomeFieldPressureEvaluator.MaxHeat);
        int decibels = DecibelsForHeat(heat);
        int litBars = LitBarsForHeat(heat);
        Color accent = heat >= HomeFieldPressureEvaluator.MaxHeat ? PeakAccent : WarningAccent;

        ActiveHeat = heat;
        ActiveCadenceTicks = pressure.CadenceTicks;
        ActiveDecibels = decibels;
        LitBarCount = litBars;

        _panelStyle.BorderColor = accent;
        _title.AddThemeColorOverride("font_color", accent);
        _decibelLabel.AddThemeColorOverride("font_color", accent);
        _title.Text = "ROAD CROWD · SILENT COUNT";
        _decibelLabel.Text = string.Create(CultureInfo.InvariantCulture, $"{decibels} dB");
        _detail.Text = string.Create(CultureInfo.InvariantCulture,
            $"{pressure.Reason.Replace('-', ' ').ToUpperInvariant()} · −{pressure.CadenceSeconds:0.0}s PLAY CLOCK");

        for (int i = 0; i < _meterBars.Length; i++)
        {
            _meterBars[i].Color = i < litBars ? BarColorForIndex(i) : UnlitBarColor;
        }

        _panel.Visible = true;
    }

    public void Hide()
    {
        _panel.Visible = false;
        _title.Text = string.Empty;
        _decibelLabel.Text = string.Empty;
        _detail.Text = string.Empty;
        ActiveHeat = 0;
        ActiveCadenceTicks = 0;
        ActiveDecibels = 0;
        LitBarCount = 0;
        for (int i = 0; i < _meterBars.Length; i++)
        {
            _meterBars[i].Color = UnlitBarColor;
        }
    }

    private static Color BarColorForIndex(int index) => index switch
    {
        < 3 => UiTheme.Gold,
        < 6 => UiTheme.Warning,
        _ => UiTheme.Danger
    };
}
