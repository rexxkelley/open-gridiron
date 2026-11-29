// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using FieldPoint = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Pre-snap presentation of the authoritative defensive strength call (#20). It only reads
/// <see cref="ExhibitionSnapshot.DefensiveStrength"/>; the flip request is a typed exhibition command the authority
/// validates. A ground marker and billboard sit just across the line on the strong side.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the attached node tree and reference-counts its mesh and materials.")]
internal sealed class DefensiveStrengthCue
{
    private const float LateralOffsetMeters = 9.0f;
    private const float DepthOffsetMeters = 2.5f;
    private static readonly Color StrongColor = new("#f2a33a");
    private static readonly Color FlippedColor = new("#c58cff");

    private readonly Node3D _root;
    private readonly MeshInstance3D _marker;
    private readonly StandardMaterial3D _markerMaterial;
    private readonly Label3D _label;

    public DefensiveStrengthCue(Node3D parent)
    {
        ArgumentNullException.ThrowIfNull(parent);
        _root = new Node3D { Name = "DefensiveStrengthCue", Visible = false };
        parent.AddChild(_root);

        _markerMaterial = PracticeField.Material(new Color(StrongColor, 0.55f));
        _markerMaterial.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
        _marker = new MeshInstance3D
        {
            Name = "StrengthMarker",
            Position = new Vector3(0f, 0.03f, 0f),
            Mesh = new CylinderMesh
            {
                TopRadius = 1.1f,
                BottomRadius = 1.1f,
                Height = 0.01f,
                RadialSegments = 32,
                Material = _markerMaterial
            }
        };
        _root.AddChild(_marker);

        _label = new Label3D
        {
            Font = UiTheme.Heading,
            Name = "StrengthLabel",
            Position = new Vector3(0f, 2.4f, 0f),
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            FontSize = 44,
            OutlineSize = 10,
            PixelSize = 0.01f,
            Modulate = StrongColor,
            OutlineModulate = new Color(0.04f, 0.07f, 0.1f, 0.9f),
            NoDepthTest = true
        };
        _root.AddChild(_label);
    }

    /// <summary>Flip request key: Y on keyboard, left-stick click on a pad.</summary>
    public static bool IsFlipInput(InputEvent input) =>
        input.IsPressed() && !input.IsEcho() && input switch
        {
            InputEventKey { PhysicalKeycode: Key.Y } => true,
            InputEventJoypadButton { ButtonIndex: JoyButton.LeftStick } => true,
            _ => false
        };

    /// <summary>The call a flip request submits: toggles between Auto and Flip.</summary>
    public static DefensiveStrengthCall NextCall(DefensiveStrengthState state) =>
        state.Call == DefensiveStrengthCall.Auto ? DefensiveStrengthCall.Flip : DefensiveStrengthCall.Auto;

    public static string ReasonText(StrengthReason reason) => reason switch
    {
        StrengthReason.ReceiverCount => "RECEIVERS",
        StrengthReason.TightEnd => "TIGHT END",
        StrengthReason.OffsetFullback => "FULLBACK",
        _ => "BALANCED"
    };

    public static string Text(DefensiveStrengthState state, bool humanDefense)
    {
        // Announce when the automatic read moved the defense off its authored side, not only the side itself.
        string head = state.Call == DefensiveStrengthCall.Flip ? "STRONG · FLIPPED"
            : state.Mirrored ? "STRONG · SHIFTED" : "STRONG";
        string reason = state.Call == DefensiveStrengthCall.Flip
            ? $"read {ReasonText(state.Reason).ToLowerInvariant()}, set away"
            : ReasonText(state.Reason).ToLowerInvariant();
        string hint = humanDefense ? "\n[Y] flip" : string.Empty;
        return $"{head}\n{reason}{hint}";
    }

    public void Sync(ExhibitionSnapshot snap, bool humanDefense)
    {
        if (!humanDefense || snap.Phase != ExhibitionPhase.PreSnap || snap.DefensiveStrength is not { Eligible: true } state ||
            snap.DownDistance.IsKickoff)
        {
            _root.Visible = false;
            return;
        }

        int attack = snap.DownDistance.AttackSign;
        float los = ExhibitionHuddleTransition.LineX(snap.DownDistance);
        float playY = DefensiveStrength.LateralSign(state.Applied) * LateralOffsetMeters;
        var world = new FieldPoint(los + attack * DepthOffsetMeters, attack * playY, 0f);
        FieldPoint godot = FieldCoordinates.ToGodot(world);
        _root.Position = new Vector3(godot.X, godot.Y, godot.Z);

        Color color = state.Call == DefensiveStrengthCall.Flip ? FlippedColor : StrongColor;
        _markerMaterial.AlbedoColor = new Color(color, 0.55f);
        _label.Modulate = color;
        _label.Text = Text(state, humanDefense);
        _root.Visible = true;
    }
}
