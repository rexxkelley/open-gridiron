// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using NumericsVector3 = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Scene-owned pre-snap protection reference. It draws the Mike identification ring, the committed Mike label and
/// a compact box-count banner from <see cref="PlayProtectionArt"/>. Only public formation and alignment data is
/// used; the opponent's hidden coverage, rush and man assignments are never read.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the attached node tree and reference-counts its mesh, materials and labels.")]
internal sealed class PlayProtectionPreview
{
    private const float RingHeight = 0.045f;
    private const float BannerHeight = 4.5f;
    private const float MikeLabelHeight = 2.05f;
    private readonly Node3D _root;
    private readonly MeshInstance3D _ring;
    private readonly StandardMaterial3D _ringMaterial;
    private readonly Label3D _banner;
    private readonly Label3D _mikeLabel;
    private PlayOptions? _options;
    private MatchSnapshot? _snapshot;
    private ProtectionRead _read = ProtectionRead.Empty;
    private bool _inspecting;

    public PlayProtectionPreview(Node3D scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        _root = new Node3D { Name = "PlayProtectionPreview", Visible = false };
        scene.AddChild(_root);
        _ringMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color("#ffd36e", 0.92f)
        };
        _ring = new MeshInstance3D
        {
            Name = "ProtectionMikeRing",
            Mesh = new TorusMesh { InnerRadius = 0.62f, OuterRadius = 0.78f, Rings = 24, RingSegments = 8 },
            Scale = new Vector3(1f, 0.22f, 1f),
            MaterialOverride = _ringMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        _root.AddChild(_ring);
        _banner = new Label3D
        {
            Font = UiTheme.Heading,
            Name = "ProtectionBanner",
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            NoDepthTest = true,
            FontSize = 34,
            PixelSize = 0.0165f,
            OutlineSize = 9,
            OutlineModulate = new Color(0.035f, 0.06f, 0.09f, 0.96f),
            Modulate = new Color("#f2f7ff"),
            Visible = false
        };
        _root.AddChild(_banner);
        _mikeLabel = new Label3D
        {
            Font = UiTheme.Heading,
            Name = "ProtectionMikeLabel",
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            NoDepthTest = true,
            FontSize = 30,
            PixelSize = 0.013f,
            OutlineSize = 8,
            OutlineModulate = new Color(0.035f, 0.06f, 0.09f, 0.96f),
            Modulate = new Color("#ffd36e"),
            Visible = false
        };
        _root.AddChild(_mikeLabel);
    }

    public bool Visible => _root.Visible;
    public bool BannerVisible => _banner.Visible;
    public bool MikeLabelVisible => _mikeLabel.Visible;
    public bool MikeRingVisible => _ring.Visible;
    public string BannerText => _banner.Text;
    public string MikeLabelText => _mikeLabel.Text;
    public PlayerId? Mike => _read.Mike;
    public int BoxTotal => _read.BoxTotal;
    public int BoxLeft => _read.BoxLeft;
    public int BoxRight => _read.BoxRight;
    public int BoxMiddle => _read.BoxMiddle;
    public int Protectors => _read.Protectors;
    public int RunBlockers => _read.RunBlockers;
    public int RunBlockersRunSide => _read.RunBlockersRunSide;
    public string RunSide => _read.RunSide;
    public string Front => _read.Front;

    public void SetVisible(bool visible)
    {
        if (_root.Visible != visible)
        {
            _root.Visible = visible;
        }
    }

    public void Rebuild(PlayOptions options, MatchSnapshot? snapshot,
        Func<PlayerId, ActorRosterIdentity?> identity, bool inspecting = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(identity);
        if (!ReferenceEquals(_options, options) || !ReferenceEquals(_snapshot, snapshot) ||
            _inspecting != inspecting)
        {
            _inspecting = inspecting;
            _options = options;
            _snapshot = snapshot;
            _read = PlayProtectionArt.Read(options, snapshot);
            PlayRouteGeometry.Frame frame = PlayRouteGeometry.For(options);
            NumericsVector3 banner = frame.ToWorld(new NumericsVector3(12f, 0f, 0f));
            _banner.Position = PracticeField.Point(banner) + Vector3.Up * BannerHeight;
            _banner.Text = _read.Banner;
            _banner.Visible = inspecting; // GF-10: BOX/MIKE text is inspect-only; the Mike ring stays as the icon.

            if (_read.Mike is { } mike)
            {
                Vector3 position = PracticeField.Point(_read.MikePositionMeters);
                _ring.Position = position + Vector3.Up * RingHeight;
                _ring.Visible = true;
                _mikeLabel.Position = position + Vector3.Up * MikeLabelHeight;
                _mikeLabel.Visible = inspecting;
            }
            else
            {
                _ring.Visible = false;
                _mikeLabel.Visible = false;
                _mikeLabel.Text = string.Empty;
            }
        }

        if (_inspecting && _read.Mike is { } reference)
        {
            ActorRosterIdentity? roster = identity(reference);
            string identityText = roster is null
                ? FormattableString.Invariant($"P{reference.Value} · {_read.RoleLabel}")
                : roster.FormatOverheadText(isControlled: false, isBallCarrier: false);
            string label = FormattableString.Invariant($"MIKE\n{identityText}");
            if (_mikeLabel.Text != label)
            {
                _mikeLabel.Text = label;
            }
        }
    }
}
