// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// Team emblems on the field and on helmets, from the project's own team logos (<c>m6.team-logos</c>). Players
/// know only their uniform color, so the exhibition registers each team's emblem against its primary color
/// and actors look it up when their rig is built. Presentation only.
/// </summary>
internal static partial class StadiumPresentation
{
    private static readonly Dictionary<string, Texture2D> HelmetLogos = new(StringComparer.Ordinal);
    private static Shader? _paintedLogoShader;

    // Emblem center relative to the helmet shell's bounds center: on the side, just behind the ear hole.
    private const float EmblemRaise = -0.024f;
    private const float EmblemForward = -0.034f;

    /// <summary>Loads a team emblem as a mipmapped texture at <paramref name="scale"/> × 256 px, or null.</summary>
    public static ImageTexture? TeamLogo(TeamDefinition team, float scale)
    {
        if (ExhibitionMenuUi.LoadTeamLogoImage(team, scale) is not { } image)
        {
            return null;
        }

        image.GenerateMipmaps();
        return ImageTexture.CreateFromImage(image);
    }

    /// <summary>Registers the helmet emblem for players wearing <paramref name="uniform"/>; replaces any earlier one.</summary>
    public static void RegisterHelmetLogo(Color uniform, Texture2D? logo)
    {
        string key = uniform.ToHtml(false);
        if (logo is null)
        {
            HelmetLogos.Remove(key);
        }
        else
        {
            HelmetLogos[key] = logo;
        }
    }

    /// <summary>
    /// Adds emblem decals to both sides of the helmet, following the head bone. The decal boxes are sized from
    /// the model's own Helmet surface so they wrap the shell and stop short of the head inside it.
    /// </summary>
    public static void AttachHelmetLogos(Node3D model, Color uniform)
    {
        if (!HelmetLogos.TryGetValue(uniform.ToHtml(false), out Texture2D? logo) ||
            model.FindChildren("*", "Skeleton3D", owned: false).OfType<Skeleton3D>().FirstOrDefault() is not { } skeleton)
        {
            return;
        }

        int head = skeleton.FindBone("Head");
        if (head < 0 || !TryHelmetSides(model, out Vector3 center, out float left, out float right))
        {
            return;
        }

        Transform3D skeletonToModel = Transform3D.Identity;
        for (Node? node = skeleton; node is Node3D n && node != model; node = node.GetParent())
        {
            skeletonToModel = n.Transform * skeletonToModel;
        }

        Transform3D headInModel = skeletonToModel * skeleton.GetBoneGlobalRest(head);
        var attachment = new BoneAttachment3D { Name = "HelmetLogos", BoneName = skeleton.GetBoneName(head) };
        skeleton.AddChild(attachment);
        foreach (int side in new[] { 1, -1 })
        {
            // Decals project along their local -Y: point it into the shell. Texture top (-Z) faces up, and the
            // emblem's front faces the facemask on both sides.
            var basis = new Basis(new Vector3(0, 0, -side), new Vector3(side, 0, 0), new Vector3(0, -1, 0));
            var position = new Vector3(side > 0 ? left : right, center.Y + EmblemRaise, center.Z + EmblemForward);
            var inModel = new Transform3D(basis, position);
            attachment.AddChild(new Decal
            {
                Name = side > 0 ? "LogoLeft" : "LogoRight",
                Transform = headInModel.AffineInverse() * inModel,
                Size = new Vector3(0.098f, 0.07f, 0.098f),
                TextureAlbedo = logo,
                AlbedoMix = 1f,
                NormalFade = 0.35f,
                UpperFade = 0.15f,
                LowerFade = 0.15f,
                DistanceFadeEnabled = true,
                DistanceFadeBegin = 45f,
                DistanceFadeLength = 15f
            });
        }
    }

    /// <summary>Helmet shell center and the outer X of its left and right sides at emblem height, in model space.</summary>
    private static bool TryHelmetSides(Node3D model, out Vector3 center, out float left, out float right)
    {
        center = Vector3.Zero;
        left = float.MinValue;
        right = float.MaxValue;
        var points = new List<Vector3>();
        foreach (Node child in model.FindChildren("*", "MeshInstance3D", owned: false))
        {
            var mesh = (MeshInstance3D)child;
            if (mesh.Mesh is null)
            {
                continue;
            }

            Transform3D toModel = Transform3D.Identity;
            for (Node? node = mesh; node is Node3D n && node != model; node = node.GetParent())
            {
                toModel = n.Transform * toModel;
            }

            for (int surface = 0; surface < mesh.Mesh.GetSurfaceCount(); surface++)
            {
                if (mesh.GetActiveMaterial(surface) is not { ResourceName: "Helmet" })
                {
                    continue;
                }

                foreach (Vector3 vertex in (Vector3[])mesh.Mesh.SurfaceGetArrays(surface)[(int)Mesh.ArrayType.Vertex])
                {
                    points.Add(toModel * vertex);
                }
            }
        }

        if (points.Count == 0)
        {
            return false;
        }

        var bounds = new Aabb(points[0], Vector3.Zero);
        foreach (Vector3 point in points)
        {
            bounds = bounds.Expand(point);
        }

        center = bounds.GetCenter();
        Vector3 c = center;
        foreach (Vector3 point in points.Where(p => MathF.Abs(p.Y - c.Y - EmblemRaise) < 0.03f &&
                     MathF.Abs(p.Z - c.Z - EmblemForward) < 0.03f))
        {
            left = MathF.Max(left, point.X);
            right = MathF.Min(right, point.X);
        }

        return left > right;
    }

    /// <summary>A team emblem painted on the turf: grass grain and paint wear show through it.</summary>
    public static ShaderMaterial PaintedLogo(Texture2D logo)
    {
        _paintedLogoShader ??= new Shader { Code = PaintedLogoShaderCode.Replace("GRASS_NOISE", GrassNoise) };
        var material = new ShaderMaterial { Shader = _paintedLogoShader };
        material.SetShaderParameter("logo", logo);
        material.SetShaderParameter("logo_size", new Vector2(logo.GetWidth(), logo.GetHeight()));
        return material;
    }

    private const string PaintedLogoShaderCode = """
        shader_type spatial;
        render_mode diffuse_burley, specular_schlick_ggx;

        uniform sampler2D logo : source_color, filter_linear_mipmap_anisotropic, repeat_disable;
        uniform vec2 logo_size = vec2(512.0);
        varying vec3 world_pos;

        GRASS_NOISE

        void vertex() { world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz; }

        void fragment() {
            vec4 art = texture(logo, UV);
            vec2 p = world_pos.xz;
            float footprint = sqrt(length(dFdx(p)) * length(dFdy(p)));
            float blades = octave(p * vec2(1.0, 0.6), 31.0, footprint);
            float grain = octave(p, 14.0, footprint);
            float scuff = smoothstep(0.62, 0.9, noise(p * 4.1) * 0.5 + noise(p * 13.0) * 0.5);
            // Paint soaks into turf instead of sitting on it like a decal: the art is held to field-paint
            // brightness, slightly muted, shaded by the blades as deeply as the grass, and worn where it is
            // scuffed, so the emblem belongs to the field rather than glowing above it.
            float lum = dot(art.rgb, vec3(0.299, 0.587, 0.114));
            vec3 paint = mix(vec3(lum), art.rgb, 0.86) * 0.8;
            vec3 col = paint * (0.7 + 0.3 * blades) * (0.9 + 0.1 * grain);
            col = mix(col, vec3(0.2, 0.34, 0.15), scuff * 0.22);
            ALBEDO = col;
            ALPHA = art.a;
            ALPHA_SCISSOR_THRESHOLD = 0.5;
            ALPHA_ANTIALIASING_EDGE = 0.4;
            ALPHA_TEXTURE_COORDINATE = UV * logo_size;
            ROUGHNESS = 0.86;
            SPECULAR = 0.25;
            vec2 g = ground_gradient(blades * 0.012, p);
            NORMAL_MAP = normalize(vec3(0.5 - g.x * 0.5, 0.5 - g.y * 0.5, 1.0));
            NORMAL_MAP_DEPTH = 0.5;
        }
        """;
}
