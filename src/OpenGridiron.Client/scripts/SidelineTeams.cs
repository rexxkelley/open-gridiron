// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// Both teams' reserves standing in their team areas behind the sidelines, with benches. The shared athlete
/// mesh is posed once from its Idle clip, baked to a static mesh per team and drawn instanced, so the
/// sideline costs no skeletons or animation. Purely visual, with its own fixed local seed.
/// </summary>
internal sealed partial class SidelineTeams : Node3D
{
    private const string PlayerPath = "res://assets/m1/player.glb";
    private const int PlayersPerTeam = 30;
    private const float TeamAreaHalfLength = 16.5f;

    private readonly Color _home;
    private readonly Color _away;
    private readonly float _sideline;

    public SidelineTeams(Color home, Color away, float sidelineMeters)
    {
        Name = "SidelineTeams";
        _home = home;
        _away = away;
        _sideline = sidelineMeters;
    }

    public override void _Ready()
    {
        // Headless runs (checks, servers) have no skinning to bake from and nothing to show.
        if (DisplayServer.GetName() == "headless" ||
            !ResourceLoader.Exists(PlayerPath) || GD.Load<PackedScene>(PlayerPath) is not { } scene)
        {
            return;
        }

        var rng = new Random(4_417);
        foreach ((Color color, float side) in new[] { (_home, 1f), (_away, -1f) })
        {
            List<(ArrayMesh Mesh, Transform3D Offset)>[] poses = [Bake(scene, color, 0.15f), Bake(scene, color, 0.62f)];
            var placements = new List<Transform3D>[poses.Length];
            for (int i = 0; i < poses.Length; i++)
            {
                placements[i] = [];
            }

            for (int i = 0; i < PlayersPerTeam; i++)
            {
                // Loose groups along the team area, mostly watching play.
                float x = ((float)rng.NextDouble() * 2f - 1f) * TeamAreaHalfLength;
                // Behind the white border and the coaching box.
                float depth = 4.4f + (float)rng.NextDouble() * 3.8f;
                float yaw = (side > 0 ? Mathf.Pi : 0f) + ((float)rng.NextDouble() - 0.5f) * 1.6f;
                float height = 0.96f + (float)rng.NextDouble() * 0.08f;
                var basis = new Basis(Vector3.Up, yaw).Scaled(new Vector3(height, height, height));
                placements[rng.Next(poses.Length)].Add(new Transform3D(basis, new Vector3(x, 0, side * (_sideline + depth))));
            }

            for (int p = 0; p < poses.Length; p++)
            {
                foreach ((ArrayMesh mesh, Transform3D offset) in poses[p])
                {
                    var multimesh = new MultiMesh
                    {
                        TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                        Mesh = mesh,
                        InstanceCount = placements[p].Count
                    };
                    for (int i = 0; i < placements[p].Count; i++)
                    {
                        multimesh.SetInstanceTransform(i, placements[p][i] * offset);
                    }

                    // Real-time shadows for sixty idle reserves cost more than they show; a soft contact shadow
                    // under each one grounds them instead.
                    AddChild(new MultiMeshInstance3D
                    {
                        Multimesh = multimesh,
                        CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
                    });
                }
            }

            AddContactShadows(placements.SelectMany(list => list));
            AddBenches(color, side);
        }
    }

    private void AddContactShadows(IEnumerable<Transform3D> players)
    {
        var shader = new Shader
        {
            Code = """
                shader_type spatial;
                render_mode unshaded, blend_mul, depth_draw_never, cull_disabled, shadows_disabled;
                void fragment() {
                    float r = length(UV - 0.5) * 2.0;
                    ALBEDO = mix(vec3(0.42), vec3(1.0), smoothstep(0.15, 1.0, r));
                }
                """
        };
        Transform3D[] spots = [.. players];
        var multimesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = new PlaneMesh { Size = new Vector2(1.1f, 1.1f), Material = new ShaderMaterial { Shader = shader } },
            InstanceCount = spots.Length
        };
        for (int i = 0; i < spots.Length; i++)
        {
            multimesh.SetInstanceTransform(i, new Transform3D(Basis.Identity, spots[i].Origin + Vector3.Up * 0.02f));
        }

        AddChild(new MultiMeshInstance3D
        {
            Name = "ContactShadows",
            Multimesh = multimesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
    }

    private void AddBenches(Color team, float side)
    {
        var seat = new StandardMaterial3D { AlbedoColor = team.Darkened(0.25f), Roughness = 0.5f };
        var frame = new StandardMaterial3D { AlbedoColor = new Color("#2b2f35"), Metallic = 0.6f, Roughness = 0.4f };
        for (int i = -2; i <= 2; i++)
        {
            var bench = new Node3D { Position = new Vector3(i * 6.4f, 0, side * (_sideline + 9.6f)) };
            bench.AddChild(new MeshInstance3D
            {
                Position = new Vector3(0, 0.45f, 0),
                Mesh = new BoxMesh { Size = new Vector3(5.6f, 0.08f, 0.45f), Material = seat }
            });
            bench.AddChild(new MeshInstance3D
            {
                Position = new Vector3(0, 0.75f, side * 0.24f),
                Mesh = new BoxMesh { Size = new Vector3(5.6f, 0.5f, 0.06f), Material = seat }
            });
            bench.AddChild(new MeshInstance3D
            {
                Position = new Vector3(0, 0.22f, 0),
                Mesh = new BoxMesh { Size = new Vector3(5.4f, 0.44f, 0.36f), Material = frame }
            });
            AddChild(bench);
        }
    }

    /// <summary>Poses a team-tinted athlete at a normalized Idle time and bakes each skinned mesh to a static one.</summary>
    private List<(ArrayMesh, Transform3D)> Bake(PackedScene scene, Color team, float phase)
    {
        var baked = new List<(ArrayMesh, Transform3D)>();
        if (scene.Instantiate() is not Node3D model)
        {
            return baked;
        }

        AddChild(model);
        foreach (Node child in model.FindChildren("*", "MeshInstance3D", owned: false))
        {
            var mesh = (MeshInstance3D)child;
            for (int index = 0; index < mesh.GetSurfaceOverrideMaterialCount(); index++)
            {
                if (mesh.GetActiveMaterial(index) is StandardMaterial3D material &&
                    material.ResourceName is "Jersey" or "Helmet")
                {
                    var tinted = (StandardMaterial3D)material.Duplicate();
                    tinted.AlbedoColor = material.ResourceName == "Helmet" ? team.Darkened(0.36f) : team;
                    mesh.SetSurfaceOverrideMaterial(index, tinted);
                }
            }
        }

        StadiumPresentation.PolishPlayer(model);
        if (model.FindChildren("*", "AnimationPlayer", owned: false).FirstOrDefault() is AnimationPlayer player &&
            player.GetAnimationList().FirstOrDefault(name => name.EndsWith("Idle", StringComparison.Ordinal)) is { } idle)
        {
            player.Play(idle);
            player.Seek(player.GetAnimation(idle).Length * phase, update: true);
        }

        foreach (Node child in model.FindChildren("*", "MeshInstance3D", owned: false))
        {
            var mesh = (MeshInstance3D)child;
            if (mesh.Mesh is null || mesh.GetSkinReference() is null ||
                mesh.BakeMeshFromCurrentSkeletonPose() is not { } pose)
            {
                continue;
            }

            for (int index = 0; index < pose.GetSurfaceCount() && index < mesh.GetSurfaceOverrideMaterialCount(); index++)
            {
                pose.SurfaceSetMaterial(index, mesh.GetActiveMaterial(index));
            }

            // Reserves are seen from 20 to 60 m away: generate distance LODs so they cost little there.
            ImporterMesh lods = ImporterMesh.FromMesh(pose);
            lods.GenerateLods(25f, 60f, []);
            if (lods.GetMesh() is { } reduced)
            {
                pose = reduced;
            }

            Transform3D offset = Transform3D.Identity;
            for (Node? node = mesh; node is Node3D n && node != model; node = node.GetParent())
            {
                offset = n.Transform * offset;
            }

            baked.Add((pose, model.Transform * offset));
        }

        RemoveChild(model);
        model.QueueFree();
        return baked;
    }
}
