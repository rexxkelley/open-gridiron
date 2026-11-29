// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kicking;

namespace OpenGridiron.Client;

/// <summary>
/// Original three-cue kicking flow: place the aim, lock the power sweep, then strike on the timing
/// sweep. It submits only a validated <see cref="KickIntent"/>; the authoritative resolver still
/// decides make, miss, return, spot and possession. The aim ruler, expected carry, weather and calm
/// wind status are read-only presentation derived from committed rules and a noise-free preview.
/// </summary>
public sealed partial class ExhibitionKickMeter : CanvasLayer
{
    private enum MeterStage
    {
        Hidden,
        Power,
        Accuracy
    }

    private const float MaxAimRadians = 0.22f; // ~12.6 degrees
    private const float AimNudgeRateRadiansPerSecond = 0.42f;
    private const float AccuracySpreadRadians = 0.20f;
    private const float PowerSpeedPerSecond = 1.15f;
    private const float AccuracySpeedPerSecond = 2.10f;
    private const float PreviewIntervalSeconds = 0.05f;
    internal const float PanelTopOffsetForCheck = -354f;
    private const float PanelBottomOffset = -18f;
    private const float PanelWidth = 432f;
    private const float PanelSideMargin = 16f;

    private readonly PanelContainer _panel;
    private readonly StyleBoxFlat _panelStyle;
    private readonly Label _titleLabel;
    private readonly Label _profileLabel;
    private readonly Label _attemptLabel;
    private readonly Label _weatherLabel;
    private readonly Label _aimLabel;
    private readonly KickAimTrack _aimTrack;
    private readonly Label _aimDetailLabel;
    private readonly Label _powerHeader;
    private readonly Label _powerValueLabel;
    private readonly Label _powerDetailLabel;
    private readonly ProgressBar _powerBar;
    private readonly Label _accuracyHeader;
    private readonly KickTimingTrack _accuracyTrack;
    private readonly Label _accuracyDetailLabel;
    private readonly Label _windLabel;
    private readonly Label _noticeLabel;
    private readonly Label _hintLabel;

    private MeterStage _stage = MeterStage.Hidden;
    private KickKind _kind = KickKind.FieldGoal;
    private ExhibitionSnapshot? _snapshot;
    private KickPreviewSnapshot? _preview;
    private KickMeterReadout? _readout;
    private float _powerValue;
    private float _powerDirection = 1f;
    private float _lockedPower;
    private float _accuracyValue;
    private float _accuracyDirection = 1f;
    private float _aimOffsetRadians;
    private float _previewClock;
    private float _noticeSeconds;

    public ExhibitionKickMeter()
    {
        Name = "ExhibitionKickMeter";
        Layer = 25;
        Visible = false;

        _panelStyle = new StyleBoxFlat
        {
            BgColor = new Color("#0e1821f2"),
            BorderColor = new Color("#f7cc1c"),
            BorderWidthLeft = 2,
            BorderWidthRight = 2,
            BorderWidthTop = 2,
            BorderWidthBottom = 2,
            CornerRadiusTopLeft = 10,
            CornerRadiusTopRight = 10,
            CornerRadiusBottomLeft = 10,
            CornerRadiusBottomRight = 10,
            ContentMarginLeft = 20,
            ContentMarginRight = 20,
            ContentMarginTop = 12,
            ContentMarginBottom = 12
        };

        // Docked bottom-right like a broadcast kick panel: the kicker, holder, tee and protection stay visible in
        // the center of the frame, and the 3D aim guide carries the on-field read.
        _panel = new PanelContainer
        {
            Name = "KickMeterPanel",
            AnchorLeft = 1f,
            AnchorRight = 1f,
            AnchorTop = 1f,
            AnchorBottom = 1f,
            OffsetLeft = -PanelWidth - PanelSideMargin,
            OffsetRight = -PanelSideMargin,
            OffsetTop = PanelTopOffsetForCheck,
            OffsetBottom = PanelBottomOffset,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _panel.AddThemeStyleboxOverride("panel", _panelStyle);
        AddChild(_panel);

        var vbox = new VBoxContainer { Name = "KickMeterLayout" };
        vbox.AddThemeConstantOverride("separation", 5);
        _panel.AddChild(vbox);

        var header = new HBoxContainer();
        vbox.AddChild(header);

        _titleLabel = new Label
        {
            Text = "FIELD GOAL",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        _titleLabel.AddThemeFontSizeOverride("font_size", 18);
        _titleLabel.AddThemeColorOverride("font_color", new Color("#f7cc1c"));
        header.AddChild(_titleLabel);

        _profileLabel = new Label
        {
            Text = "PLACEMENT",
            HorizontalAlignment = HorizontalAlignment.Right
        };
        _profileLabel.AddThemeFontSizeOverride("font_size", 13);
        _profileLabel.AddThemeColorOverride("font_color", new Color("#8fe3ff"));
        header.AddChild(_profileLabel);

        var info = new HBoxContainer();
        vbox.AddChild(info);

        _attemptLabel = new Label { Text = "43 YD ATTEMPT", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _attemptLabel.AddThemeFontSizeOverride("font_size", 13);
        _attemptLabel.AddThemeColorOverride("font_color", new Color("#dce9f2"));
        info.AddChild(_attemptLabel);

        _weatherLabel = new Label
        {
            Text = "WEATHER PROFILE: CLEAR",
            HorizontalAlignment = HorizontalAlignment.Right
        };
        _weatherLabel.AddThemeFontSizeOverride("font_size", 12);
        _weatherLabel.AddThemeColorOverride("font_color", new Color("#a8c2d4"));
        info.AddChild(_weatherLabel);

        var aimHeader = new HBoxContainer();
        vbox.AddChild(aimHeader);

        _aimLabel = new Label
        {
            Text = "AIM CENTER",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        _aimLabel.AddThemeFontSizeOverride("font_size", 14);
        _aimLabel.AddThemeColorOverride("font_color", new Color("#ffd36e"));
        aimHeader.AddChild(_aimLabel);

        _windLabel = new Label
        {
            Text = "WIND: CALM",
            HorizontalAlignment = HorizontalAlignment.Right
        };
        _windLabel.AddThemeFontSizeOverride("font_size", 12);
        _windLabel.AddThemeColorOverride("font_color", new Color("#9fd8ff"));
        aimHeader.AddChild(_windLabel);

        _aimTrack = new KickAimTrack
        {
            Name = "KickAimRuler",
            CustomMinimumSize = new Vector2(0, 42)
        };
        vbox.AddChild(_aimTrack);

        var aimEdges = new HBoxContainer();
        vbox.AddChild(aimEdges);
        var leftEdge = new Label { Text = "◀ LEFT", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        var centerEdge = new Label { Text = "CENTER", HorizontalAlignment = HorizontalAlignment.Center };
        var rightEdge = new Label
        {
            Text = "RIGHT ▶",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        foreach (Label edge in new[] { leftEdge, centerEdge, rightEdge })
        {
            edge.AddThemeFontSizeOverride("font_size", 10);
            edge.AddThemeColorOverride("font_color", new Color("#7f9bb0"));
            aimEdges.AddChild(edge);
        }

        _aimDetailLabel = new Label
        {
            Text = "CROSSES CENTER",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        _aimDetailLabel.AddThemeFontSizeOverride("font_size", 12);
        _aimDetailLabel.AddThemeColorOverride("font_color", new Color("#cde0ee"));
        vbox.AddChild(_aimDetailLabel);

        var powerHeader = new HBoxContainer();
        vbox.AddChild(powerHeader);

        _powerHeader = new Label { Text = "1. POWER", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _powerHeader.AddThemeFontSizeOverride("font_size", 13);
        _powerHeader.AddThemeColorOverride("font_color", new Color("#dce9f2"));
        powerHeader.AddChild(_powerHeader);

        _powerValueLabel = new Label
        {
            Text = "15%",
            HorizontalAlignment = HorizontalAlignment.Right,
            CustomMinimumSize = new Vector2(64, 0)
        };
        _powerValueLabel.AddThemeFontSizeOverride("font_size", 14);
        _powerValueLabel.AddThemeColorOverride("font_color", new Color("#7ee787"));
        powerHeader.AddChild(_powerValueLabel);

        _powerBar = new ProgressBar
        {
            MinValue = 0,
            MaxValue = 100,
            Value = 0,
            ShowPercentage = false,
            CustomMinimumSize = new Vector2(0, 18)
        };
        var powerBg = new StyleBoxFlat
        {
            BgColor = new Color("#1a2b38"),
            CornerRadiusTopLeft = 4,
            CornerRadiusTopRight = 4,
            CornerRadiusBottomLeft = 4,
            CornerRadiusBottomRight = 4
        };
        var powerFill = new StyleBoxFlat
        {
            BgColor = new Color("#2ea043"),
            CornerRadiusTopLeft = 4,
            CornerRadiusTopRight = 4,
            CornerRadiusBottomLeft = 4,
            CornerRadiusBottomRight = 4
        };
        _powerBar.AddThemeStyleboxOverride("background", powerBg);
        _powerBar.AddThemeStyleboxOverride("fill", powerFill);
        vbox.AddChild(_powerBar);

        _powerDetailLabel = new Label
        {
            Text = "EXPECTED CARRY -- YD",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        _powerDetailLabel.AddThemeFontSizeOverride("font_size", 12);
        _powerDetailLabel.AddThemeColorOverride("font_color", new Color("#a8c2d4"));
        vbox.AddChild(_powerDetailLabel);

        var accuracyHeader = new HBoxContainer();
        vbox.AddChild(accuracyHeader);

        _accuracyHeader = new Label { Text = "2. STRIKE TIMING", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _accuracyHeader.AddThemeFontSizeOverride("font_size", 13);
        _accuracyHeader.AddThemeColorOverride("font_color", new Color("#dce9f2"));
        accuracyHeader.AddChild(_accuracyHeader);

        _accuracyDetailLabel = new Label
        {
            Text = "CENTER IS TRUE",
            HorizontalAlignment = HorizontalAlignment.Right
        };
        _accuracyDetailLabel.AddThemeFontSizeOverride("font_size", 12);
        _accuracyDetailLabel.AddThemeColorOverride("font_color", new Color("#7ee787"));
        accuracyHeader.AddChild(_accuracyDetailLabel);

        _accuracyTrack = new KickTimingTrack
        {
            Name = "KickTimingSweep",
            CustomMinimumSize = new Vector2(0, 22)
        };
        vbox.AddChild(_accuracyTrack);

        _noticeLabel = new Label
        {
            Text = string.Empty,
            HorizontalAlignment = HorizontalAlignment.Center,
            Visible = false
        };
        _noticeLabel.AddThemeFontSizeOverride("font_size", 12);
        _noticeLabel.AddThemeColorOverride("font_color", new Color("#ffd36e"));
        vbox.AddChild(_noticeLabel);

        _hintLabel = new Label
        {
            Text = "A/D or Left Stick: Aim   |   Space / Enter / A: Lock Power   |   Esc / B: Cancel",
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        _hintLabel.AddThemeFontSizeOverride("font_size", 11);
        _hintLabel.AddThemeColorOverride("font_color", new Color("#dce9f2"));
        vbox.AddChild(_hintLabel);
    }

    public event Action<KickIntent>? KickSubmitted;
    public event Action? KickCancelled;

    /// <summary>
    /// Optional read-only forecast provider. The controller wires it to the real special-teams
    /// resolver; leaving it unset simply hides expected carry and aim-crossing detail.
    /// </summary>
    public Func<ExhibitionSnapshot, TeamSide, int, KickIntent, KickPreviewSnapshot?>? PreviewSource { get; set; }

    public bool IsActive => _stage != MeterStage.Hidden;
    public KickKind ActiveKind => _kind;
    internal KickMeterReadout? ReadoutForCheck => _readout;
    internal KickPreviewSnapshot? PreviewForCheck => _preview;
    internal float PowerForCheck => _stage == MeterStage.Accuracy ? _lockedPower : _powerValue;
    internal float AccuracyForCheck => _accuracyValue;
    internal bool IsAccuracyStageForCheck => _stage == MeterStage.Accuracy;
    internal bool AimOnTargetForCheck => _readout?.AimOnTarget ?? false;
    internal Rect2 PanelRectForCheck => _panel.GetGlobalRect();
    internal const float PanelWidthForCheck = PanelWidth;
    internal KickIntent CurrentIntentForCheck => BuildCurrentIntent();

    /// <summary>Opens the meter for the current committed situation. Refuses to cover the coin toss.</summary>
    public bool Open(ExhibitionSnapshot snapshot, KickKind kind, string title, Color accentColor)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Phase is ExhibitionPhase.CoinToss or ExhibitionPhase.OvertimeCoinToss)
        {
            Close();
            return false;
        }

        _snapshot = snapshot;
        _kind = kind;
        _stage = MeterStage.Power;
        _powerValue = 0.15f;
        _powerDirection = 1f;
        _lockedPower = 0.85f;
        _accuracyValue = 0f;
        _accuracyDirection = 1f;
        _aimOffsetRadians = 0f;
        _previewClock = PreviewIntervalSeconds;
        _noticeSeconds = 0;
        _titleLabel.Text = title;
        _panelStyle.BorderColor = accentColor;
        _hintLabel.Text = "Left/Right or Left Stick: Aim   |   Space / Enter / A: Lock Power   |   Esc / B: Cancel";
        UpdatePreview(force: true);
        UpdateVisuals();
        Visible = true;
        return true;
    }

    public void Close()
    {
        _stage = MeterStage.Hidden;
        _snapshot = null;
        _preview = null;
        _readout = null;
        _noticeSeconds = 0;
        _noticeLabel.Text = string.Empty;
        _noticeLabel.Visible = false;
        Visible = false;
    }

    /// <summary>Builds a validated KickIntent from normalized power [0..1], accuracy [-1..1], and aim radians.</summary>
    public static KickIntent BuildIntent(KickKind kind, float power01, float accuracySigned, float aimOffsetRadians)
    {
        float clampedPower = Math.Clamp(power01, 0.20f, 1.0f);
        if (kind == KickKind.OnsideKick)
        {
            clampedPower = Math.Clamp(0.30f + clampedPower * 0.35f, 0.25f, 0.68f);
        }

        float clampedAim = Math.Clamp(aimOffsetRadians + Math.Clamp(accuracySigned, -1f, 1f) * AccuracySpreadRadians,
            -0.55f, 0.55f);
        float elevation = kind switch
        {
            KickKind.FieldGoal => 0.56f,
            KickKind.ExtraPoint => 0.54f,
            KickKind.Punt => 0.84f,
            KickKind.OnsideKick => 0.28f,
            _ => 0.72f
        };
        return new KickIntent(kind, clampedPower, clampedAim, elevation);
    }

    /// <summary>Deterministic helper for automated checks to step and complete the timing flow.</summary>
    public KickIntent CompleteForCheck(float power01 = 0.92f, float accuracySigned = 0f, float aimOffsetRadians = 0f)
    {
        KickIntent intent = BuildIntent(_kind, power01, accuracySigned, aimOffsetRadians);
        Close();
        KickSubmitted?.Invoke(intent);
        return intent;
    }

    /// <summary>Deterministic timing step used by <c>--exhibition-check</c>; identical to the gamepad/keyboard path.</summary>
    internal void StepForCheck(double delta) => AdvanceMeter((float)delta, readAim: false);

    /// <summary>Feeds one input event through the production handler for keyboard/gamepad parity checks.</summary>
    internal void HandleInputForCheck(InputEvent @event) => _UnhandledInput(@event);

    internal void SetAimForCheck(float radians)
    {
        _aimOffsetRadians = Math.Clamp(radians, -MaxAimRadians, MaxAimRadians);
        UpdatePreview(force: true);
        UpdateVisuals();
    }

    internal void SetPowerForCheck(float power01)
    {
        _powerValue = Math.Clamp(power01, 0.10f, 1f);
        _powerDirection = 1f;
        UpdatePreview(force: true);
        UpdateVisuals();
    }

    internal void SetAccuracyForCheck(float value)
    {
        _accuracyValue = Math.Clamp(value, -1f, 1f);
        UpdatePreview(force: true);
        UpdateVisuals();
    }

    internal void ConfirmForCheck() => Confirm();

    public override void _Process(double delta)
    {
        if (!double.IsFinite(delta) || delta <= 0)
        {
            return;
        }

        AdvanceMeter((float)Math.Min(delta, 0.05), readAim: true);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_stage == MeterStage.Hidden || !@event.IsPressed() || @event.IsEcho())
        {
            return;
        }

        bool confirm = @event is InputEventKey { PhysicalKeycode: Key.Space or Key.Enter } ||
            @event is InputEventJoypadButton { ButtonIndex: JoyButton.A };
        bool cancel = @event is InputEventKey { PhysicalKeycode: Key.Escape } ||
            @event is InputEventJoypadButton { ButtonIndex: JoyButton.B };
        if (cancel && _kind is KickKind.FieldGoal or KickKind.Punt)
        {
            Close();
            KickCancelled?.Invoke();
            GetViewport().SetInputAsHandled();
            return;
        }

        if (!confirm)
        {
            return;
        }

        Confirm();
        GetViewport().SetInputAsHandled();
    }

    private void Confirm()
    {
        if (_stage == MeterStage.Power)
        {
            _lockedPower = _powerValue;
            _stage = MeterStage.Accuracy;
            _accuracyValue = -0.85f;
            _accuracyDirection = 1f;
            ShowNotice(string.Create(CultureInfo.InvariantCulture, $"POWER LOCKED {_lockedPower * 100f:0}%"));
            _hintLabel.Text = "Left/Right or Left Stick: Fine Aim   |   Space / Enter / A: Strike   |   Esc / B: Cancel";
            UpdatePreview(force: true);
            UpdateVisuals();
            return;
        }

        if (_stage != MeterStage.Accuracy)
        {
            return;
        }

        KickIntent intent = BuildCurrentIntent();
        Close();
        KickSubmitted?.Invoke(intent);
    }

    private void AdvanceMeter(float delta, bool readAim)
    {
        if (_stage == MeterStage.Hidden || !float.IsFinite(delta) || delta <= 0)
        {
            return;
        }

        if (readAim)
        {
            float aimInput = ReadAimAxis();
            if (MathF.Abs(aimInput) > 0.05f)
            {
                // Positive lateral Y is field-left in simulation coordinates, so right input lowers the angle.
                _aimOffsetRadians = Math.Clamp(_aimOffsetRadians - aimInput * AimNudgeRateRadiansPerSecond * delta,
                    -MaxAimRadians, MaxAimRadians);
            }
        }

        if (_stage == MeterStage.Power)
        {
            _powerValue += _powerDirection * PowerSpeedPerSecond * delta;
            if (_powerValue >= 1f)
            {
                _powerValue = 1f;
                _powerDirection = -1f;
            }
            else if (_powerValue <= 0.10f)
            {
                _powerValue = 0.10f;
                _powerDirection = 1f;
            }
        }
        else if (_stage == MeterStage.Accuracy)
        {
            _accuracyValue += _accuracyDirection * AccuracySpeedPerSecond * delta;
            if (_accuracyValue >= 1f)
            {
                _accuracyValue = 1f;
                _accuracyDirection = -1f;
            }
            else if (_accuracyValue <= -1f)
            {
                _accuracyValue = -1f;
                _accuracyDirection = 1f;
            }
        }

        _noticeSeconds = MathF.Max(0, _noticeSeconds - delta);
        if (_noticeSeconds <= 0f && _noticeLabel.Visible)
        {
            _noticeLabel.Text = string.Empty;
            _noticeLabel.Visible = false;
        }

        _previewClock += delta;
        if (_previewClock >= PreviewIntervalSeconds)
        {
            UpdatePreview(force: false);
        }

        UpdateVisuals();
    }

    private KickIntent BuildCurrentIntent() =>
        BuildIntent(_kind, _stage == MeterStage.Accuracy ? _lockedPower : _powerValue, _accuracyValue,
            _aimOffsetRadians);

    private void UpdatePreview(bool force)
    {
        if (_snapshot is null)
        {
            return;
        }

        if (!force && _previewClock < PreviewIntervalSeconds)
        {
            return;
        }

        _previewClock = 0f;
        KickIntent intent = BuildCurrentIntent();
        TeamSide kicking = _snapshot.KickingTeam ?? _snapshot.Possession;
        int direction = _kind is KickKind.Kickoff or KickKind.OnsideKick
            ? -_snapshot.DownDistance.AttackSign
            : _snapshot.DownDistance.AttackSign;
        _preview = PreviewSource?.Invoke(_snapshot, kicking, direction, intent);
        _readout = KickMeterModel.Describe(_snapshot, _kind, intent, _preview);
        bool goalKick = _kind is KickKind.FieldGoal or KickKind.ExtraPoint;
        float halfWidth = _snapshot.Config.Ruleset.WidthMeters * 0.5f;
        float extent = goalKick ? MathF.Max(halfWidth * 1.6f, 4f) : (float)FieldDimensions.Reference.SidelineYMeters;
        _aimTrack.Configure(goalKick, direction,
            goalKick
                ? _preview?.EndLineCrossingYMeters ?? 0
                : _preview?.LandingSpotMeters.Y ?? 0,
            halfWidth, extent, _readout?.AimOnTarget ?? false);
    }

    private void UpdateVisuals()
    {
        if (_readout is not { } readout)
        {
            return;
        }

        float shownPower = _stage == MeterStage.Accuracy ? _lockedPower : _powerValue;
        _powerBar.Value = shownPower * 100f;
        _powerValueLabel.Text = string.Create(CultureInfo.InvariantCulture, $"{shownPower * 100f:0}%");
        _powerValueLabel.AddThemeColorOverride("font_color",
            readout.PowerReaches ? new Color("#7ee787") : new Color("#ffd36e"));
        _attemptLabel.Text = readout.Attempt;
        _profileLabel.Text = $"{readout.Profile} · {readout.Style}";
        _weatherLabel.Text = readout.Weather;
        _windLabel.Text = readout.Wind;
        _aimLabel.Text = readout.Aim;
        _aimLabel.AddThemeColorOverride("font_color",
            readout.AimOnTarget ? new Color("#ffd36e") : new Color("#ff8a80"));
        _aimDetailLabel.Text = readout.AimDetail;
        _aimDetailLabel.AddThemeColorOverride("font_color",
            readout.AimOnTarget ? new Color("#cde0ee") : new Color("#ffb0a8"));
        _powerDetailLabel.Text = $"{readout.Distance}\n{readout.Verdict}";
        _powerDetailLabel.AddThemeColorOverride("font_color",
            readout.PowerReaches ? new Color("#9fe3b0") : new Color("#ffd36e"));
        _accuracyTrack.Value = _accuracyValue;
        float absolute = MathF.Abs(_accuracyValue);
        string timing = absolute <= 0.18f ? "CENTER · TRUE"
            : absolute <= 0.5f ? "EDGE · RISK"
            : "OFF CENTER · WIDE RISK";
        _accuracyDetailLabel.Text = string.Create(CultureInfo.InvariantCulture,
            $"{timing} · {absolute * 100f:0}%");
        _accuracyDetailLabel.AddThemeColorOverride("font_color",
            absolute <= 0.18f ? new Color("#7ee787")
            : absolute <= 0.5f ? new Color("#ffd36e")
            : new Color("#ff8a80"));
    }

    private void ShowNotice(string text)
    {
        _noticeLabel.Text = text;
        _noticeLabel.Visible = true;
        _noticeSeconds = 0.9f;
    }

    private static float ReadAimAxis()
    {
        float axis = (Input.IsPhysicalKeyPressed(Key.D) || Input.IsPhysicalKeyPressed(Key.Right) ? 1f : 0f) -
            (Input.IsPhysicalKeyPressed(Key.A) || Input.IsPhysicalKeyPressed(Key.Left) ? 1f : 0f);
        if (MathF.Abs(axis) > 0.01f)
        {
            return axis;
        }

        var pads = Input.GetConnectedJoypads();
        if (pads.Count > 0)
        {
            float stickX = Input.GetJoyAxis(pads[0], JoyAxis.LeftX);
            if (MathF.Abs(stickX) > 0.2f)
            {
                return stickX;
            }
        }

        return 0f;
    }
}

/// <summary>Ground-plane aim ruler: posts (or sideline) and the current crossing/landing lateral.</summary>
internal sealed partial class KickAimTrack : Control
{
    private const float TrailColor = 0.90f;
    private bool _goalKick;
    private int _direction = 1;
    private float _lateralMeters;
    private float _halfWidthMeters = 2.8194f;
    private float _extentMeters = 26.67f;
    private bool _onTarget;

    public void Configure(bool goalKick, int direction, float lateralMeters, float halfWidthMeters,
        float extentMeters, bool onTarget)
    {
        _goalKick = goalKick;
        _direction = direction < 0 ? -1 : 1;
        _lateralMeters = float.IsFinite(lateralMeters) ? lateralMeters : 0;
        _halfWidthMeters = MathF.Max(0.5f, halfWidthMeters);
        _extentMeters = MathF.Max(_halfWidthMeters * 1.4f, extentMeters);
        _onTarget = onTarget;
        QueueRedraw();
    }

    public override void _Draw()
    {
        Vector2 size = Size;
        if (size.X < 20 || size.Y < 12)
        {
            return;
        }

        float left = 6f;
        float right = size.X - 6f;
        float center = (left + right) * 0.5f;
        float y = size.Y * 0.5f;
        float half = (right - left) * 0.5f;
        DrawRect(new Rect2(left, y - 9f, right - left, 18f), new Color("#142531"));

        if (_goalKick)
        {
            float postHalf = MathF.Min(half * 0.92f, _halfWidthMeters / _extentMeters * half);
            DrawRect(new Rect2(center - postHalf, y - 9f, postHalf * 2f, 18f), new Color("#2ea04366"));
            DrawLine(new Vector2(center - postHalf, y - 13f), new Vector2(center - postHalf, y + 13f),
                new Color("#e9f4ff"), 2f);
            DrawLine(new Vector2(center + postHalf, y - 13f), new Vector2(center + postHalf, y + 13f),
                new Color("#e9f4ff"), 2f);
            DrawLine(new Vector2(center, y - 9f), new Vector2(center, y + 9f), new Color("#ffffff55"), 1f);
        }
        else
        {
            float sideline = MathF.Min(half * 0.96f, _extentMeters / _extentMeters * half);
            DrawLine(new Vector2(center - sideline, y - 12f), new Vector2(center - sideline, y + 12f),
                new Color("#ff8a80aa"), 2f);
            DrawLine(new Vector2(center + sideline, y - 12f), new Vector2(center + sideline, y + 12f),
                new Color("#ff8a80aa"), 2f);
            DrawLine(new Vector2(center, y - 9f), new Vector2(center, y + 9f), new Color("#ffffff55"), 1f);
        }

        // The map is from the kicker's perspective: positive lateral is his left, drawn on the left.
        float lateral = Math.Clamp(_direction * _lateralMeters, -_extentMeters, _extentMeters);
        float x = center - lateral / _extentMeters * half;
        Color needle = _onTarget ? new Color("#7ee787") : new Color("#ff6b6b");
        DrawLine(new Vector2(x, y - 14f), new Vector2(x, y + 14f), needle, 3f);
        DrawCircle(new Vector2(x, y), 4f, needle, filled: true, width: -1f, antialiased: true);
        DrawLine(new Vector2(left, y + 16f), new Vector2(right, y + 16f),
            new Color(needle, TrailColor * 0.25f), 1f);
    }
}

/// <summary>Timing sweep with a green strike window and amber edge windows.</summary>
internal sealed partial class KickTimingTrack : Control
{
    private const float SweetWindow = 0.18f;
    private const float EdgeWindow = 0.50f;
    private float _value;

    public float Value
    {
        get => _value;
        set
        {
            _value = Math.Clamp(value, -1f, 1f);
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        Vector2 size = Size;
        if (size.X < 20 || size.Y < 8)
        {
            return;
        }

        float left = 6f;
        float right = size.X - 6f;
        float center = (left + right) * 0.5f;
        float half = (right - left) * 0.5f;
        float y = size.Y * 0.5f;
        DrawRect(new Rect2(left, y - 7f, right - left, 14f), new Color("#142531"));
        DrawRect(new Rect2(center - EdgeWindow * half, y - 7f, EdgeWindow * 2f * half, 14f),
            new Color("#ffd36e33"));
        DrawRect(new Rect2(center - SweetWindow * half, y - 7f, SweetWindow * 2f * half, 14f),
            new Color("#2ea04399"));
        DrawLine(new Vector2(center, y - 9f), new Vector2(center, y + 9f), new Color("#ffffffbb"), 1f);
        float x = center + _value * half;
        Color needle = MathF.Abs(_value) <= SweetWindow ? new Color("#7ee787")
            : MathF.Abs(_value) <= EdgeWindow ? new Color("#ffd36e")
            : new Color("#ff6b6b");
        DrawLine(new Vector2(x, y - 11f), new Vector2(x, y + 11f), needle, 3f);
    }
}
