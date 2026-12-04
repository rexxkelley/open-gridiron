// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kicking;

namespace OpenGridiron.Client;

/// <summary>
/// Original three-cue kicking flow: place the aim, lock the power sweep, then strike on the timing
/// sweep. It submits only a validated <see cref="KickIntent"/>; the authoritative resolver still
/// decides make, miss, return, spot and possession. The on-field aim guide uses a read-only preview.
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
    internal const float PanelTopOffsetForCheck = -156f;
    private const float PanelBottomOffset = -18f;
    private const float PanelWidth = 320f;
    private const float PanelSideMargin = 16f;

    private readonly PanelContainer _panel;
    private readonly StyleBoxFlat _panelStyle;
    private readonly Label _titleLabel;
    private readonly Label _powerHeader;
    private readonly ProgressBar _powerBar;
    private readonly Label _accuracyHeader;
    private readonly KickTimingTrack _accuracyTrack;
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

    public ExhibitionKickMeter()
    {
        Name = "ExhibitionKickMeter";
        Layer = 25;
        Visible = false;

        UiTheme.EnsureInstalled();
        _panelStyle = UiTheme.Panel(UiTheme.Gold, accentWidth: 4, background: new Color("#070b11f0"));
        _panelStyle.ContentMarginLeft = 18;
        _panelStyle.ContentMarginRight = 18;
        _panelStyle.ContentMarginTop = 12;
        _panelStyle.ContentMarginBottom = 12;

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
            GrowVertical = Control.GrowDirection.Begin,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Visible = false
        };
        _panel.AddThemeStyleboxOverride("panel", _panelStyle);
        AddChild(_panel);

        var vbox = new VBoxContainer { Name = "KickMeterLayout" };
        vbox.AddThemeConstantOverride("separation", 5);
        _panel.AddChild(vbox);

        _titleLabel = new Label { Text = "FIELD GOAL" };
        UiTheme.Style(_titleLabel, UiTheme.Display, 18, UiTheme.TextPrimary, uppercase: true);
        vbox.AddChild(_titleLabel);

        _powerHeader = new Label { Text = "POWER" };
        UiTheme.Style(_powerHeader, UiTheme.Label, 11, UiTheme.Gold, uppercase: true);
        vbox.AddChild(_powerHeader);

        _powerBar = new ProgressBar
        {
            Name = "KickPowerBar",
            MinValue = 0,
            MaxValue = 100,
            Value = 0,
            ShowPercentage = false,
            CustomMinimumSize = new Vector2(0, 14)
        };
        StyleBoxFlat powerBg = UiTheme.Fill(new Color("#ffffff14"), radius: 1);
        StyleBoxFlat powerFill = UiTheme.Fill(UiTheme.Positive, radius: 1);
        _powerBar.AddThemeStyleboxOverride("background", powerBg);
        _powerBar.AddThemeStyleboxOverride("fill", powerFill);
        vbox.AddChild(_powerBar);

        _accuracyHeader = new Label { Text = "ACCURACY" };
        UiTheme.Style(_accuracyHeader, UiTheme.Label, 11, UiTheme.TextSecondary, uppercase: true);
        vbox.AddChild(_accuracyHeader);

        _accuracyTrack = new KickTimingTrack
        {
            Name = "KickTimingSweep",
            CustomMinimumSize = new Vector2(0, 22)
        };
        vbox.AddChild(_accuracyTrack);

        _hintLabel = new Label
        {
            Name = "KickMeterControls",
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        UiTheme.Style(_hintLabel, UiTheme.Label, 10, UiTheme.TextSecondary, uppercase: true);
        vbox.AddChild(_hintLabel);
    }

    public event Action<KickIntent>? KickSubmitted;
    public event Action? KickCancelled;

    /// <summary>
    /// Optional read-only forecast provider. The controller wires it to the real special-teams
    /// resolver; the preview feeds the on-field aim guide.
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
    internal string ControlsForCheck => _hintLabel.Text;
    internal bool ShowsTimingNeedleForCheck => _accuracyTrack.ShowNeedle;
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
        _titleLabel.Text = title;
        _panelStyle.BorderColor = accentColor;
        UpdateStageCues();
        UpdatePreview(force: true);
        UpdateVisuals();
        Visible = true;
        UiPanelFade.Show(_panel);
        return true;
    }

    public void Close()
    {
        _stage = MeterStage.Hidden;
        _snapshot = null;
        _preview = null;
        _readout = null;
        UiPanelFade.Hide(_panel, onHidden: () => Visible = false);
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

    /// <summary>Completes a running kick-meter fade so checks read the settled hidden state without frames.</summary>
    internal void SettleFadeForCheck() => UiPanelFade.Settle(_panel);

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
        if (cancel && CanCancel)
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
            UpdateStageCues();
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
            _aimOffsetRadians = NudgeAim(_aimOffsetRadians, ReadAimAxis(), delta);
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

        _previewClock += delta;
        if (_previewClock >= PreviewIntervalSeconds)
        {
            UpdatePreview(force: false);
        }

        UpdateVisuals();
    }

    /// <summary>
    /// Applies one frame of aim input. The aim is in the kicker's frame (positive is the kicker's left for either
    /// field direction), and the special-teams camera sits behind the kicker, so right input lowers the angle and
    /// moves the kick to the right of the screen.
    /// </summary>
    internal static float NudgeAim(float aimOffsetRadians, float aimInput, float delta) =>
        MathF.Abs(aimInput) > 0.05f && float.IsFinite(aimInput)
            ? Math.Clamp(aimOffsetRadians - aimInput * AimNudgeRateRadiansPerSecond * delta, -MaxAimRadians, MaxAimRadians)
            : aimOffsetRadians;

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
    }

    private bool CanCancel => _kind is KickKind.FieldGoal or KickKind.Punt;

    private void UpdateStageCues()
    {
        bool aiming = _stage == MeterStage.Power;
        _powerHeader.AddThemeColorOverride("font_color", aiming ? UiTheme.Gold : UiTheme.TextSecondary);
        _accuracyHeader.AddThemeColorOverride("font_color", aiming ? UiTheme.TextSecondary : UiTheme.Gold);
        _accuracyTrack.ShowNeedle = !aiming;
        string action = aiming ? "Lock power" : "Kick";
        string cancel = CanCancel ? "  ·  Esc/B Cancel" : string.Empty;
        _hintLabel.Text = $"←/→ or Stick Aim  ·  Space/A {action}{cancel}";
    }

    private void UpdateVisuals()
    {
        _powerBar.Value = (_stage == MeterStage.Accuracy ? _lockedPower : _powerValue) * 100f;
        _accuracyTrack.Value = _accuracyValue;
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

/// <summary>Timing sweep with a green strike window and amber edge windows.</summary>
internal sealed partial class KickTimingTrack : Control
{
    private const float SweetWindow = 0.18f;
    private const float EdgeWindow = 0.50f;
    private float _value;

    public bool ShowNeedle { get; set; }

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
        DrawRect(new Rect2(left, y - 7f, right - left, 14f), new Color("#ffffff12"));
        DrawRect(new Rect2(center - EdgeWindow * half, y - 7f, EdgeWindow * 2f * half, 14f),
            new Color("#ffd36e33"));
        DrawRect(new Rect2(center - SweetWindow * half, y - 7f, SweetWindow * 2f * half, 14f),
            new Color("#2ea04399"));
        DrawLine(new Vector2(center, y - 9f), new Vector2(center, y + 9f), new Color("#ffffffbb"), 1f);
        if (!ShowNeedle)
        {
            return;
        }

        float x = center + _value * half;
        Color needle = MathF.Abs(_value) <= SweetWindow ? UiTheme.Positive
            : MathF.Abs(_value) <= EdgeWindow ? UiTheme.Gold
            : UiTheme.Danger;
        DrawLine(new Vector2(x, y - 11f), new Vector2(x, y + 11f), needle, 3f);
    }
}
