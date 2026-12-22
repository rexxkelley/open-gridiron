// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// Lightweight, zero-allocation pooled spray of torn grass blades and a little soil, emitted when a tackled body impacts
/// the natural-grass field (no rubber crumb: these stadiums play on grass).
/// Purely cosmetic presentation; never affects gameplay state.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the attached MultiMeshInstance3D through the scene tree.")]
internal sealed class TackleTurfSpray
{
    private const int Capacity = 48;
    private readonly MultiMesh _mesh;
    private readonly MultiMeshInstance3D _instance;
    private readonly Vector3[] _pos = new Vector3[Capacity];
    private readonly Vector3[] _vel = new Vector3[Capacity];
    private readonly float[] _life = new float[Capacity];
    private readonly float[] _maxLife = new float[Capacity];
    private readonly float[] _scale = new float[Capacity];
    private int _cursor;
    private int _activeCount;
    private uint _rng = 0x9E3779B9u;

    public TackleTurfSpray(Node3D scene)
    {
        // Thin blade-shaped slivers rather than chunky cubes, so a burst reads as torn grass, not debris.
        var crumb = new BoxMesh
        {
            Size = new Vector3(0.012f, 0.005f, 0.055f),
            Material = new StandardMaterial3D
            {
                VertexColorUseAsAlbedo = true,
                Roughness = 0.92f
            }
        };
        _mesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            InstanceCount = Capacity,
            Mesh = crumb
        };
        for (int i = 0; i < Capacity; i++)
        {
            _mesh.SetInstanceTransform(i, new Transform3D(Basis.Identity.Scaled(Vector3.Zero), Vector3.Zero));
            _mesh.SetInstanceColor(i, SprayColor(i));
        }

        _instance = new MultiMeshInstance3D
        {
            Name = "TackleTurfSpray",
            Multimesh = _mesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        scene.AddChild(_instance);
    }

    public void Reset()
    {
        _activeCount = 0;
        _instance.Visible = false;
        for (int i = 0; i < Capacity; i++)
        {
            _life[i] = 0f;
            _mesh.SetInstanceTransform(i, new Transform3D(Basis.Identity.Scaled(Vector3.Zero), Vector3.Zero));
        }
    }

    /// <param name="strength">0..1: how much turf the landing tears up.</param>
    public void EmitBurst(Vector3 impactPoint, Vector3 slideVelocity, float strength = 1f)
    {
        int burst = Mathf.RoundToInt(16f * Mathf.Clamp(strength, 0.1f, 1f));
        Vector3 carry = slideVelocity.LimitLength(5.5f) * 0.45f;
        for (int k = 0; k < burst; k++)
        {
            int idx = _cursor;
            _cursor = (_cursor + 1) % Capacity;
            float angle = NextFloat() * Mathf.Tau;
            float spread = (0.65f + NextFloat() * 1.95f) * Mathf.Lerp(0.5f, 1f, strength);
            float lift = (1.15f + NextFloat() * 1.85f) * Mathf.Lerp(0.5f, 1f, strength);
            _pos[idx] = impactPoint + new Vector3(Mathf.Cos(angle) * 0.14f, 0.03f, Mathf.Sin(angle) * 0.14f);
            _vel[idx] = carry + new Vector3(Mathf.Cos(angle) * spread, lift, Mathf.Sin(angle) * spread);
            _maxLife[idx] = 0.42f + NextFloat() * 0.34f;
            _life[idx] = _maxLife[idx];
            _scale[idx] = 0.70f + NextFloat() * 0.85f;
            _mesh.SetInstanceColor(idx, SprayColor(k));
        }

        _activeCount = Capacity;
        _instance.Visible = true;
    }

    /// <summary>Mostly grass greens in a few shades, with every fourth sliver a clod of dark soil.</summary>
    private static Color SprayColor(int index) => (index % 4) switch
    {
        0 => new Color("#3f7d31"),
        1 => new Color("#4f9139"),
        2 => new Color("#2e6427"),
        _ => new Color("#4a3a27")
    };

    public void Advance(float dt)
    {
        if (_activeCount == 0 || dt <= 0f)
        {
            return;
        }

        int alive = 0;
        for (int i = 0; i < Capacity; i++)
        {
            if (_life[i] <= 0f)
            {
                continue;
            }

            _life[i] -= dt;
            if (_life[i] <= 0f)
            {
                _life[i] = 0f;
                _mesh.SetInstanceTransform(i, new Transform3D(Basis.Identity.Scaled(Vector3.Zero), Vector3.Zero));
                continue;
            }

            alive++;
            _vel[i].Y -= 9.81f * dt;
            _pos[i] += _vel[i] * dt;
            if (_pos[i].Y < 0.012f)
            {
                _pos[i].Y = 0.012f;
                _vel[i].Y = Mathf.Abs(_vel[i].Y) * 0.18f;
                _vel[i].X *= 0.62f;
                _vel[i].Z *= 0.62f;
            }

            float fade = Mathf.Clamp(_life[i] / Mathf.Max(0.01f, _maxLife[i]), 0f, 1f);
            float s = _scale[i] * Mathf.SmoothStep(0f, 0.35f, fade);
            Basis basis = Basis.FromEuler(new Vector3(_life[i] * 8f + i, _life[i] * 6f, i * 0.7f)).Scaled(new Vector3(s, s, s));
            _mesh.SetInstanceTransform(i, new Transform3D(basis, _pos[i]));
        }

        _activeCount = alive;
        if (alive == 0)
        {
            _instance.Visible = false;
        }
    }

    private float NextFloat()
    {
        _rng ^= _rng << 13;
        _rng ^= _rng >> 17;
        _rng ^= _rng << 5;
        return (_rng & 0x00FFFFFFu) / 16777216f;
    }
}
