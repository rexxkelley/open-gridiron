// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>One committed tackle's visual contact, weight transfer and landing.</summary>
internal sealed class TackleFollowThrough
{
    private const float Step = 1f / 120f;
    private const float ClipSeconds = 0.85f;
    private const float HipDropMeters = 0.37f;
    private readonly Vector3 _axis;
    private readonly float _gapAdjustment;
    private readonly float _runnerWeight;
    private readonly float _driveDuration;
    private Vector3 _velocity;
    private Vector3 _travel;
    private float _accumulator;
    private float _age;
    private float _compression;
    private float _compressionVelocity;
    private float _drop;
    private float _dropVelocity;
    private float _settle;
    private float _phase;

    public TackleFollowThrough(ContactActor defender, ContactActor runner, PlayerSnapshot hitDefender,
        PlayerSnapshot hitRunner, PlayerSnapshot incomingDefender, PlayerSnapshot incomingRunner)
    {
        Defender = defender;
        Runner = runner;
        Vector3 difference = Ground(PracticeField.Point(hitRunner.PositionMeters - hitDefender.PositionMeters));
        Vector3 runnerVelocity = Ground(PracticeField.Point(incomingRunner.VelocityMetersPerSecond));
        Vector3 defenderVelocity = Ground(PracticeField.Point(incomingDefender.VelocityMetersPerSecond));
        float gap = difference.Length();
        float runnerYaw = PracticeView.InterpolateYaw(hitRunner.HeadingRadians, hitRunner.HeadingRadians, 1f);
        var runnerBasis = new Basis(Vector3.Up, runnerYaw);
        _axis = gap > 0.01f ? difference / gap : -runnerBasis.Z;
        float closing = Mathf.Clamp((defenderVelocity - runnerVelocity).Dot(_axis), 0f, 9f);
        _runnerWeight = MassProxy(runner) / (MassProxy(defender) + MassProxy(runner));
        _velocity = (runnerVelocity * _runnerWeight + defenderVelocity * (1f - _runnerWeight) +
            _axis * closing * 0.18f).LimitLength(3.4f);
        float gripDistance = 0.85f * (defender.CollisionRadius + runner.CollisionRadius);
        _gapAdjustment = Mathf.Clamp(gap - gripDistance, -0.24f, 0.44f);
        _compressionVelocity = Mathf.Clamp(closing * 0.24f, 0f, 1.7f);
        _driveDuration = Mathf.Lerp(0.24f, 0.16f, closing / 9f);

        Defender.StartPairedFinish(ContactAnimationPlan.WrapDriveFinish, defender: true);
        string runnerClip = (_axis + _velocity * 0.20f).Dot(runnerBasis.X) < -0.06f
            ? ContactAnimationPlan.WrapDrivenDownRight
            : ContactAnimationPlan.WrapDrivenDown;
        Runner.StartPairedFinish(runnerClip, defender: false);
    }

    public ContactActor Defender { get; }
    public ContactActor Runner { get; }
    public bool Gripping => _phase < 0.81f;

    public void Advance(float seconds)
    {
        if (_phase >= 1f || seconds <= 0f)
        {
            return;
        }

        _accumulator += Mathf.Min(seconds, 0.1f);
        while (_accumulator >= Step)
        {
            _accumulator -= Step;
            Integrate();
        }

        Vector3 correction = _axis * _compression;
        Defender.SamplePairedFinish(_travel + correction * _runnerWeight, _phase * ClipSeconds);
        Runner.SamplePairedFinish(_travel - correction * (1f - _runnerWeight), _phase * ClipSeconds);
    }

    private void Integrate()
    {
        _age += Step;
        bool landed = _drop >= HipDropMeters;
        // One shared momentum after the grip takes load. The turf stops the pair more quickly after landing.
        _velocity *= Mathf.Exp(-(landed ? 17f : 9f) * Step);
        _travel = (_travel + _velocity * Step).LimitLength(0.37f);
        _compressionVelocity += (170f * (_gapAdjustment - _compression) - 25f * _compressionVelocity) * Step;
        _compression = Mathf.Clamp(_compression + _compressionVelocity * Step, -0.25f, 0.46f);

        if (_age <= _driveDuration)
        {
            _phase = 0.30f * _age / _driveDuration;
        }
        else if (!landed)
        {
            _dropVelocity += 9.81f * Step;
            _drop = Mathf.Min(HipDropMeters, _drop + _dropVelocity * Step);
            _phase = 0.30f + 0.48f * _drop / HipDropMeters;
        }
        else
        {
            _settle += Step;
            _phase = 0.78f + 0.22f * Mathf.SmoothStep(0f, 0.18f, _settle);
        }
    }

    private static float MassProxy(ContactActor actor) => actor.Height * actor.CollisionRadius * actor.CollisionRadius;
    private static Vector3 Ground(Vector3 value) => new(value.X, 0f, value.Z);
}
