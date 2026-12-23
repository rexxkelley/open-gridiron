// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>Snapshot-driven football with a skeletal grip while possessed and a canonical GLB or an original procedural fallback.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the ball nodes through the scene tree and reference-counts mesh resources.")]
internal sealed class PassingBallVisual
{
    private readonly Node3D _root;
    private readonly Node3D _correction;
    private readonly MeshInstance3D _groundShadow;
    private readonly StandardMaterial3D _shadowMaterial;
    private readonly MeshInstance3D _landingReticle;
    private bool _snap = true;
    private bool _snapFlightActive;
    private Vector3 _snapFlightStart;
    private Vector3 _snapFlightEnd;
    private float _snapFlightProgress;
    private float _snapFlightLoft;
    private PlayerHands? _heldHands;
    private PlayerHands? _releaseHands;
    private PlayerId? _displayOwner;
    private Vector3? _gatherPoint;
    private long _gatherTick;

    public PassingBallVisual(Node3D scene)
    {
        _root = new Node3D { Name = "Football" };
        scene.AddChild(_root);
        _correction = new Node3D { Name = "LongAxisCorrection", Quaternion = PassingVisualMath.BallCorrection };
        _root.AddChild(_correction);
        HasAsset = TryAttachAsset();
        if (!HasAsset)
        {
            AttachFallback();
        }

        _shadowMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            AlbedoColor = new Color(0.03f, 0.05f, 0.04f, 0.36f)
        };
        _groundShadow = new MeshInstance3D
        {
            Name = "BallGroundShadow",
            Mesh = new CylinderMesh
            {
                TopRadius = 0.22f,
                BottomRadius = 0.22f,
                Height = 0.004f,
                RadialSegments = 20,
                Rings = 1,
                Material = _shadowMaterial
            },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        scene.AddChild(_groundShadow);

        _landingReticle = new MeshInstance3D
        {
            Name = "BallLandingReticle",
            Mesh = new TorusMesh
            {
                InnerRadius = 0.50f,
                OuterRadius = 0.64f,
                Rings = 28,
                RingSegments = 8
            },
            Scale = new Vector3(1.0f, 0.2f, 1.0f),
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                AlbedoColor = new Color(1.0f, 0.84f, 0.28f, 0.88f)
            },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        scene.AddChild(_landingReticle);

        _root.Visible = false;
    }

    public Node3D Root => _root;
    public bool HasAsset { get; }
    public string Source => HasAsset ? "football.glb" : "procedural";
    public bool Visible => _root.Visible;
    public bool Held => _heldHands is not null;

    /// <summary>
    /// Presentation-only shotgun snap override. While active the ball is drawn on the authored path from the
    /// center's snap spot to the quarterback's hand; the authoritative ball snapshot is untouched.
    /// </summary>
    /// <param name="loft">How far the path rises over the straight line.</param>
    public void SetSnapFlight(Vector3 start, Vector3 end, float progress, float loft = 0.24f)
    {
        _snapFlightLoft = loft;
        _snapFlightActive = true;
        _snapFlightStart = start;
        _snapFlightEnd = end;
        _snapFlightProgress = float.IsFinite(progress) ? Mathf.Clamp(progress, 0, 1) : 0;
    }

    public void ClearSnapFlight() => _snapFlightActive = false;

    /// <summary>The catch being completed, while the ball is still on its way from his hands to his side.</summary>
    internal BallReception? Reception { get; set; }

    /// <summary>Where that catch is made this frame; it moves with the man.</summary>
    internal Vector3 CatchPoint { get; set; }

    private const float SeatSeconds = 0.1f;
    private Vector3 _arrivalOffset;
    private float _arrivalStart;
    private Quaternion _arrivalTurn = Quaternion.Identity;
    private Vector3? _seat;
    private float _arrival = 1f;
    private float _flightSeconds;
    private bool _arriving;
    private bool _handed;
    private bool _handing;
    private const float LaunchSeconds = 0.3f;
    private Vector3 _launchOffset;
    private Quaternion _launchTurn = Quaternion.Identity;
    private long _launchTick;
    private float _launchSeconds = LaunchSeconds;

    public bool SnapFlightActive => _snapFlightActive;

    public void Reset()
    {
        ClearSnapFlight();
        BindHands(null);
        ClearReleaseHands();
        _displayOwner = null;
        _gatherPoint = null;
        Reception = null;
        _arrival = 1f;
        _flightSeconds = 0f;
        _seat = Vector3.Zero;
        _arriving = _handed = _handing = false;
        _launchOffset = Vector3.Zero;
        _root.Visible = false;
        _groundShadow.Visible = false;
        _landingReticle.Visible = false;
        _snap = true;
    }

    public void SetSnap() => _snap = true;

    /// <summary>Presentation-only dead ball between plays: drawn free at a world point, out of every hand.</summary>
    public void PlaceDead(Vector3 position)
    {
        ClearSnapFlight();
        BindHands(null);
        ClearReleaseHands();
        _displayOwner = null;
        _root.Visible = true;
        _root.Position = position;
        _landingReticle.Visible = false;
        UpdateGroundShadow();
        _snap = true;
    }

    public void Update(PassingSnapshot? previous, PassingSnapshot? current, SimulationTick tick, float alpha,
        double stepSeconds, PlayerHands? ownerHands, string? clip, float ownerHeight,
        bool showLandingReticle = true, Vector3? fieldingPoint = null)
    {
        if (current?.Ball is not { } ball || !PassingVisualMath.IsFinite(ball.PositionMeters) ||
            !PassingVisualMath.IsFinite(ball.Orientation))
        {
            Reset();
            return;
        }

        BallSnapshot? prior = previous?.Ball;
        Vector3 position = PracticeField.Point(ball.PositionMeters);
        Vector3 from = prior is { } previousBall && PassingVisualMath.IsFinite(previousBall.PositionMeters)
            ? PracticeField.Point(previousBall.PositionMeters)
            : position;
        bool snap = _snap || prior is null || from.DistanceSquaredTo(position) > 9;
        bool launch = ball.Phase == BallPhase.InFlight && prior is { Phase: BallPhase.Preparing };
        PlayerHands? releasing = launch ? _releaseHands ?? _heldHands : null;
        if (launch && releasing is { } let && !snap && _root.Visible && GodotObject.IsInstanceValid(let) && let.Authored is not null)
        {
            // It leaves the hand that is drawn throwing it, and finds the true flight within a few metres of there.
            _launchOffset = (_root.GlobalPosition - PracticeField.Point(current.Diagnostics.ReleasePositionMeters)).LimitLength(0.9f);
            _launchTurn = _root.Quaternion;
            _launchTick = tick.Value;
            // One that is only dropped is on the foot sooner than a pass is out of sight of the hand.
            _launchSeconds = current.ScheduledTransitionTick is { } next ? MathF.Min(LaunchSeconds, 0.7f * (float)((next.Value - tick.Value) * stepSeconds)) : LaunchSeconds;
            releasing = null;
        }

        if (ball.Owner != _displayOwner || snap)
        {
            _gatherPoint = fieldingPoint ?? (!snap && ball.Owner.HasValue && prior is { } incoming
                ? incoming.Owner is not null && _root.Visible
                    ? _root.GlobalPosition
                    : from + PracticeField.Point(incoming.VelocityMetersPerSecond) * (float)(stepSeconds * 0.5)
                : null);
            _gatherTick = tick.Value;
            _arriving = Reception is not null && !snap && ball.Owner.HasValue && prior is { Phase: BallPhase.InFlight or BallPhase.Loose };
            _arrival = _arriving ? 0f : 1f;
            _handed = !snap && !_arriving && ball.Owner.HasValue && (prior is { Owner: not null } or { Phase: BallPhase.InFlight or BallPhase.Loose or BallPhase.Grounded }) && _root.Visible && ownerHands?.Authored is not null;
            _handing = _handed;
            _flightSeconds = 0f;
            _seat = _arriving ? null : Vector3.Zero;
            Reception = _arriving ? Reception : null;
            _displayOwner = ball.Owner;
        }

        BindHands(ball.Owner.HasValue ? ownerHands : null);
        _root.Visible = true;
        if (_heldHands is { } hands)
        {
            ClearReleaseHands();
            float gatherAge = (float)((tick.Value - _gatherTick + alpha) * stepSeconds);
            _arrival = Reception is null && !_arriving && !_handed ? 1f : gatherAge;
            ConfigureGrip(hands, clip, ball.Phase, position, ownerHeight, gatherAge);
            PoseHeld(armsPosed: false);
        }
        else
        {
            UpdateReleaseHands(current, tick, alpha, stepSeconds, releasing);
            Vector3 release = PracticeField.Point(current.Diagnostics.ReleasePositionMeters);
            if (launch)
            {
                from = release;
            }

            _root.Position = snap ? position : PassingVisualMath.InterpolatePosition(from, position, alpha);
            _root.Quaternion = snap || launch
                ? PassingVisualMath.ToGodot(ball.Orientation)
                : PassingVisualMath.InterpolateOrientation(PassingVisualMath.ToGodot(prior!.Value.Orientation),
                    PassingVisualMath.ToGodot(ball.Orientation), alpha);
            if (_launchOffset != Vector3.Zero)
            {
                float left = ball.Phase == BallPhase.InFlight && !snap
                    ? 1f - Mathf.SmoothStep(0f, _launchSeconds, (float)((tick.Value - _launchTick + alpha) * stepSeconds))
                    : 0f;
                _root.Position += _launchOffset * left;
                _root.Quaternion = _root.Quaternion.Slerp(_launchTurn, left * left);
                _launchOffset = left > 0f ? _launchOffset : Vector3.Zero;
            }

            UpdateGroundShadow();
        }

        System.Numerics.Vector3? predictedLandingMeters = current.Diagnostics.PredictedLandingMeters;
        if (showLandingReticle && ball.Phase == BallPhase.InFlight &&
            predictedLandingMeters is { } landing && PassingVisualMath.IsFinite(landing))
        {
            Vector3 landingPoint = PracticeField.Point(landing);
            _landingReticle.Position = new Vector3(landingPoint.X, 0.038f, landingPoint.Z);
            _landingReticle.Visible = true;
        }
        else
        {
            _landingReticle.Visible = false;
        }

        ApplySnapFlight();
        _snap = false;
    }

    private void ApplySnapFlight()
    {
        if (!_snapFlightActive)
        {
            return;
        }

        Vector3 control = (_snapFlightStart + _snapFlightEnd) * 0.5f + Vector3.Up * _snapFlightLoft;
        float t = _snapFlightProgress;
        Vector3 first = _snapFlightStart.Lerp(control, t);
        Vector3 second = control.Lerp(_snapFlightEnd, t);
        Vector3 point = first.Lerp(second, t);
        Vector3 tangent = (control - _snapFlightStart).Lerp(_snapFlightEnd - control, t);
        _root.GlobalPosition = point;
        if (tangent.LengthSquared() > 0.000001f)
        {
            System.Numerics.Vector3 simulation = System.Numerics.Vector3.Normalize(
                FieldCoordinates.FromGodot(new System.Numerics.Vector3(tangent.X, tangent.Y, tangent.Z)));
            var orientation = System.Numerics.Quaternion.CreateFromAxisAngle(
                System.Numerics.Vector3.UnitZ, MathF.Atan2(simulation.Y, simulation.X));
            _root.GlobalBasis = new Basis(PassingVisualMath.ToGodot(orientation));
        }
        else
        {
            _root.GlobalBasis = new Basis(PassingVisualMath.ToGodot(System.Numerics.Quaternion.Identity));
        }

        UpdateGroundShadow();
        _landingReticle.Visible = false;
    }

    private void BindHands(PlayerHands? hands)
    {
        if (_heldHands == hands)
        {
            return;
        }

        if (_heldHands is { } old && GodotObject.IsInstanceValid(old))
        {
            old.Skeleton.SkeletonUpdated -= UpdateHeldPose;
            old.SetBallGrip(BallGrip.None);
        }

        _heldHands = hands;
        if (hands is not null)
        {
            hands.Skeleton.SkeletonUpdated += UpdateHeldPose;
        }
    }

    private void ConfigureGrip(PlayerHands hands, string? clip, BallPhase phase, Vector3 snapshotPoint,
        float height, float gatherAge)
    {
        if (_snapFlightActive)
        {
            // Not his yet.
            hands.SetBallGrip(BallGrip.None);
        }
        else if (hands.Authored is not null && phase is BallPhase.Possessed or BallPhase.Preparing)
        {
            hands.SetBallGrip(BallGrip.Held);
        }
        else if (Reception is { } arriving && gatherAge < arriving.FlightSeconds && phase == BallPhase.Possessed)
        {
            // Still in the air as drawn: the hands are closing on it by themselves.
            hands.SetBallGrip(BallGrip.None);
        }
        else if (Reception is { } reception && (gatherAge -= reception.FlightSeconds) < reception.SecureSeconds &&
            phase == BallPhase.Possessed)
        {
            // Taken where it came, given with, and brought in to the side it will be carried on.
            float settle = reception.FullBody ? 0f : Mathf.SmoothStep(0.07f, reception.SecureSeconds, gatherAge);
            float follow = reception.FullBody ? 1f - Mathf.SmoothStep(0.03f, 0.2f, gatherAge) : 1f;
            float release = 1f - Mathf.SmoothStep(0.72f, 1f, gatherAge / reception.SecureSeconds);
            // The far hand joins a one-handed catch once it has stuck.
            float second = reception is { OneHand: true, LeftHand: false } ? Mathf.SmoothStep(0.05f, 0.2f, gatherAge) * release : release;
            hands.SetBallGrip(BallGrip.TwoHands, CatchPoint.Lerp(hands.CarryPalm(), settle), follow, second);
        }
        else if (phase == BallPhase.Preparing && PassAnimationPlan.IsThrow(clip))
        {
            // The preparation snapshot has the proxy carry point. The release tick supplies its exact origin.
            Vector3 releaseHint = snapshotPoint + Vector3.Up * (0.24f * height);
            float release = PassAnimationPlan.ReleaseSeconds(clip);
            float weight = Mathf.SmoothStep(release * 0.7f, release, (float)hands.ClipSeconds);
            hands.SetBallGrip(BallGrip.Throw, releaseHint, weight);
        }
        else if (clip is "ReceiveSnap" or "Dropback" or "PreSnap")
        {
            float weight = 1 - Mathf.SmoothStep(0.035f, 0.15f, gatherAge);
            hands.SetBallGrip(BallGrip.TwoHands, _gatherPoint, weight);
        }
        else if (clip is "CatchRun" or "CatchHigh" or "CatchLow" or "CatchElevated" && hands.ClipSeconds < 0.68)
        {
            float weight = 1 - Mathf.SmoothStep(0.035f, 0.15f, gatherAge);
            float mix = 1 - Mathf.SmoothStep(0.50f, clip == "CatchRun" ? 0.58f : 0.68f, (float)hands.ClipSeconds);
            hands.SetBallGrip(BallGrip.TwoHands, _gatherPoint, weight, mix);
        }
        else if (_gatherPoint is { } arrival && gatherAge < 0.18f &&
                 (clip is null || LocomotionPlayback.IsGait(clip)))
        {
            float settle = Mathf.SmoothStep(0.035f, 0.18f, gatherAge);
            Vector3 tucked = hands.CarryPalm();
            hands.SetBallGrip(BallGrip.TwoHands, arrival.Lerp(tucked, settle), twoHandMix: 1 - settle);
        }
        else if (hands.Switching is { } changing && phase == BallPhase.Possessed)
        {
            float across = Mathf.SmoothStep(0f, PlayerHands.SwitchSettleSeconds, changing);
            if (changing < 0f)
            {
                hands.SetBallGrip(BallGrip.Cover);
            }
            else
            {
                hands.SetBallGrip(BallGrip.TwoHands, hands.CarryPalm(right: hands.LeftTuck).Lerp(hands.CarryPalm(), across), twoHandMix: 1f - across);
            }
        }
        else if (ContactAnimationPlan.IsCarrierAction(clip) || ContactAnimationPlan.IsReachingDive(clip))
        {
            hands.SetBallGrip(BallGrip.CarrierAction);
        }
        else
        {
            // After the two-hand secure, a catch goes straight to the high-and-tight tuck while its legs finish.
            bool locomoting = LocomotionPlayback.IsLocomotion(clip) || ContactAnimationPlan.IsTuckedMove(clip) ||
                clip is "CatchRun" or "CatchHigh" or "CatchLow" or "CatchElevated";
            // Under contact (wrapped, protecting, stumbling) the carrier keeps the tuck and covers the nose.
            hands.SetBallGrip(clip is ContactAnimationPlan.CarryProtect or ContactAnimationPlan.Stumble ||
                hands.Bracing && LocomotionPlayback.IsLocomotion(clip) ? BallGrip.Cover
                : !locomoting ? BallGrip.AuthoredTuck
                : hands.Passer && PocketGait(clip) ? BallGrip.Pocket
                : BallGrip.Carry);
        }
    }

    /// <summary>A passer keeps the two-hand pocket hold until he runs: dropping, setting, shuffling or jogging.</summary>
    internal static bool PocketGait(string? clip) => clip is null or "Idle" or "Walk" or "Jog" or "Backpedal" or
        "StrafeLeft" or "StrafeRight" or "Brake" or "CutLeft" or "CutRight";

    private void UpdateReleaseHands(PassingSnapshot passing, SimulationTick tick, float alpha, double stepSeconds,
        PlayerHands? releasing)
    {
        if (releasing is not null)
        {
            _releaseHands = releasing;
        }

        if (_releaseHands is not { } thrower)
        {
            return;
        }

        float age = (float)((tick.Value - passing.PhaseStartedTick.Value + alpha) * stepSeconds);
        if (passing.Ball.Phase != BallPhase.InFlight || age >= 0.08f || !GodotObject.IsInstanceValid(thrower))
        {
            ClearReleaseHands();
            return;
        }

        thrower.SetBallGrip(BallGrip.Throw, PracticeField.Point(passing.Diagnostics.ReleasePositionMeters),
            1 - Mathf.SmoothStep(0.02f, 0.08f, age));
    }

    private void ClearReleaseHands()
    {
        if (_releaseHands is { } hands && GodotObject.IsInstanceValid(hands))
        {
            hands.SetBallGrip(BallGrip.None);
        }

        _releaseHands = null;
    }

    private void UpdateHeldPose() => PoseHeld(armsPosed: true);

    /// <param name="armsPosed">The skeleton has this frame's arms; before that a palm is only where the clip has it.</param>
    private void PoseHeld(bool armsPosed)
    {
        if (_snapFlightActive)
        {
            return;
        }

        if (!GodotObject.IsInstanceValid(_root) || !_root.IsInsideTree() ||
            _heldHands is not { } hands || !GodotObject.IsInstanceValid(hands) ||
            !hands.IsInsideTree() || !hands.Skeleton.IsInsideTree() || !hands.IsVisibleInTree())
        {
            return;
        }

        Transform3D grip = hands.HeldBallPose();
        Quaternion held = grip.Basis.GetRotationQuaternion() * PassingVisualMath.BallCorrection.Inverse();
        if (_arriving && Reception is { } reception)
        {
            // It keeps the line it was on, seen from the man it is going to, until it is in his hands.
            (_arrivalOffset, _arrivalTurn) = (_root.GlobalPosition - CatchPoint, _root.GlobalBasis.GetRotationQuaternion());
            _arriving = false;
            _flightSeconds = reception.FlightSeconds;
            // It was last drawn a frame ago, and has been moving since.
            _arrivalStart = _arrival - Mathf.Clamp((float)_root.GetProcessDeltaTime(), 0f, 0.034f);
        }

        if (_handing)
        {
            if (!armsPosed)
            {
                // It stays where it was last drawn until the arms it is going into are where they belong.
                return;
            }

            // From one man's hands to the other's without a jump, whatever is left between them.
            (_seat, _arrivalTurn, _handing) = ((_root.GlobalPosition - grip.Origin).LimitLength(0.5f), _root.GlobalBasis.GetRotationQuaternion(), false);
        }

        if (_arrival < _flightSeconds)
        {
            _root.GlobalPosition = CatchPoint + _arrivalOffset * ((_flightSeconds - _arrival) / (_flightSeconds - _arrivalStart));
            _root.GlobalBasis = new Basis(_arrivalTurn);
            _seat = null;
        }
        else if (_seat is null && !armsPosed)
        {
            _root.GlobalPosition = CatchPoint;
        }
        else
        {
            // The last few centimetres between where it was caught and how it is held.
            _seat ??= CatchPoint - grip.Origin;
            float seated = Mathf.SmoothStep(0f, SeatSeconds, _arrival - _flightSeconds);
            _root.GlobalPosition = grip.Origin + _seat.Value * (1f - seated);
            _root.GlobalBasis = new Basis(seated >= 1f ? held : _arrivalTurn.Slerp(held, seated));
        }

        UpdateGroundShadow();
    }

    private void UpdateGroundShadow()
    {
        float height = _root.Position.Y;
        if (height > 0.08f)
        {
            float t = Mathf.Clamp((height - 0.08f) / 14.0f, 0f, 1f);
            float scale = Mathf.Lerp(1.0f, 2.2f, t);
            _groundShadow.Position = new Vector3(_root.Position.X, 0.024f, _root.Position.Z);
            _groundShadow.Scale = new Vector3(scale, 1.0f, scale);
            _shadowMaterial.AlbedoColor = new Color(0.03f, 0.05f, 0.04f, Mathf.Lerp(0.36f, 0.10f, t));
            _groundShadow.Visible = true;
        }
        else
        {
            _groundShadow.Visible = false;
        }
    }

    private bool TryAttachAsset()
    {
        const string path = "res://assets/m2/football.glb";
        if (!ResourceLoader.Exists(path) || GD.Load<PackedScene>(path) is not { } scene)
        {
            return false;
        }

        Node model = scene.Instantiate();
        if (model is not Node3D ball)
        {
            model.Free();
            return false;
        }

        _correction.AddChild(ball);
        return true;
    }

    private void AttachFallback()
    {
        var material = new StandardMaterial3D
        {
            AlbedoColor = new Color("#6b3f24"),
            Roughness = 0.62f,
            Metallic = 0.02f
        };
        _correction.AddChild(new MeshInstance3D
        {
            Name = "ProceduralFootball",
            Mesh = new SphereMesh
            {
                Radius = 0.5f,
                Height = 1,
                RadialSegments = 20,
                Rings = 10,
                Material = material
            },
            Scale = new Vector3(0.172f, 0.172f, 0.28f)
        });
        _correction.AddChild(new MeshInstance3D
        {
            Name = "Laces",
            Position = new Vector3(0, 0.086f, 0),
            Mesh = new BoxMesh
            {
                Size = new Vector3(0.018f, 0.008f, 0.095f),
                Material = new StandardMaterial3D
                {
                    AlbedoColor = new Color("#eee7d5"),
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
                }
            }
        });
    }
}
