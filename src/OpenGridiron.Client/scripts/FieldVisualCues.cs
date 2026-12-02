// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Teams;
using FieldPoint = System.Numerics.Vector3;

namespace OpenGridiron.Client;

internal enum KickoffZoneStatus
{
    InLandingZone,
    ShortOfZone,
    EndZone,
    OutOfBounds
}

internal readonly record struct KickoffLandingZoneBounds(
    float MinXMeters,
    float MaxXMeters,
    float CenterXMeters,
    float LengthMeters,
    float WidthMeters,
    float GoalLineXMeters,
    float ZoneEdgeXMeters,
    int KickingDirection);

internal enum PlayClockVisualState
{
    Inactive,
    StoppedHolding,
    ActiveNormal,
    ActiveWarning,
    ActiveUrgent
}

internal readonly record struct PlayClockCue(string Text, PlayClockVisualState State, int Seconds);

internal readonly record struct ScrimmageMarkerLayout(
    bool ShowLos,
    bool ShowLtg,
    float LosWorldX,
    float LtgWorldX,
    int AttackSign,
    string DownBoxText);

internal sealed record ActorRosterIdentity(
    PlayerId SlotPlayerId,
    RosterPlayerDefinition RosterPlayer,
    string RoleLabel,
    float Stamina,
    bool IsSpecialist = false,
    float Wear = 0f,
    DepthChartSubstitution? Substitution = null,
    PlayerConditionBand ConditionBand = PlayerConditionBand.Fresh)
{
    public string ShortName => FormatShortName(RosterPlayer.Name);

    /// <summary>Live and pre-snap on-field label: last name only. Numbers, stars and stamina live in the player card.</summary>
    public string LastName => FormatLastName(RosterPlayer.Name);

    public string FormatOverheadText(bool isControlled, bool isBallCarrier, bool includeStamina = false)
    {
        string prefix = string.Concat(
            isControlled ? "▶ " : string.Empty,
            isBallCarrier ? "★ " : string.Empty);
        string core = string.Create(CultureInfo.InvariantCulture,
            $"{prefix}#{RosterPlayer.JerseyNumber} {ShortName} · {RoleLabel}");
        if (!includeStamina && Stamina >= 0.995f && Substitution is null)
        {
            return core;
        }

        int pct = Math.Clamp((int)MathF.Round(Stamina * 100f), 0, 100);
        string subSuffix = Substitution is not null ? " · SUB" : string.Empty;
        return string.Create(CultureInfo.InvariantCulture, $"{core} [{pct}%]{subSuffix}");
    }

    public string FormatHudBadge(bool isControlled, bool isBallCarrier)
    {
        string tag = (isControlled, isBallCarrier) switch
        {
            (true, true) => "▶ ★",
            (true, false) => "▶",
            (false, true) => "★ BALL",
            _ => string.Empty
        };
        int pct = Math.Clamp((int)MathF.Round(Stamina * 100f), 0, 100);
        return string.IsNullOrEmpty(tag)
            ? string.Create(CultureInfo.InvariantCulture, $"#{RosterPlayer.JerseyNumber} {RosterPlayer.Name} ({RoleLabel}) · {pct}%")
            : string.Create(CultureInfo.InvariantCulture, $"{tag} #{RosterPlayer.JerseyNumber} {RosterPlayer.Name} ({RoleLabel}) · {pct}%");
    }

    public string FormatConditionDetail()
    {
        int wearPct = Math.Clamp((int)MathF.Round(Wear * 100f), 0, 100);
        string bandText = ConditionBand switch
        {
            PlayerConditionBand.Unavailable => "OUT",
            PlayerConditionBand.Exhausted => "EXHAUSTED",
            PlayerConditionBand.Fatigued => "FATIGUED",
            PlayerConditionBand.Winded => "WINDED",
            PlayerConditionBand.Active => "ACTIVE",
            _ => "FRESH"
        };
        if (Substitution is { } sub)
        {
            string reason = sub.Reason switch
            {
                DepthChartSubstitutionReason.InjuryUnavailable => "Injury",
                DepthChartSubstitutionReason.CumulativeWear => "Wear",
                DepthChartSubstitutionReason.FatigueRotation => "Fatigue",
                _ => "Depth"
            };
            return string.Create(CultureInfo.InvariantCulture,
                $"{bandText} · {wearPct}% wear · SUB for #{sub.Starter.JerseyNumber} ({reason})");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bandText} · {wearPct}% wear");
    }

    public static string FormatLastName(string fullName)
    {
        string[] parts = (fullName ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? "Player" : parts[^1];
    }

    public static string FormatShortName(string fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName))
        {
            return "Player";
        }

        string[] parts = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? $"{parts[0][0]}. {parts[^1]}" : parts[0];
    }
}

/// <summary>
/// Pure geometry, formatting, and deduplication helpers for kickoff landing zones,
/// LOS/LTG markers, play clock states, and roster identities. Strictly advisory/read-only.
/// </summary>
internal static class KickoffCueMath
{
    private const float Yard = (float)FootballUnits.MetersPerYard;

    public static KickoffLandingZoneBounds ComputeLandingZone(
        RulesetDefinition ruleset,
        int kickingDirection,
        double fieldWidthMeters = 0)
    {
        ArgumentNullException.ThrowIfNull(ruleset);
        int dir = kickingDirection < 0 ? -1 : 1;
        int receivingDir = -dir;
        float width = fieldWidthMeters > 0 ? (float)fieldWidthMeters : (float)FieldDimensions.Reference.WidthMeters;
        float goalLineX = (ruleset.KickoffLandingZoneStartYards - 50f) * Yard * receivingDir;
        float zoneEdgeX = (ruleset.KickoffLandingZoneEndYards - 50f) * Yard * receivingDir;
        float minX = MathF.Min(goalLineX, zoneEdgeX);
        float maxX = MathF.Max(goalLineX, zoneEdgeX);
        return new KickoffLandingZoneBounds(
            minX, maxX, (minX + maxX) * 0.5f, MathF.Abs(maxX - minX), width, goalLineX, zoneEdgeX, dir);
    }

    public static KickoffZoneStatus ClassifyPoint(FieldPoint pointMeters, in KickoffLandingZoneBounds zone)
    {
        if (!float.IsFinite(pointMeters.X) || !float.IsFinite(pointMeters.Y))
        {
            return KickoffZoneStatus.OutOfBounds;
        }

        float sideline = (float)FieldDimensions.Reference.SidelineYMeters;
        if (MathF.Abs(pointMeters.Y) >= sideline)
        {
            return KickoffZoneStatus.OutOfBounds;
        }

        if ((pointMeters.X - zone.GoalLineXMeters) * zone.KickingDirection >= 0f)
        {
            return KickoffZoneStatus.EndZone;
        }

        if ((pointMeters.X - zone.ZoneEdgeXMeters) * zone.KickingDirection < 0f)
        {
            return KickoffZoneStatus.ShortOfZone;
        }

        return KickoffZoneStatus.InLandingZone;
    }
}

internal sealed class KickoffGroundContactDeduplicator
{
    public long? LastGroundContactTick { get; private set; }

    public bool TryConsume(
        (SimulationTick Tick, FieldPoint PositionMeters)? contact,
        out FieldPoint positionMeters)
    {
        if (contact is not { } value)
        {
            positionMeters = default;
            return false;
        }

        positionMeters = value.PositionMeters;
        if (LastGroundContactTick == value.Tick.Value)
        {
            return false;
        }

        LastGroundContactTick = value.Tick.Value;
        return true;
    }

    public void Reset() => LastGroundContactTick = null;
}

internal static class SituationDisplayFormatter
{
    public static string FormatDownDistance(ExhibitionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return FormatDownDistance(snapshot.DownDistance);
    }

    public static string FormatDownDistance(DownDistanceState d)
    {
        if (d.IsKickoff)
        {
            return "KICKOFF";
        }

        if (d.IsTryAttempt)
        {
            return "PAT / TRY";
        }

        string ordinal = d.Down switch
        {
            1 => "1ST",
            2 => "2ND",
            3 => "3RD",
            _ => "4TH"
        };
        string dist = d.IsGoalToGo ? "GOAL"
            : d.YardsToGain is > 0f and < 1f ? "INCHES"
            : MathF.Max(1f, MathF.Round(d.YardsToGain)).ToString("0", CultureInfo.InvariantCulture);
        int los = Math.Clamp((int)MathF.Round(d.LineOfScrimmageYardsFromOwnGoal), 1, 99);
        string spot = los == 50 ? "50"
            : los < 50 ? string.Create(CultureInfo.InvariantCulture, $"OWN {los}")
            : string.Create(CultureInfo.InvariantCulture, $"OPP {100 - los}");
        return $"{ordinal} & {dist} · {spot}";
    }

    /// <summary>GF-11: the on-field plate shows the scorebug's down and distance without the spot (e.g. "3RD &amp; 7").</summary>
    public static string FormatPlateDownDistance(DownDistanceState d)
    {
        string full = FormatDownDistance(d);
        int split = full.IndexOf(" · ", StringComparison.Ordinal);
        return split < 0 ? full : full[..split];
    }

    public static string FormatPlateClock(PlayClockState clock, ExhibitionPhase phase, out PlayClockVisualState state)
    {
        PlayClockCue cue = FormatPlayClock(clock, phase);
        state = cue.State;
        return cue.State == PlayClockVisualState.Inactive
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $":{cue.Seconds:00}");
    }

    public static string FormatShortDownBox(DownDistanceState d)
    {
        if (d.IsKickoff)
        {
            return string.Empty;
        }

        if (d.IsTryAttempt)
        {
            return "TRY";
        }

        string dist = d.IsGoalToGo ? "GL"
            : d.YardsToGain is > 0f and < 1f ? "IN"
            : MathF.Max(1f, MathF.Round(d.YardsToGain)).ToString("0", CultureInfo.InvariantCulture);
        return string.Create(CultureInfo.InvariantCulture, $"{d.Down} & {dist}");
    }

    public static PlayClockCue FormatPlayClock(PlayClockState clock, ExhibitionPhase phase)
    {
        int secs = Math.Max(0, (clock.RemainingTicks + ExhibitionMatch.TickRateHz - 1) / ExhibitionMatch.TickRateHz);
        if (clock.Running && phase is not (ExhibitionPhase.Halftime or ExhibitionPhase.Final))
        {
            PlayClockVisualState state = secs <= 5 ? PlayClockVisualState.ActiveUrgent
                : secs <= 10 ? PlayClockVisualState.ActiveWarning
                : PlayClockVisualState.ActiveNormal;
            string text = secs <= 5
                ? string.Create(CultureInfo.InvariantCulture, $"! :{secs:00}")
                : string.Create(CultureInfo.InvariantCulture, $"▶ :{secs:00}");
            return new PlayClockCue(text, state, secs);
        }

        if (secs > 0)
        {
            return new PlayClockCue(
                string.Create(CultureInfo.InvariantCulture, $"⏸ :{secs:00}"),
                PlayClockVisualState.StoppedHolding,
                secs);
        }

        return new PlayClockCue("--", PlayClockVisualState.Inactive, 0);
    }
}

/// <summary>
/// Advisory 3D Line of Scrimmage (solid + attack chevrons + sideline down box) and
/// Line to Gain (dashed + tall diamond chain pylons) driven strictly from committed snapshots.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns attached nodes through the scene tree.")]
internal sealed class FieldScrimmageMarkers
{
    private const float Yard = (float)FootballUnits.MetersPerYard;
    private const int LtgDashCountValue = 14;
    private static readonly Color LosBlue = new("#3da5ff");
    private static readonly Color LtgGold = new("#ffd34d");
    private static readonly Color DownBoxBg = new("#0f1e2c");

    private readonly Node3D _root;
    private readonly Node3D _losRoot;
    private readonly Node3D _losChevrons;
    private readonly Node3D _downBoxRoot;
    private readonly Label3D _downBoxLabel;
    private readonly Node3D _ltgRoot;
    private readonly DownDistancePlate _plate;
    private readonly ChainCrew _crew;
    private readonly double _fieldWidth;
    private readonly double _sidelineY;
    private readonly double _goalLineX;
    private ScrimmageMarkerLayout _layout;

    public FieldScrimmageMarkers(Node3D parent, FieldDimensions? dimensions = null)
    {
        ArgumentNullException.ThrowIfNull(parent);
        FieldDimensions field = dimensions ?? FieldDimensions.Reference;
        _fieldWidth = field.WidthMeters;
        _sidelineY = field.SidelineYMeters;
        _goalLineX = field.GoalLineXMeters;

        _root = new Node3D { Name = "ScrimmageMarkers" };
        parent.AddChild(_root);

        // 1. Line of Scrimmage: solid stripe + directional attack chevrons + sideline wedge + down box.
        _losRoot = new Node3D { Name = "LineOfScrimmage", Visible = false };
        _root.AddChild(_losRoot);

        StandardMaterial3D losMat = PracticeField.Material(new Color(LosBlue, 0.90f));
        losMat.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
        _losRoot.AddChild(new MeshInstance3D
        {
            Name = "LosSolidStripe",
            Position = new Vector3(0f, 0.022f, 0f),
            Mesh = new PlaneMesh { Size = new Vector2(0.16f, (float)_fieldWidth), Material = losMat },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });

        _losChevrons = new Node3D { Name = "LosChevrons" };
        _losRoot.AddChild(_losChevrons);
        Mesh chevronMesh = BuildForwardArrowMesh();
        for (int i = -2; i <= 2; i++)
        {
            _losChevrons.AddChild(new MeshInstance3D
            {
                Name = $"LosChevron{i + 2}",
                Position = new Vector3(0.24f, 0.023f, i * 8.0f),
                Mesh = chevronMesh,
                MaterialOverride = losMat,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
        }

        StandardMaterial3D losMarkerMat = PracticeField.Material(new Color("#1d68b8"));
        foreach (int side in new[] { -1, 1 })
        {
            _losRoot.AddChild(new MeshInstance3D
            {
                Name = side > 0 ? "LosSidelineNear" : "LosSidelineFar",
                Position = new Vector3(0f, 0.08f, side * ((float)_sidelineY + 0.72f)),
                Mesh = new BoxMesh { Size = new Vector3(0.46f, 0.16f, 0.46f), Material = losMarkerMat },
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
        }

        _downBoxRoot = new Node3D
        {
            Name = "SidelineDownBox",
            Position = new Vector3(0f, 0f, (float)_sidelineY + 1.55f)
        };
        _losRoot.AddChild(_downBoxRoot);
        _downBoxRoot.AddChild(new MeshInstance3D
        {
            Name = "DownBoxPole",
            Position = new Vector3(0f, 0.65f, 0f),
            Mesh = new CylinderMesh
            {
                TopRadius = 0.035f,
                BottomRadius = 0.045f,
                Height = 1.30f,
                RadialSegments = 10,
                Material = PracticeField.Material(new Color("#dce9f2"))
            },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        _downBoxRoot.AddChild(new MeshInstance3D
        {
            Name = "DownBoxPlacard",
            Position = new Vector3(0f, 1.35f, 0f),
            Mesh = new BoxMesh { Size = new Vector3(0.95f, 0.48f, 0.12f), Material = PracticeField.Material(DownBoxBg) },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        _downBoxLabel = new Label3D
        {
            Font = UiTheme.Heading,
            Name = "DownBoxLabel",
            Text = "1 & 10",
            Position = new Vector3(0f, 1.35f, 0f),
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            PixelSize = 0.011f,
            FontSize = 34,
            OutlineSize = 8,
            Modulate = new Color("#e8f4ff")
        };
        _downBoxRoot.AddChild(_downBoxLabel);

        // 2. Line to Gain: dashed yellow stripe + tall diamond chain target pylons.
        _ltgRoot = new Node3D { Name = "LineToGain", Visible = false };
        _root.AddChild(_ltgRoot);

        StandardMaterial3D ltgMat = PracticeField.Material(new Color(LtgGold, 0.92f));
        ltgMat.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
        float pitch = (float)_fieldWidth / LtgDashCountValue;
        float dashWidth = pitch * 0.62f;
        var ltgMultiMesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = new PlaneMesh { Size = new Vector2(0.20f, dashWidth), Material = ltgMat },
            InstanceCount = LtgDashCountValue
        };
        float startZ = -(float)_fieldWidth * 0.5f + pitch * 0.5f;
        for (int i = 0; i < LtgDashCountValue; i++)
        {
            ltgMultiMesh.SetInstanceTransform(i, new Transform3D(Basis.Identity, new Vector3(0f, 0.025f, startZ + i * pitch)));
        }

        _ltgRoot.AddChild(new MultiMeshInstance3D
        {
            Name = "LtgDashedStripe",
            Multimesh = ltgMultiMesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });

        StandardMaterial3D chainMat = PracticeField.Material(new Color("#ff8a1f"));
        foreach (int side in new[] { -1, 1 })
        {
            float z = side * ((float)_sidelineY + 0.98f);
            _ltgRoot.AddChild(new MeshInstance3D
            {
                Name = side > 0 ? "LtgPoleNear" : "LtgPoleFar",
                Position = new Vector3(0f, 0.85f, z),
                Mesh = new CylinderMesh
                {
                    TopRadius = 0.032f,
                    BottomRadius = 0.038f,
                    Height = 1.70f,
                    RadialSegments = 10,
                    Material = PracticeField.Material(new Color("#f4f6f8"))
                },
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
            _ltgRoot.AddChild(new MeshInstance3D
            {
                Name = side > 0 ? "LtgDiamondNear" : "LtgDiamondFar",
                Position = new Vector3(0f, 1.78f, z),
                RotationDegrees = new Vector3(0f, 0f, 45f),
                Mesh = new BoxMesh { Size = new Vector3(0.32f, 0.32f, 0.14f), Material = chainMat },
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
        }

        // GF-11 plate and GF-12 crew: advisory figures driven from the same committed snapshots as the stripes.
        _plate = new DownDistancePlate((float)_sidelineY);
        _root.AddChild(_plate);
        _crew = new ChainCrew((float)_sidelineY);
        _root.AddChild(_crew);
    }

    public ScrimmageMarkerLayout CurrentLayout => _layout;
    public bool LosVisible => _losRoot.Visible;
    public bool LtgVisible => _ltgRoot.Visible;
    public float LosWorldX => _losRoot.Position.X;
    public float LtgWorldX => _ltgRoot.Position.X;
    public static int LtgDashCount => LtgDashCountValue;
    public string DownBoxText => _downBoxLabel.Text;
    internal DownDistancePlate Plate => _plate;
    internal ChainCrew Crew => _crew;

    /// <summary>Tints the down plate with the offense's colour. Home and away colours come from the match teams.</summary>
    public void SetTeamColors(Color home, Color away) => _plate.SetTeamColors(home, away);

    public static ScrimmageMarkerLayout ComputeLayout(
        DownDistanceState down,
        ExhibitionPhase phase,
        double goalLineMeters = 45.72)
    {
        bool activePhase = phase is not (ExhibitionPhase.Setup or ExhibitionPhase.Pregame or
            ExhibitionPhase.CoinToss or ExhibitionPhase.OvertimeCoinToss or
            ExhibitionPhase.Halftime or ExhibitionPhase.Final);
        bool showLos = activePhase && !down.IsKickoff;
        bool showLtg = showLos && !down.IsTryAttempt && !down.IsGoalToGo &&
            down.LineToGainYardsFromOwnGoal < 100f - 0.001f;

        int sign = down.AttackSign < 0 ? -1 : 1;
        float limit = (float)goalLineMeters;
        float losX = Math.Clamp((down.LineOfScrimmageYardsFromOwnGoal - 50f) * Yard * sign, -limit, limit);
        float ltgX = Math.Clamp((down.LineToGainYardsFromOwnGoal - 50f) * Yard * sign, -limit, limit);
        string downBox = showLos ? SituationDisplayFormatter.FormatShortDownBox(down) : string.Empty;
        return new ScrimmageMarkerLayout(showLos, showLtg, losX, ltgX, sign, downBox);
    }

    public void Update(ExhibitionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Update(snapshot.DownDistance, snapshot.Phase, snapshot.PlayClock, snapshot.Possession);
    }

    public void Update(
        DownDistanceState down,
        ExhibitionPhase phase,
        PlayClockState? playClock = null,
        TeamSide? possession = null)
    {
        _layout = ComputeLayout(down, phase, _goalLineX);
        _losRoot.Visible = _layout.ShowLos;
        _ltgRoot.Visible = _layout.ShowLtg;

        if (_layout.ShowLos)
        {
            _losRoot.Position = new Vector3(_layout.LosWorldX, 0f, 0f);
            _losChevrons.Rotation = new Vector3(0f, _layout.AttackSign > 0 ? 0f : Mathf.Pi, 0f);
            _downBoxLabel.Text = _layout.DownBoxText;
        }

        if (_layout.ShowLtg)
        {
            _ltgRoot.Position = new Vector3(_layout.LtgWorldX, 0f, 0f);
        }

        _crew.SetTargets(_layout.ShowLos, _layout.LosWorldX, _layout.ShowLtg, _layout.LtgWorldX, _layout.AttackSign);

        bool plateVisible = _layout.ShowLos && DownDistancePlate.ShowsInPhase(phase);
        _plate.Show(plateVisible,
            plateVisible ? SituationDisplayFormatter.FormatPlateDownDistance(down) : string.Empty,
            plateVisible && playClock is { } clock
                ? SituationDisplayFormatter.FormatPlateClock(clock, phase, out PlayClockVisualState clockState)
                : string.Empty,
            playClock is { } c2 ? SituationDisplayFormatter.FormatPlayClock(c2, phase).State : PlayClockVisualState.Inactive,
            _layout.LosWorldX,
            _layout.AttackSign,
            possession);
    }

    private static ArrayMesh BuildForwardArrowMesh()
    {
        var mesh = new ArrayMesh();
        // Local +X points downfield when AttackSign == +1; rotated Pi around Y when AttackSign == -1.
        var vertices = new Vector3[]
        {
            new(0.0f, 0.0f, -0.26f),
            new(0.36f, 0.0f, 0.0f),
            new(0.0f, 0.0f, 0.26f)
        };
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices;
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }
}

/// <summary>
/// GF-06: decides when the bottom-left player card is on screen. It shows on a control switch and when the
/// controlled player becomes winded (or worse), then holds for <see cref="HoldSeconds"/> and fades. A request
/// (<see cref="Request"/>) re-shows it on demand. Pure presentation state, no simulation access.
/// </summary>
internal sealed class PlayerCardGate
{
    public const double HoldSeconds = 2.5;
    public const double FadeSeconds = 0.4;

    private PlayerId? _controlled;
    private PlayerConditionBand _band = PlayerConditionBand.Fresh;
    private double _remaining;

    public bool Visible => _remaining > 0d;

    /// <summary>1 while held, easing to 0 over the final <see cref="FadeSeconds"/>.</summary>
    public float Alpha => (float)Math.Clamp(_remaining / FadeSeconds, 0d, 1d);

    public void Request() => _remaining = HoldSeconds;

    public void Reset()
    {
        _controlled = null;
        _band = PlayerConditionBand.Fresh;
        _remaining = 0d;
    }

    /// <summary>Feeds the controlled player each frame and returns whether the card should show.</summary>
    public bool Observe(ActorRosterIdentity? controlled, double deltaSeconds)
    {
        if (controlled is null)
        {
            Reset();
            return false;
        }

        PlayerId id = controlled.SlotPlayerId;
        bool switched = _controlled != id;
        bool becameWinded = !switched && controlled.ConditionBand >= PlayerConditionBand.Winded &&
            _band < PlayerConditionBand.Winded;
        _controlled = id;
        _band = controlled.ConditionBand;
        if (switched || becameWinded)
        {
            Request();
        }
        else
        {
            _remaining = Math.Max(0d, _remaining - Math.Max(0d, deltaSeconds));
        }

        return Visible;
    }
}

/// <summary>
/// GF-11: a plate lying on the turf just behind the line of scrimmage, off to one side of the formation, with
/// down and distance and the play clock in the offense's colour and a chevron motif. It turns so its text reads
/// upright for the active camera and slides to the camera's side of the field, so the default framing (which
/// only sees the middle of the field at the line) always shows it. Shown only before the snap, never over live
/// play or kicks.
/// </summary>
internal sealed partial class DownDistancePlate : Node3D
{
    private const float PlateWidth = 4.7f;
    private const float PlateHeight = 0.98f;
    private const float PlateScale = 1.25f;
    private const float BehindLineMeters = 2.6f;
    private const float SideOffsetMeters = 9.5f;
    private static readonly Color Backing = new("#0f1e2c");
    private static readonly Color FallbackColor = new("#3da5ff");

    private readonly float _maxLateral;
    private readonly Node3D _face = new() { Name = "PlateFace" };
    private readonly Label3D _downLabel;
    private readonly Label3D _clockLabel;
    private readonly StandardMaterial3D _teamMaterial;
    private Color _home = FallbackColor;
    private Color _away = FallbackColor;
    private float _losX;
    private int _attackSign = 1;

    public DownDistancePlate(float sidelineMeters)
    {
        Name = "DownDistancePlate";
        Visible = false;
        _maxLateral = sidelineMeters - PlateWidth * PlateScale * 0.5f - 0.6f;
        AddChild(_face);
        _face.Scale = new Vector3(PlateScale, PlateScale, PlateScale);

        _teamMaterial = PracticeField.Material(FallbackColor);
        _teamMaterial.CullMode = BaseMaterial3D.CullModeEnum.Disabled;
        StandardMaterial3D backing = PracticeField.Material(Backing);

        _face.AddChild(Slab(new BoxMesh { Size = new Vector3(PlateWidth, PlateHeight, 0.04f), Material = backing }, Vector3.Zero));
        _face.AddChild(Slab(new BoxMesh { Size = new Vector3(PlateWidth, 0.13f, 0.05f), Material = _teamMaterial },
            new Vector3(0f, PlateHeight * 0.5f - 0.065f, 0f)));
        _face.AddChild(Slab(new BoxMesh { Size = new Vector3(PlateWidth, 0.06f, 0.05f), Material = _teamMaterial },
            new Vector3(0f, -PlateHeight * 0.5f + 0.03f, 0f)));
        foreach (float x in new[] { -2.05f, -1.83f })
        {
            _face.AddChild(new MeshInstance3D
            {
                Name = "PlateChevron",
                Mesh = BuildChevron(),
                MaterialOverride = _teamMaterial,
                Position = new Vector3(x, -0.03f, 0.03f),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
        }

        _downLabel = MakeLabel("PlateDown", 48, 0.0115f, new Vector3(-0.2f, -0.03f, 0.03f));
        _clockLabel = MakeLabel("PlateClock", 48, 0.0115f, new Vector3(1.78f, -0.03f, 0.03f));
        ApplyPlacement(null);
    }

    public string DownText => _downLabel.Text;
    public string ClockText => _clockLabel.Text;
    public Color TeamColor => _teamMaterial.AlbedoColor;
    public float WorldX => Position.X;

    /// <summary>The plate is shown while the next play is being set up, never during live play, dead ball or kicks.</summary>
    public static bool ShowsInPhase(ExhibitionPhase phase) =>
        phase is ExhibitionPhase.PreSnap or ExhibitionPhase.BetweenPlays or ExhibitionPhase.PlaySelection;

    public void SetTeamColors(Color home, Color away)
    {
        _home = home;
        _away = away;
    }

    public void Show(bool visible, string down, string clock, PlayClockVisualState clockState,
        float losX, int attackSign, TeamSide? possession)
    {
        Visible = visible;
        if (!visible)
        {
            return;
        }

        _losX = losX;
        _attackSign = attackSign < 0 ? -1 : 1;
        _downLabel.Text = down;
        _clockLabel.Text = clock;
        _clockLabel.Modulate = clockState switch
        {
            PlayClockVisualState.ActiveUrgent => new Color("#ff6b5f"),
            PlayClockVisualState.ActiveWarning => new Color("#ff9f43"),
            PlayClockVisualState.ActiveNormal => new Color("#ffd34d"),
            _ => new Color("#e8f4ff")
        };
        _teamMaterial.AlbedoColor = possession switch
        {
            TeamSide.Home => _home,
            TeamSide.Away => _away,
            _ => FallbackColor
        };
        ApplyPlacement(IsInsideTree() ? GetViewport()?.GetCamera3D() : null);
    }

    public override void _Process(double delta)
    {
        if (Visible && GetViewport()?.GetCamera3D() is { } camera)
        {
            ApplyPlacement(camera);
        }
    }

    /// <summary>
    /// Lays the plate on the turf behind the line. Text "up" points away from the camera along the ground, and the
    /// plate sits on the camera's right, so it reads like a painted marking in the default framing.
    /// </summary>
    private void ApplyPlacement(Camera3D? camera)
    {
        float x = _losX - _attackSign * BehindLineMeters;
        float z = SideOffsetMeters;
        var forward = new Vector3(_attackSign, 0f, 0f);
        if (camera is not null)
        {
            Vector3 cameraPosition = camera.GlobalPosition;
            Vector3 ahead = new Vector3(x, 0f, cameraPosition.Z) - new Vector3(cameraPosition.X, 0f, cameraPosition.Z);
            if (ahead.LengthSquared() > 0.01f)
            {
                forward = ahead.Normalized();
            }

            Vector3 right = new(-forward.Z, 0f, forward.X);
            z = cameraPosition.Z + MathF.Sign(right.Z == 0f ? 1f : right.Z) * SideOffsetMeters;
        }

        z = Math.Clamp(z, -_maxLateral, _maxLateral);
        Position = new Vector3(x, 0.035f, z);
        Basis = new Basis(new Vector3(-forward.Z, 0f, forward.X), forward, Vector3.Up);
    }

    private static MeshInstance3D Slab(Mesh mesh, Vector3 position) => new()
    {
        Mesh = mesh,
        Position = position,
        CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
    };

    private Label3D MakeLabel(string name, int fontSize, float pixelSize, Vector3 position)
    {
        var label = new Label3D
        {
            Name = name,
            Font = UiTheme.Heading,
            Position = position,
            PixelSize = pixelSize,
            FontSize = fontSize,
            OutlineSize = 0,
            Modulate = new Color("#e8f4ff"),
            Billboard = BaseMaterial3D.BillboardModeEnum.Disabled,
            DoubleSided = false,
            AlphaCut = Label3D.AlphaCutMode.OpaquePrepass
        };
        _face.AddChild(label);
        return label;
    }

    /// <summary>A flat ">" chevron in the plate's XY plane.</summary>
    private static ArrayMesh BuildChevron()
    {
        var mesh = new ArrayMesh();
        var vertices = new Vector3[]
        {
            new(-0.12f, 0.28f, 0f), new(0.09f, 0f, 0f), new(0.20f, 0f, 0f),
            new(-0.12f, 0.28f, 0f), new(0.20f, 0f, 0f), new(-0.01f, 0.28f, 0f),
            new(0.09f, 0f, 0f), new(-0.12f, -0.28f, 0f), new(-0.01f, -0.28f, 0f),
            new(0.09f, 0f, 0f), new(-0.01f, -0.28f, 0f), new(0.20f, 0f, 0f)
        };
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices;
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }
}

/// <summary>
/// Read-only roster &amp; stamina mapper that reads ExhibitionMatch's authoritative lineups,
/// substitutions, and condition state without mutating simulation state.
/// </summary>
internal static class RosterIdentityResolver
{
    private static readonly Lazy<Dictionary<string, PlayDefinition>> SpecialTeamsCache = new(LoadSpecialTeams);

    public static Dictionary<PlayerId, ActorRosterIdentity> ResolveFromAuthoritative(
        ExhibitionMatch match,
        TeamSide offenseSide,
        PlayDefinition offensePlay,
        PlayDefinition defensePlay)
    {
        ArgumentNullException.ThrowIfNull(match);
        ArgumentNullException.ThrowIfNull(offensePlay);
        ArgumentNullException.ThrowIfNull(defensePlay);

        IReadOnlyList<RosterPlayerDefinition> offLineup = match.ActiveOffenseLineup;
        IReadOnlyList<RosterPlayerDefinition> defLineup = match.ActiveDefenseLineup;
        if (offLineup.Count == 0 || defLineup.Count == 0)
        {
            TeamDefinition offTeam = offenseSide == TeamSide.Home ? match.HomeTeam! : match.AwayTeam!;
            TeamDefinition defTeam = offenseSide == TeamSide.Home ? match.AwayTeam! : match.HomeTeam!;
            return ResolveScrimmage(offTeam, defTeam, offensePlay, defensePlay);
        }

        TeamSide defenseSide = offenseSide == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
        Dictionary<int, DepthChartSubstitution> offSubs = match.ActiveOffenseSubstitutions
            .ToDictionary(static s => s.Slot);
        Dictionary<int, DepthChartSubstitution> defSubs = match.ActiveDefenseSubstitutions
            .ToDictionary(static s => s.Slot);

        var map = new Dictionary<PlayerId, ActorRosterIdentity>(22);
        for (int i = 0; i < offLineup.Count; i++)
        {
            RosterPlayerDefinition player = offLineup[i];
            var slotId = new PlayerId(i + 1);
            PlayerConditionSnapshot cond = match.GetPlayerCondition(offenseSide, player.PlayerId);
            offSubs.TryGetValue(i, out DepthChartSubstitution? sub);
            string role = i < offensePlay.Slots.Count
                ? PlayVisuals.RoleLabel(offensePlay.Slots[i].Role)
                : PlayVisuals.RoleLabel(player.PrimaryRole);
            map[slotId] = new ActorRosterIdentity(
                slotId, player, role, cond.Stamina, IsSpecialist: false,
                Wear: cond.Wear, Substitution: sub, ConditionBand: cond.Band);
        }

        int offCount = offLineup.Count;
        for (int i = 0; i < defLineup.Count; i++)
        {
            RosterPlayerDefinition player = defLineup[i];
            var slotId = new PlayerId(offCount + i + 1);
            PlayerConditionSnapshot cond = match.GetPlayerCondition(defenseSide, player.PlayerId);
            defSubs.TryGetValue(11 + i, out DepthChartSubstitution? sub);
            string role = i < defensePlay.Slots.Count
                ? PlayVisuals.RoleLabel(defensePlay.Slots[i].Role)
                : PlayVisuals.RoleLabel(player.PrimaryRole);
            map[slotId] = new ActorRosterIdentity(
                slotId, player, role, cond.Stamina, IsSpecialist: false,
                Wear: cond.Wear, Substitution: sub, ConditionBand: cond.Band);
        }

        return map;
    }

    public static Dictionary<PlayerId, ActorRosterIdentity> ResolveScrimmage(
        TeamDefinition offenseTeam,
        TeamDefinition defenseTeam,
        PlayDefinition offensePlay,
        PlayDefinition defensePlay,
        FatigueTracker? offenseFatigue = null,
        FatigueTracker? defenseFatigue = null)
    {
        ArgumentNullException.ThrowIfNull(offenseTeam);
        ArgumentNullException.ThrowIfNull(defenseTeam);
        ArgumentNullException.ThrowIfNull(offensePlay);
        ArgumentNullException.ThrowIfNull(defensePlay);

        DepthChartResolution off = DepthChartResolver.ResolveOffense(offenseTeam, offensePlay, offenseFatigue);
        DepthChartResolution def = DepthChartResolver.ResolveDefense(defenseTeam, defensePlay, defenseFatigue);
        Dictionary<int, DepthChartSubstitution> offSubs = off.Substitutions.ToDictionary(static s => s.Slot);
        Dictionary<int, DepthChartSubstitution> defSubs = def.Substitutions.ToDictionary(static s => s.Slot);
        var map = new Dictionary<PlayerId, ActorRosterIdentity>(22);

        for (int i = 0; i < off.Lineup.Length; i++)
        {
            RosterPlayerDefinition player = off.Lineup[i];
            var slotId = new PlayerId(i + 1);
            PlayerConditionSnapshot cond = offenseFatigue is not null
                ? offenseFatigue.GetCondition(player.PlayerId)
                : new PlayerConditionSnapshot(player.PlayerId, 1f, 0f, 0f, 1f, false, null, PlayerConditionBand.Fresh);
            offSubs.TryGetValue(i, out DepthChartSubstitution? sub);
            string role = i < offensePlay.Slots.Count
                ? PlayVisuals.RoleLabel(offensePlay.Slots[i].Role)
                : PlayVisuals.RoleLabel(player.PrimaryRole);
            map[slotId] = new ActorRosterIdentity(
                slotId, player, role, cond.Stamina, IsSpecialist: false,
                Wear: cond.Wear, Substitution: sub, ConditionBand: cond.Band);
        }

        int offCount = off.Lineup.Length;
        for (int i = 0; i < def.Lineup.Length; i++)
        {
            RosterPlayerDefinition player = def.Lineup[i];
            var slotId = new PlayerId(offCount + i + 1);
            PlayerConditionSnapshot cond = defenseFatigue is not null
                ? defenseFatigue.GetCondition(player.PlayerId)
                : new PlayerConditionSnapshot(player.PlayerId, 1f, 0f, 0f, 1f, false, null, PlayerConditionBand.Fresh);
            defSubs.TryGetValue(11 + i, out DepthChartSubstitution? sub);
            string role = i < defensePlay.Slots.Count
                ? PlayVisuals.RoleLabel(defensePlay.Slots[i].Role)
                : PlayVisuals.RoleLabel(player.PrimaryRole);
            map[slotId] = new ActorRosterIdentity(
                slotId, player, role, cond.Stamina, IsSpecialist: false,
                Wear: cond.Wear, Substitution: sub, ConditionBand: cond.Band);
        }

        return map;
    }

    public static ActorRosterIdentity[] ResolveSpecialTeams(
        TeamDefinition kickingTeam,
        TeamDefinition receivingTeam,
        KickKind kind,
        FatigueTracker? kickingFatigue = null,
        FatigueTracker? receivingFatigue = null,
        Func<TeamSide, PlayerId, PlayerConditionSnapshot>? conditionLookup = null,
        TeamSide kickingSide = TeamSide.Home)
    {
        ArgumentNullException.ThrowIfNull(kickingTeam);
        ArgumentNullException.ThrowIfNull(receivingTeam);

        (string kickPlayId, string returnPlayId) = kind switch
        {
            KickKind.Punt => ("punt-standard", "punt-return"),
            KickKind.FieldGoal or KickKind.ExtraPoint => ("field-goal", "field-goal-block"),
            _ => ("kickoff-dynamic", "kickoff-return")
        };

        Dictionary<string, PlayDefinition> specialPlays = SpecialTeamsCache.Value;
        PlayDefinition kickPlay = specialPlays[kickPlayId];
        PlayDefinition returnPlay = specialPlays[returnPlayId];

        DepthChartResolution kickLineup = DepthChartResolver.ResolveOffense(kickingTeam, kickPlay, kickingFatigue);
        DepthChartResolution returnLineup = DepthChartResolver.ResolveDefense(receivingTeam, returnPlay, receivingFatigue);

        RosterPlayerDefinition specialist = kind == KickKind.Punt
            ? DepthChartResolver.SelectPunterPlayer(kickingTeam)
            : DepthChartResolver.SelectKickerPlayer(kickingTeam);

        var kickingSideLineup = new RosterPlayerDefinition[11];
        kickingSideLineup[0] = specialist;
        var usedKick = new HashSet<PlayerId> { specialist.PlayerId };
        for (int i = 1; i < 11; i++)
        {
            RosterPlayerDefinition candidate = kickLineup.Lineup[i];
            if (!usedKick.Add(candidate.PlayerId))
            {
                candidate = kickingTeam.Roster.First(p => !usedKick.Contains(p.PlayerId));
                usedKick.Add(candidate.PlayerId);
            }

            kickingSideLineup[i] = candidate;
        }

        TeamSide receivingSide = kickingSide == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
        var result = new ActorRosterIdentity[22];
        for (int i = 0; i < 11; i++)
        {
            RosterPlayerDefinition player = kickingSideLineup[i];
            PlayerConditionSnapshot cond = conditionLookup is not null
                ? conditionLookup(kickingSide, player.PlayerId)
                : kickingFatigue is not null
                    ? kickingFatigue.GetCondition(player.PlayerId)
                    : new PlayerConditionSnapshot(player.PlayerId, 1f, 0f, 0f, 1f, false, null, PlayerConditionBand.Fresh);
            string role = i == 0
                ? (kind == KickKind.Punt ? "P" : "K")
                : PlayVisuals.RoleLabel(player.PrimaryRole);
            result[i] = new ActorRosterIdentity(
                new PlayerId(i + 1), player, role, cond.Stamina, IsSpecialist: i == 0,
                Wear: cond.Wear, ConditionBand: cond.Band);
        }

        for (int i = 0; i < 11; i++)
        {
            RosterPlayerDefinition player = returnLineup.Lineup[i];
            PlayerConditionSnapshot cond = conditionLookup is not null
                ? conditionLookup(receivingSide, player.PlayerId)
                : receivingFatigue is not null
                    ? receivingFatigue.GetCondition(player.PlayerId)
                    : new PlayerConditionSnapshot(player.PlayerId, 1f, 0f, 0f, 1f, false, null, PlayerConditionBand.Fresh);
            string role = i == 10 && kind is KickKind.Kickoff or KickKind.Punt
                ? (kind == KickKind.Punt ? "PR" : "KR")
                : PlayVisuals.RoleLabel(player.PrimaryRole);
            result[11 + i] = new ActorRosterIdentity(
                new PlayerId(12 + i), player, role, cond.Stamina, IsSpecialist: false,
                Wear: cond.Wear, ConditionBand: cond.Band);
        }

        return result;
    }

    private static Dictionary<string, PlayDefinition> LoadSpecialTeams()
    {
        string playsDir = Path.Combine(ExhibitionFactory.FindDefaultContentBaseDirectory(), "plays");
        return SpecialTeamsPlaybooks.Load(playsDir).ToDictionary(static p => p.Id, StringComparer.Ordinal);
    }
}
