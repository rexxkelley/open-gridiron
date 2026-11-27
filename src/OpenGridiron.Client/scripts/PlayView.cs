// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;

namespace OpenGridiron.Client;

/// <summary>
/// M4 film presentation. It composes the proven M3 contact view for actors, ball, contact clips and its
/// three-dimensional debug overlay, then adds assignment labels, the quarterback read, leverage arrows and
/// an ordered play log built only from committed snapshots and events.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the attached nodes through the scene tree and reference-counts mesh resources.")]
internal sealed class PlayView
{
    private readonly ContactView _world;
    private PlayOptions _options;
    private ContactOptions _syntheticContact;
    private IReadOnlyDictionary<PlayerId, PlayVisual> _visuals;
    private readonly Dictionary<PlayerId, Label3D> _assignmentLabels = [];
    private readonly Label3D _quarterbackLabel;
    private readonly Label _status;
    private readonly Label _page;
    private readonly Label _session;
    private readonly PanelContainer _sessionPanel;
    private readonly Label _help;
    private readonly MeshInstance3D _targetRing;
    private PlayFrameState? _frame;
    private readonly MeshInstance3D _filmOverlay;
    private readonly ImmediateMesh _filmMesh = new();
    private readonly Material _leverageBlocker = PracticeField.Material(new Color("#6fd0ff"));
    private readonly Material _leverageDefender = PracticeField.Material(new Color("#ff8d7a"));
    private readonly Material _leverageNeutral = PracticeField.Material(new Color("#d0d7de"));
    private readonly List<string> _playLog = [];
    private MatchSnapshot _current;
    private PlayDebug _debug;
    private PlayerId _focus = PlayDrill.QuarterbackId;

    public PlayView(Node3D scene, MatchSnapshot initial, SimulationConfiguration configuration, PlaySetup setup,
        PlayOptions options, Color homeUniform, Color awayUniform)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(initial);
        ArgumentNullException.ThrowIfNull(setup);
        ArgumentNullException.ThrowIfNull(options);
        _current = initial;
        _options = options;
        _debug = setup.Debug;
        _syntheticContact = new ContactOptions(ContactDrillKind.CarrierContact, Seed: options.Seed);
        _visuals = PlayVisuals.Build(options);
        var profiles = _visuals.ToDictionary(
            static pair => pair.Key,
            static pair => new ContactPresentationProfile(pair.Value.RoleLabel,
                pair.Value.Physical.HeightMeters, pair.Value.CollisionRadiusMeters));
        _world = new ContactView(scene, initial, configuration, _syntheticContact, ContactDebug.Off,
            Array.Empty<ContactBinding>(), homeUniform, awayUniform, profiles, manageHud: false);
        _world.SelectDriven(_focus);

        _targetRing = new MeshInstance3D
        {
            Name = "ReceiverTarget",
            Mesh = new TorusMesh { InnerRadius = 0.62f, OuterRadius = 0.77f, Rings = 24, RingSegments = 8 },
            MaterialOverride = PracticeField.Material(new Color("#ffd36e")),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        scene.AddChild(_targetRing);

        foreach (ContactActor actor in _world.Actors.Values)
        {
            var label = new Label3D
            {
                Name = $"AssignmentP{actor.PlayerId.Value}",
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                PixelSize = 0.010f,
                FontSize = 32,
                OutlineSize = 7,
                Modulate = actor.PlayerId.Value <= _options.Offense.Slots.Count
                    ? new Color("#ffe28a")
                    : new Color("#8fd8ff"),
                Position = new Vector3(0, actor.Height + 1.00f, 0),
                Visible = false
            };
            actor.Root.AddChild(label);
            _assignmentLabels.Add(actor.PlayerId, label);
        }

        _quarterbackLabel = new Label3D
        {
            Name = "QuarterbackRead",
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            PixelSize = 0.011f,
            FontSize = 34,
            OutlineSize = 8,
            Modulate = new Color("#fff396"),
            Visible = false
        };
        if (_world.Actors.TryGetValue(PlayDrill.QuarterbackId, out ContactActor? quarterback))
        {
            _quarterbackLabel.Position = new Vector3(0, quarterback.Height + 1.42f, 0);
            quarterback.Root.AddChild(_quarterbackLabel);
        }
        else
        {
            scene.AddChild(_quarterbackLabel);
        }

        _filmOverlay = new MeshInstance3D { Name = "PlayFilmOverlay", Mesh = _filmMesh, Visible = false };
        scene.AddChild(_filmOverlay);

        var hud = new CanvasLayer { Name = "PlayHud" };
        scene.AddChild(hud);
        _status = AddLabel(hud, "PlayStatus", new Vector2(26, 18), 20);
        _page = AddLabel(hud, "PlayPage", new Vector2(26, 124), 14);
        _sessionPanel = new PanelContainer
        {
            AnchorLeft = 1,
            AnchorRight = 1,
            OffsetLeft = -336,
            OffsetRight = -22,
            OffsetTop = 24,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _sessionPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("#14232eee"),
            BorderColor = new Color("#3f5a66"),
            BorderWidthLeft = 2,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            ContentMarginLeft = 15,
            ContentMarginRight = 15,
            ContentMarginTop = 12,
            ContentMarginBottom = 12
        });
        hud.AddChild(_sessionPanel);
        _session = new Label { Name = "PlaySession" };
        _session.AddThemeFontSizeOverride("font_size", 15);
        _session.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _sessionPanel.AddChild(_session);
        _help = AddLabel(hud, "PlayHelp", new Vector2(26, -92), 14);
        _help.AnchorTop = 1;
        _help.AnchorBottom = 1;
        _help.OffsetTop = -55;
        Reset(initial);
    }

    public Basis CameraBasis => _world.CameraBasis;
    public int ActorCount => _world.Actors.Count;
    public int AssignmentLabelCount => _assignmentLabels.Count;
    public bool HasAssignmentLabels => _assignmentLabels.Count == _world.Actors.Count && _assignmentLabels.Count == 22;
    public bool LabelsVisible => _assignmentLabels.Values.All(label => label.Visible) && _quarterbackLabel.Visible;
    public bool FilmVisible => _debug is PlayDebug.Film or PlayDebug.All;
    public bool FilmOverlayVisible => _filmOverlay.Visible;
    public bool PageVisible => _page.Visible;
    public string StatusText => _status.Text;
    public string PageText => _page.Text;
    public IReadOnlyList<string> PlayLog => _playLog;
    public string QuarterbackReadText => _quarterbackLabel.Text;
    public PlayerId FocusPlayer => _focus;
    public ContactCameraMode CameraMode => _world.CameraMode;
    public PlayDebug DebugMode => _debug;
    public int ContactRigCount => _world.ContactRigCount;
    public int UnboundClipCount => _world.UnboundClipCount;
    public bool HasBallAsset => _world.HasBallAsset;
    public string SessionText => _session.Text;
    public PlayFrameState? Frame => _frame;

    public string AssignmentLabelText(PlayerId player) =>
        _assignmentLabels.TryGetValue(player, out Label3D? label) ? label.Text : string.Empty;

    /// <summary>M5 selection changes swap the playbook pair before tick zero is rebuilt.</summary>
    public void SetOptions(PlayOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _syntheticContact = new ContactOptions(ContactDrillKind.CarrierContact, Seed: options.Seed);
        _visuals = PlayVisuals.Build(options);
        UpdateAssignmentLabels();
    }

    public void SetFrame(PlayFrameState? frame)
    {
        _frame = frame;
        string panel = frame is null ? string.Empty : PlayHudText.Panel(frame);
        if (_session.Text != panel)
        {
            _session.Text = panel;
        }

        _sessionPanel.Visible = panel.Length > 0;
    }

    public void Reset(MatchSnapshot initial)
    {
        _current = initial;
        _world.Reset(initial, _syntheticContact, Array.Empty<ContactBinding>());
        _focus = PlayDrill.QuarterbackId;
        _world.SelectDriven(_focus);
        _playLog.Clear();
        _filmMesh.ClearSurfaces();
        _filmOverlay.Visible = false;
        if (FilmVisible)
        {
            UpdateAssignmentLabels();
        }
        UpdateFilmState();
    }

    public void Commit(StepResult result, MatchSnapshot previous,
        IReadOnlyDictionary<PlayerId, PracticeMotion> motions)
    {
        _world.Commit(result, previous, motions, null);
        foreach (SimulationEvent fact in result.Events)
        {
            AddLogEvent(fact);
        }

        _current = result.Snapshot;
        UpdateAssignmentLabels();
    }

    public void Present(MatchSnapshot previous, MatchSnapshot current, float alpha,
        IReadOnlyDictionary<PlayerId, PracticeMotion> motions, bool paused, CommandRejection rejection,
        string message)
    {
        _current = current;
        _world.SetDebug(ContactDebugFor(_debug));
        PlayerId cameraFocus = _focus;
        if (_focus == PlayDrill.QuarterbackId && current.Passing is { } passing)
        {
            cameraFocus = passing.Ball.Owner ?? (passing.Ball.Phase == BallPhase.InFlight
                ? passing.Diagnostics.Target : null) ?? _focus;
        }

        _world.Present(previous, current, alpha, motions, paused, cameraFocus, _frame?.SelectedTarget, null,
            rejection, message, default);
        if (_frame?.SelectedTarget is { } target && _world.Actors.TryGetValue(target, out ContactActor? receiver))
        {
            _targetRing.Position = receiver.Root.Position + Vector3.Up * 0.075f;
            _targetRing.Visible = true;
        }
        else
        {
            _targetRing.Visible = false;
        }

        UpdateFilmState();
        UpdateHud(current, paused, message);
    }

    public void UpdateMotion(IReadOnlyDictionary<PlayerId, PracticeMotion> motions, bool paused, bool snap) =>
        _world.UpdateMotion(motions, paused, snap);

    public void SetPaused(bool paused) => _world.SetPaused(paused);

    public void TrackCamera(double seconds, float distance, float pitchDegrees, bool paused) =>
        _world.TrackCamera(seconds, distance, pitchDegrees, paused);

    public void CycleCamera() => _world.CycleCamera();

    public void ToggleModel() => _world.ToggleModel();

    public void SetDebug(PlayDebug debug)
    {
        _debug = debug;
        UpdateAssignmentLabels();
    }

    public void CycleDebug() => SetDebug(PlayOptionsParser.NextDebug(_debug));

    /// <summary>
    /// Tab cycles the three practice focus targets: quarterback, the current ball carrier when it is not the
    /// quarterback, and one defender. The defender is camera-only until the authority binds a controller.
    /// </summary>
    public PlayerId FocusNext()
    {
        int offenseCount = _options.Offense.Slots.Count;
        if (!_options.ScriptedQuarterback)
        {
            _focus = _focus.Value > offenseCount ? PlayDrill.QuarterbackId : NearestDefender(offenseCount);
            _world.SelectDriven(_focus);
            _world.FollowCamera();
            return _focus;
        }

        var candidates = new List<PlayerId> { PlayDrill.QuarterbackId };
        PlayerId? owner = _current.Passing?.Ball.Owner;
        if (owner is { } carrier && carrier != PlayDrill.QuarterbackId && carrier.Value <= offenseCount)
        {
            candidates.Add(carrier);
        }

        PlayerId defender = owner is { } defensiveOwner && defensiveOwner.Value > offenseCount
            ? defensiveOwner
            : new PlayerId(offenseCount + 1);
        if (!candidates.Contains(defender))
        {
            candidates.Add(defender);
        }

        int index = candidates.FindIndex(player => player == _focus);
        _focus = candidates[(index + 1) % candidates.Count];
        _world.SelectDriven(_focus);
        return _focus;
    }

    private PlayerId NearestDefender(int offenseCount)
    {
        var ball = _current.Passing?.Ball.PositionMeters ?? default;
        PlayerId closest = new(offenseCount + 1);
        float bestDistance = float.PositiveInfinity;
        foreach (PlayerSnapshot player in _current.Players)
        {
            if (player.PlayerId.Value <= offenseCount)
            {
                continue;
            }

            float distance = System.Numerics.Vector3.DistanceSquared(player.PositionMeters, ball);
            if (distance < bestDistance)
            {
                closest = player.PlayerId;
                bestDistance = distance;
            }
        }

        return closest;
    }

    public string FocusLabel => PlayHudText.Focus(_focus, _options);

    private static ContactDebug ContactDebugFor(PlayDebug debug) => debug switch
    {
        PlayDebug.Contact or PlayDebug.All => ContactDebug.Contact,
        PlayDebug.Log => ContactDebug.Log,
        _ => ContactDebug.Off
    };

    private void AddLogEvent(SimulationEvent fact)
    {
        string? label = fact.Kind switch
        {
            SimulationEventKind.PassReleased => "release",
            SimulationEventKind.CatchOpportunity or SimulationEventKind.PassDefended => "contest",
            SimulationEventKind.CatchCompleted or SimulationEventKind.CatchFailed => "catch",
            SimulationEventKind.Interception => "interception",
            SimulationEventKind.CarrierDowned => "down",
            SimulationEventKind.PracticeRepEnded => "rep end",
            SimulationEventKind.FumbleForced => "fumble",
            SimulationEventKind.BallRecovered => "recover",
            SimulationEventKind.BallOut => "out",
            _ => null
        };
        if (label is null)
        {
            return;
        }

        _playLog.Add(FormattableString.Invariant($"T{fact.Tick.Value,4}  {label,-11} P{fact.PlayerId.Value}"));
        if (_playLog.Count > 10)
        {
            _playLog.RemoveAt(0);
        }
    }

    private void UpdateAssignmentLabels()
    {
        if (_current.Intelligence is not { } intelligence)
        {
            foreach (Label3D label in _assignmentLabels.Values)
            {
                label.Text = string.Empty;
            }

            _quarterbackLabel.Text = string.Empty;
            return;
        }

        foreach (PlayerAssignmentSnapshot assignment in intelligence.Players)
        {
            if (!_assignmentLabels.TryGetValue(assignment.Player, out Label3D? label))
            {
                continue;
            }

            string role = _visuals.TryGetValue(assignment.Player, out PlayVisual? visual) ? visual.RoleLabel : "P";
            string detail = assignment.Kind switch
            {
                AssignmentKind.PassRoute => $"{assignment.Kind} {assignment.Route}",
                AssignmentKind.CheckRelease => $"{assignment.Kind} {assignment.Route}",
                AssignmentKind.ManCover when assignment.TargetSlot >= 0 =>
                    $"ManCover P{assignment.TargetSlot + 1}",
                AssignmentKind.ZoneCover => "ZoneCover",
                _ => assignment.Kind.ToString()
            };
            label.Text = $"P{assignment.Player.Value} {role}\n{detail}";
        }

        PlayerId? target = _current.Passing?.Diagnostics.Target;
        string targetText = target is { } selected ? $"P{selected.Value}" : "-";
        string human = _frame?.HumanThrowTarget is { } humanTarget
            ? FormattableString.Invariant($" (human release -> P{humanTarget.Value})")
            : string.Empty;
        _quarterbackLabel.Text = $"QB {intelligence.BallDecision} -> {targetText}{human}";
    }

    private void UpdateFilmState()
    {
        bool film = FilmVisible;
        foreach (Label3D label in _assignmentLabels.Values)
        {
            label.Visible = film;
        }

        _quarterbackLabel.Visible = film;
        _filmMesh.ClearSurfaces();
        if (!film || _debug == PlayDebug.All)
        {
            // The contact page already draws the committed engagement leverage.
            _filmOverlay.Visible = false;
            return;
        }

        foreach (EngagementSnapshot engagement in _current.Contact?.Engagements ?? Array.Empty<EngagementSnapshot>())
        {
            if (!_world.Actors.TryGetValue(engagement.Blocker, out ContactActor? blocker) ||
                !_world.Actors.TryGetValue(engagement.Defender, out ContactActor? defender))
            {
                continue;
            }

            Material material = engagement.Leverage switch
            {
                EngagementLeverage.BlockerAdvantage => _leverageBlocker,
                EngagementLeverage.DefenderAdvantage => _leverageDefender,
                _ => _leverageNeutral
            };
            Vector3 from = blocker.Root.Position + Vector3.Up * 1.15f;
            Vector3 to = defender.Root.Position + Vector3.Up * 1.15f;
            _filmMesh.SurfaceBegin(Mesh.PrimitiveType.Lines, material);
            AddLine(from, to);
            Vector3 midpoint = (from + to) * 0.5f;
            Vector3 direction = engagement.Leverage switch
            {
                EngagementLeverage.BlockerAdvantage => (from - to).Normalized(),
                EngagementLeverage.DefenderAdvantage => (to - from).Normalized(),
                _ => Vector3.Zero
            };
            if (direction == Vector3.Zero)
            {
                AddLine(midpoint + new Vector3(0, -0.18f, 0), midpoint + new Vector3(0, 0.18f, 0));
            }
            else
            {
                Vector3 side = direction.Cross(Vector3.Up).Normalized() * 0.14f;
                Vector3 tip = midpoint + direction * 0.35f;
                AddLine(midpoint, tip);
                AddLine(tip, tip - direction * 0.22f + side);
                AddLine(tip, tip - direction * 0.22f - side);
            }

            _filmMesh.SurfaceEnd();
        }

        _filmOverlay.Visible = _filmMesh.GetSurfaceCount() > 0;
    }

    private void UpdateHud(MatchSnapshot current, bool paused, string message)
    {
        DecisionTrace decision = current.Intelligence?.BallDecision ?? DecisionTrace.None;
        PlayerId? target = current.Passing?.Diagnostics.Target;
        string targetText = target is { } selected ? $"P{selected.Value}" : "-";
        string ballPhase = current.Passing?.Ball.Phase.ToString() ?? "-";
        string owner = current.Passing?.Ball.Owner is { } ballOwner ? $" P{ballOwner.Value}" : string.Empty;
        PlayPhase phase = _frame?.Phase ?? (current.Contact?.Diagnostics?.RepState == ContactRepState.Ended
            ? PlayPhase.Result
            : PlayPhase.Live);
        int playNumber = (_frame?.Session?.PlayIndex ?? 0) + 1;
        int limit = _frame?.Session?.MaxPlays ?? 0;
        string bound = limit > 0 ? FormattableString.Invariant($"/{limit}") : string.Empty;
        string phaseText = paused ? "PAUSED" : phase switch
        {
            PlayPhase.PreSnap => "PRE-SNAP",
            PlayPhase.Result or PlayPhase.Summary => "FINAL",
            _ => "LIVE"
        };
        string nextTarget = _frame?.SelectedTarget is { } selectedTarget ? $"  ·  Target P{selectedTarget.Value}" : "";
        string qb = _options.ScriptedQuarterback ? $"QB AI {decision}" : "QB Manual";
        bool playingDefense = !_options.ScriptedQuarterback && _focus.Value > _options.Offense.Slots.Count;
        bool runningAfterCatch = current.Passing?.Ball.Owner is { Value: > 1 } runner &&
            runner.Value <= _options.Offense.Slots.Count && !playingDefense;
        string control = playingDefense ? $"Defense P{_focus.Value}" : runningAfterCatch ? $"Ball carrier ({qb})" : qb;
        _status.Text = FormattableString.Invariant($"Play drill  {playNumber}{bound}  ·  {phaseText}\n{_options.Offense.Name}  /  {_options.Defense.Name}\n{control}  ·  Ball {ballPhase}{owner}{nextTarget}");
        _help.Text = phase switch
        {
            PlayPhase.PreSnap => "Enter/A  Snap     [ ]  Offense     Shift+[ ]  Defense     Q/E  Target",
            PlayPhase.Live when playingDefense =>
                "WASD / Stick  Move     Shift/LB  Sprint     Space/A  Tackle     Tab  Switch",
            PlayPhase.Live when runningAfterCatch => "WASD / Stick  Run     Shift/LB  Sprint     Tab  Switch",
            PlayPhase.Live when current.Passing?.Ball.Phase == BallPhase.InFlight =>
                "Tab  Switch     C / X  Camera     V / Y  Film",
            PlayPhase.Live => "WASD / Stick  Move     Shift/LB  Sprint     Space/A  Throw     Q/E  Target     Tab  Switch",
            _ => "R / Back  Next rep     C / X  Camera     V / Y  Film"
        };

        _page.Visible = _debug != PlayDebug.Off;
        if (_page.Visible)
        {
            _page.Text = BuildPage(current, decision, targetText) + "\n" + message;
        }
    }

    private string BuildPage(MatchSnapshot current, DecisionTrace decision, string targetText)
    {
        var lines = new List<string>();
        if (_debug is PlayDebug.Film or PlayDebug.All)
        {
            CoverageShell activeShell = _options.Defense.Shell ?? _options.Shell;
            lines.Add(FormattableString.Invariant(
                $"Film overlay  ·  {_options.Offense.Id} vs {_options.Defense.Id}  ·  {activeShell}"));
            lines.Add($"Assignment projections: {current.Intelligence?.Players.Count ?? 0} rows (kind/route above each player)");
            lines.Add($"QB P{PlayDrill.QuarterbackId.Value} read: {decision} -> {targetText}");
            if (current.Intelligence is { BallHandler.Value: > 0 } intelligence)
            {
                lines.Add($"Committed ball handler: P{intelligence.BallHandler.Value}");
            }

            IReadOnlyList<EngagementSnapshot> engagements =
                current.Contact?.Engagements ?? Array.Empty<EngagementSnapshot>();
            lines.Add("Coverage leverage from committed contact:");
            if (engagements.Count == 0)
            {
                lines.Add("  none");
            }
            else
            {
                foreach (EngagementSnapshot engagement in engagements)
                {
                    lines.Add($"  P{engagement.Blocker.Value}->P{engagement.Defender.Value} {engagement.Leverage}");
                }
            }

            lines.Add("Play log (ordered events):");
            if (_playLog.Count == 0)
            {
                lines.Add("  —");
            }
            else
            {
                lines.AddRange(_playLog.Select(static line => "  " + line));
            }
        }

        if ((_debug is PlayDebug.Contact or PlayDebug.All) && current.Contact is { } contact)
        {
            lines.Add("Committed contact projection:");
            int open = contact.Players.Count(static player => player.Status == ContactStatus.Open);
            lines.Add($"  {contact.Players.Count} players  ·  open {open}");
            foreach (PlayerContactSnapshot player in contact.Players)
            {
                bool relevant = player.Status != ContactStatus.Open ||
                    current.Passing?.Ball.Owner == player.Player;
                if (relevant)
                {
                    lines.Add(FormattableString.Invariant(
                        $"  P{player.Player.Value,-2} {player.Status,-9} balance {player.Balance:F2}"));
                }
            }

            ContactDiagnostics? diagnostics = contact.Diagnostics;
            if (diagnostics is { } facts)
            {
                string tackler = facts.LastTackler is { } lastTackler ? $"P{lastTackler.Value}" : "none";
                lines.Add(FormattableString.Invariant(
                    $"  Last tackle {tackler} {facts.LastTackleOutcome} ({facts.LastTackleReason})"));
                lines.Add($"  Contest {facts.LastContestOutcome}  ·  Fumble {facts.LastFumbleReason}  ·  " +
                    $"Recoverer {(facts.LastRecoverer is { } recoverer ? $"P{recoverer.Value}" : "none")}");
            }
        }

        if (_debug is PlayDebug.Log or PlayDebug.All)
        {
            lines.Add("Contact event log (committed order):");
            lines.AddRange(_world.InteractionLog.Count == 0
                ? ["  —"]
                : _world.InteractionLog.Select(static line => "  " + line));
        }

        return string.Join("\n", lines);
    }

    private void AddLine(Vector3 from, Vector3 to)
    {
        _filmMesh.SurfaceAddVertex(from);
        _filmMesh.SurfaceAddVertex(to);
    }

    private static Label AddLabel(CanvasLayer hud, string name, Vector2 position, int fontSize)
    {
        var label = new Label
        {
            Name = name,
            Position = position,
            Text = string.Empty
        };
        label.AddThemeFontSizeOverride("font_size", fontSize);
        label.AddThemeColorOverride("font_outline_color", new Color("#101b21"));
        label.AddThemeConstantOverride("outline_size", 6);
        hud.AddChild(label);
        return label;
    }
}
