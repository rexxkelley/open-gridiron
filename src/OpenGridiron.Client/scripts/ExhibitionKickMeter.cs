// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// Two-press Power + Accuracy/Aim kicking meter for human Field Goals, Extra Points, Punts, Kickoffs,
/// and Onside Kicks. Translates player timing and aim into a validated authoritative <see cref="KickIntent"/>.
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

    private readonly PanelContainer _panel;
    private readonly StyleBoxFlat _panelStyle;
    private readonly Label _titleLabel;
    private readonly Label _aimLabel;
    private readonly Label _hintLabel;
    private readonly ProgressBar _powerBar;
    private readonly ProgressBar _accuracyBar;
    private readonly ColorRect _accuracyNeedle;
    private readonly Control _accuracyTrack;

    private MeterStage _stage = MeterStage.Hidden;
    private KickKind _kind = KickKind.FieldGoal;
    private float _powerValue;
    private float _powerDirection = 1f;
    private float _lockedPower;
    private float _accuracyValue;
    private float _accuracyDirection = 1f;
    private float _aimOffsetRadians;

    public ExhibitionKickMeter()
    {
        Name = "ExhibitionKickMeter";
        Layer = 25;
        Visible = false;

        _panelStyle = new StyleBoxFlat
        {
            BgColor = new Color("#0e1821eb"),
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
            ContentMarginTop = 14,
            ContentMarginBottom = 14
        };

        _panel = new PanelContainer
        {
            Name = "KickMeterPanel",
            AnchorLeft = 0.5f,
            AnchorRight = 0.5f,
            AnchorTop = 1f,
            AnchorBottom = 1f,
            OffsetLeft = -230,
            OffsetRight = 230,
            OffsetTop = -210,
            OffsetBottom = -28
        };
        _panel.AddThemeStyleboxOverride("panel", _panelStyle);
        AddChild(_panel);

        var vbox = new VBoxContainer { Name = "KickMeterLayout" };
        vbox.AddThemeConstantOverride("separation", 8);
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

        _aimLabel = new Label
        {
            Text = "AIM: CENTER",
            HorizontalAlignment = HorizontalAlignment.Right
        };
        _aimLabel.AddThemeFontSizeOverride("font_size", 14);
        _aimLabel.AddThemeColorOverride("font_color", new Color("#cde0ee"));
        header.AddChild(_aimLabel);

        var powerHeader = new Label { Text = "1. POWER (Sweet spot 85-98%)" };
        powerHeader.AddThemeFontSizeOverride("font_size", 12);
        powerHeader.AddThemeColorOverride("font_color", new Color("#a8c2d4"));
        vbox.AddChild(powerHeader);

        _powerBar = new ProgressBar
        {
            MinValue = 0,
            MaxValue = 100,
            Value = 0,
            ShowPercentage = true,
            CustomMinimumSize = new Vector2(0, 22)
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

        var accHeader = new Label { Text = "2. ACCURACY (Lock in green center)" };
        accHeader.AddThemeFontSizeOverride("font_size", 12);
        accHeader.AddThemeColorOverride("font_color", new Color("#a8c2d4"));
        vbox.AddChild(accHeader);

        _accuracyTrack = new Control
        {
            CustomMinimumSize = new Vector2(0, 24),
            ClipContents = true
        };
        vbox.AddChild(_accuracyTrack);

        var trackBg = new ColorRect
        {
            AnchorLeft = 0,
            AnchorRight = 1,
            AnchorTop = 0,
            AnchorBottom = 1,
            Color = new Color("#1a2b38")
        };
        _accuracyTrack.AddChild(trackBg);

        var sweetSpot = new ColorRect
        {
            AnchorLeft = 0.41f,
            AnchorRight = 0.59f,
            AnchorTop = 0,
            AnchorBottom = 1,
            Color = new Color("#2ea043c0")
        };
        _accuracyTrack.AddChild(sweetSpot);

        var centerLine = new ColorRect
        {
            AnchorLeft = 0.495f,
            AnchorRight = 0.505f,
            AnchorTop = 0,
            AnchorBottom = 1,
            Color = new Color("#ffffffcc")
        };
        _accuracyTrack.AddChild(centerLine);

        _accuracyBar = new ProgressBar
        {
            Visible = false,
            MinValue = -100,
            MaxValue = 100,
            Value = 0
        };
        _accuracyTrack.AddChild(_accuracyBar);

        _accuracyNeedle = new ColorRect
        {
            Size = new Vector2(8, 24),
            Color = new Color("#ffd36e")
        };
        _accuracyTrack.AddChild(_accuracyNeedle);

        _hintLabel = new Label
        {
            Text = "A/D or Left Stick: Aim   |   Space / Enter / A: Lock Power",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _hintLabel.AddThemeFontSizeOverride("font_size", 13);
        _hintLabel.AddThemeColorOverride("font_color", new Color("#dce9f2"));
        vbox.AddChild(_hintLabel);
    }

    public event Action<KickIntent>? KickSubmitted;
    public event Action? KickCancelled;

    public bool IsActive => _stage != MeterStage.Hidden;
    public KickKind ActiveKind => _kind;

    public void Open(KickKind kind, string title, Color accentColor)
    {
        _kind = kind;
        _stage = MeterStage.Power;
        _powerValue = 0.15f;
        _powerDirection = 1f;
        _lockedPower = 0.85f;
        _accuracyValue = 0f;
        _accuracyDirection = 1f;
        _aimOffsetRadians = 0f;
        _titleLabel.Text = title;
        _panelStyle.BorderColor = accentColor;
        _hintLabel.Text = "Left/Right: Aim   |   Space / Enter / A: Lock Power   |   Esc / B: Cancel";
        UpdateVisuals();
        Visible = true;
    }

    public void Close()
    {
        _stage = MeterStage.Hidden;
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

    /// <summary>Deterministic helper for automated checks to step and complete the 2-press meter.</summary>
    public KickIntent CompleteForCheck(float power01 = 0.92f, float accuracySigned = 0f, float aimOffsetRadians = 0f)
    {
        KickIntent intent = BuildIntent(_kind, power01, accuracySigned, aimOffsetRadians);
        Close();
        KickSubmitted?.Invoke(intent);
        return intent;
    }

    public override void _Process(double delta)
    {
        if (_stage == MeterStage.Hidden || !double.IsFinite(delta) || delta <= 0)
        {
            return;
        }

        float dt = (float)Math.Min(delta, 0.05);
        if (_stage == MeterStage.Power)
        {
            float aimInput = ReadAimAxis();
            if (MathF.Abs(aimInput) > 0.05f)
            {
                // Positive lateral Y is field-left in simulation coordinates.
                _aimOffsetRadians = Math.Clamp(_aimOffsetRadians - aimInput * AimNudgeRateRadiansPerSecond * dt,
                    -MaxAimRadians, MaxAimRadians);
            }

            _powerValue += _powerDirection * PowerSpeedPerSecond * dt;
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
            _accuracyValue += _accuracyDirection * AccuracySpeedPerSecond * dt;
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

        UpdateVisuals();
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

        if (_stage == MeterStage.Power)
        {
            _lockedPower = _powerValue;
            _stage = MeterStage.Accuracy;
            _accuracyValue = -0.85f;
            _accuracyDirection = 1f;
            _hintLabel.Text = "Space / Enter / A: Lock Accuracy to KICK!";
            UpdateVisuals();
            GetViewport().SetInputAsHandled();
        }
        else if (_stage == MeterStage.Accuracy)
        {
            KickIntent intent = BuildIntent(_kind, _lockedPower, _accuracyValue, _aimOffsetRadians);
            Close();
            KickSubmitted?.Invoke(intent);
            GetViewport().SetInputAsHandled();
        }
    }

    private void UpdateVisuals()
    {
        float shownPower = _stage == MeterStage.Accuracy ? _lockedPower : _powerValue;
        _powerBar.Value = shownPower * 100f;
        _accuracyBar.Value = _accuracyValue * 100f;

        float trackWidth = MathF.Max(120f, _accuracyTrack.Size.X);
        float normalized = (_accuracyValue + 1f) * 0.5f;
        _accuracyNeedle.Position = new Vector2(normalized * (trackWidth - _accuracyNeedle.Size.X), 0f);
        _accuracyNeedle.Color = MathF.Abs(_accuracyValue) <= 0.18f
            ? new Color("#4ee476")
            : new Color("#ffd36e");

        float degrees = MathF.Round(Mathf.RadToDeg(-_aimOffsetRadians));
        _aimLabel.Text = MathF.Abs(degrees) < 0.5f
            ? "AIM: CENTER"
            : degrees > 0
                ? string.Create(CultureInfo.InvariantCulture, $"AIM: RIGHT {degrees:0}°")
                : string.Create(CultureInfo.InvariantCulture, $"AIM: LEFT {MathF.Abs(degrees):0}°");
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
