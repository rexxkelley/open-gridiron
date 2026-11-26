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
    private readonly PlayOptions _options;
    private readonly ContactOptions _syntheticContact;
    private readonly IReadOnlyDictionary<PlayerId, PlayVisual> _visuals;
    private readonly Dictionary<PlayerId, Label3D> _assignmentLabels = [];
    private readonly Label3D _quarterbackLabel;
    private readonly Label _status;
    private readonly Label _page;
    private readonly Label _help;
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
        Color homeUniform, Color awayUniform)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(initial);
        ArgumentNullException.ThrowIfNull(setup);
        _current = initial;
        _options = setup.Options;
        _debug = setup.Debug;
        _syntheticContact = new ContactOptions(ContactDrillKind.CarrierContact, Seed: setup.Options.Seed);
        _visuals = PlayVisuals.Build(setup.Options);
        var profiles = _visuals.ToDictionary(
            static pair => pair.Key,
            static pair => new ContactPresentationProfile(pair.Value.RoleLabel,
                pair.Value.Physical.HeightMeters, pair.Value.CollisionRadiusMeters));
        _world = new ContactView(scene, initial, configuration, _syntheticContact, ContactDebug.Off,
            Array.Empty<ContactBinding>(), homeUniform, awayUniform, profiles, manageHud: false);
        _world.SelectDriven(_focus);
        _world.CycleCamera();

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
        _help = AddLabel(hud, "PlayHelp", new Vector2(26, -92), 14);
        _help.AnchorTop = 1;
        _help.AnchorBottom = 1;
        _help.OffsetTop = -92;
        _help.Text =
            "P Pause   . Step   R Replay   C Camera   V Page (Off/Film/Contact/Log/All)   B Model   Tab Focus\n" +
            "Space is pass/block in the contact drills; the committed play is authority-driven (no human command).";
        Reset(initial);
    }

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

    public string AssignmentLabelText(PlayerId player) =>
        _assignmentLabels.TryGetValue(player, out Label3D? label) ? label.Text : string.Empty;

    public void Reset(MatchSnapshot initial)
    {
        _current = initial;
        _world.Reset(initial, _syntheticContact, Array.Empty<ContactBinding>());
        _focus = PlayDrill.QuarterbackId;
        _world.SelectDriven(_focus);
        _playLog.Clear();
        _filmMesh.ClearSurfaces();
        _filmOverlay.Visible = false;
        UpdateAssignmentLabels();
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
        _world.Present(previous, current, alpha, motions, paused, _focus, null, null, rejection, message, default);
        UpdateAssignmentLabels();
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

    public void SetDebug(PlayDebug debug) => _debug = debug;

    public void CycleDebug() => _debug = PlayOptionsParser.NextDebug(_debug);

    public PlayerId FocusNext()
    {
        var candidates = new List<PlayerId> { PlayDrill.QuarterbackId };
        Add(_current.Intelligence?.BallHandler);
        Add(_current.Passing?.Diagnostics.Target);
        Add(_current.Passing?.Ball.Owner);
        foreach (PlayerSnapshot player in _current.Players)
        {
            Add(player.PlayerId);
        }

        int index = candidates.FindIndex(player => player == _focus);
        _focus = candidates[(index + 1) % candidates.Count];
        _world.SelectDriven(_focus);
        return _focus;

        void Add(PlayerId? player)
        {
            if (player is { Value: > 0 } known && !candidates.Contains(known))
            {
                candidates.Add(known);
            }
        }
    }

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
        _quarterbackLabel.Text = $"QB {intelligence.BallDecision} -> {targetText}";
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
        string rep = current.Contact?.Diagnostics?.RepState.ToString() ?? "Live";
        DecisionTrace decision = current.Intelligence?.BallDecision ?? DecisionTrace.None;
        PlayerId? target = current.Passing?.Diagnostics.Target;
        string targetText = target is { } selected ? $"P{selected.Value}" : "-";
        string phase = current.Passing?.Ball.Phase.ToString() ?? "-";
        string owner = current.Passing?.Ball.Owner is { } ballOwner ? $"P{ballOwner.Value}" : "loose";
        string model = _world.Actors.Values.Any(static actor => actor.ShowingRig)
            ? $"Rig {_world.ContactRigCount}/{_world.Actors.Count}"
            : "Capsule fallback";
        string ended = current.Contact?.Diagnostics?.RepState == ContactRepState.Ended
            ? "  ·  R replays"
            : string.Empty;
        _status.Text = FormattableString.Invariant(
                $"Play drill  ·  {_options.Offense.Id} vs {_options.Defense.Id}  ·  {_options.Shell}  ·  seed {_options.Seed}  ·  Tick {current.Tick.Value}  ·  {rep}\n") +
            FormattableString.Invariant(
                $"QB {decision} -> {targetText}  ·  Ball {phase} {owner}  ·  {(paused ? "Paused" : "Running")}  ·  {_world.CameraMode} camera  ·  {PlayOptionsParser.Name(_debug)} page  ·  {model}\n") +
            $"{message}{ended}";

        _page.Text = BuildPage(current, decision, targetText);
        _page.Visible = _debug != PlayDebug.Off;
    }

    private string BuildPage(MatchSnapshot current, DecisionTrace decision, string targetText)
    {
        var lines = new List<string>();
        if (_debug is PlayDebug.Film or PlayDebug.All)
        {
            lines.Add(FormattableString.Invariant(
                $"Film overlay  ·  {_options.Offense.Id} vs {_options.Defense.Id}  ·  {_options.Shell}"));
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
