// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Client;

/// <summary>
/// Interactive M3 contact drills. Bound controllers submit typed movement and contact intents through the
/// validated CommandEnvelope path; every visible pose, ball state and contact fact comes from ContactDrill.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns attached nodes; the authority runner is explicitly disposed on reset and exit.")]
public partial class ContactPractice : Node3D
{
    [Export(PropertyHint.Range, "0,0.95,0.01")]
    public float ControllerDeadzone { get; set; } = PracticeInput.DefaultStickDeadzone;

    [Export(PropertyHint.Range, "6,25,0.1")]
    public float CameraDistanceMeters { get; set; } = 12.5f;

    [Export(PropertyHint.Range, "20,75,0.5")]
    public float CameraPitchDegrees { get; set; } = 42f;

    [Export]
    public Color HomeUniform { get; set; } = new("#36739e");

    [Export]
    public Color AwayUniform { get; set; } = new("#a85a39");

    private sealed record PendingContact(ControllerId Controller, PlayerId Player, ContactIntent Intent);

    private readonly Dictionary<PlayerId, PracticeMotion> _motions = [];
    private ContactSetup _setup = null!;
    private ContactOptions _resolved = null!;
    private IReadOnlyList<ContactBinding> _bindings = Array.Empty<ContactBinding>();
    private MatchRunner? _authority;
    private PracticeDriver _driver = null!;
    private ContactController _controller = null!;
    private ContactView _view = null!;
    private MatchSnapshot _previous = null!;
    private MatchSnapshot _current = null!;
    private MoveIntent _heldInput;
    private PendingContact? _pendingContact;
    private BallIntent _pendingBall;
    private ContactIntent _lastContact;
    private CommandRejection _rejection;
    private PlayerId? _explicitTarget;
    private PlayerId? _protectPlayer;
    private int _bindingIndex;
    private string _message = string.Empty;
    private bool _checkMode;
    private bool _protectHeld;

    internal ContactSetup Setup => _setup;
    internal ContactOptions Resolved => _resolved;
    internal MatchSnapshot Current => _current;
    internal MatchSnapshot Previous => _previous;
    internal IReadOnlyDictionary<PlayerId, PracticeMotion> Motions => _motions;
    internal IReadOnlyList<ContactBinding> Bindings => _bindings;
    internal ContactBinding? CurrentBinding => _bindings.Count == 0 ? null : _bindings[_bindingIndex];
    internal PlayerId? ExplicitTarget => _explicitTarget;
    internal CommandRejection LastRejection => _rejection;
    internal bool Paused => _driver.Paused;
    internal ContactView View => _view;
    internal PlayerId? ProtectPlayer => _protectPlayer;
    internal ContactIntent LastContactIntent => _lastContact;
    internal bool ProtectHeld => _protectHeld;
    internal string Message => _message;

    public override void _Ready()
    {
        SetProcess(false);
        string[] args = OS.GetCmdlineUserArgs();
        if (args.Contains("--practice-check", StringComparer.Ordinal) ||
            args.Contains("--m1-check", StringComparer.Ordinal) ||
            args.Contains("--passing", StringComparer.Ordinal) ||
            args.Contains("--passing-check", StringComparer.Ordinal))
        {
            GD.PushError("Contact mode cannot be combined with the M0, M1 or M2 check modes.");
            GetTree().Quit(2);
            return;
        }

        if (args.Contains("--content", StringComparer.Ordinal))
        {
            GD.PushError("Contact mode does not use --content; launch it without an authored movement pack.");
            GetTree().Quit(2);
            return;
        }

        _checkMode = args.Contains("--contact-check", StringComparer.Ordinal);
        try
        {
            _setup = ContactOptionsParser.Parse(args);
            ResetDrill();
        }
        catch (ArgumentException error)
        {
            GD.PushError($"Could not initialize contact practice: {error.Message}");
            GetTree().Quit(2);
            return;
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException)
        {
            GD.PushError($"Contact authority is unavailable: {error.Message}");
            GetTree().Quit(2);
            return;
        }

        AddChild(PracticeField.Create(Host.Configuration.Field, Host.Configuration.PracticeRunoffMeters));
        _view = new ContactView(this, _current, Host.Configuration, _resolved, _setup.Debug, _bindings,
            HomeUniform, AwayUniform);
        _view.SelectDriven(CurrentBinding?.Player);
        _view.UpdateMotion(_motions, _driver.Paused, snap: true);
        Present();
        if (_checkMode)
        {
            CallDeferred(nameof(RunChecks));
            return;
        }

        SetProcess(true);
    }

    public override void _ExitTree() => _authority?.Dispose();

    public override void _Process(double delta)
    {
        _protectHeld = ReadProtectHeld();
        if (!_protectHeld && _protectPlayer is not null)
        {
            _protectPlayer = null;
        }

        _heldInput = ReadMovement();
        _driver.AdvanceFrame(delta, SubmitHeldInput, Commit);
        Present(delta);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_checkMode || !IsProcessing() || ContactControls.CommandFor(@event) is not { } command)
        {
            return;
        }

        Apply(command);
        GetViewport().SetInputAsHandled();
        Present();
    }

    internal void ApplyForCheck(ContactCommand command) => Apply(command);

    private void ResetDrill()
    {
        MatchRunner runner = ContactDrill.Create(_setup.Options);
        _authority?.Dispose();
        _authority = runner;
        _resolved = ContactDrill.Resolve(_setup.Options);
        _driver = new PracticeDriver(runner);
        _controller = new ContactController(runner);
        _previous = _current = runner.Snapshot;
        _pendingContact = null;
        _pendingBall = default;
        _lastContact = default;
        _rejection = CommandRejection.None;
        _message = string.Empty;
        _protectPlayer = null;
        _protectHeld = false;
        _bindings = ContactRoles.Bindings(_resolved, _current);
        if (_bindings.Count == 0)
        {
            throw new InvalidOperationException("The contact drill published no controllable participant.");
        }

        _bindingIndex = 0;
        _explicitTarget = NearestOpponent(_bindings[0].Player);
        RefreshMotion(snap: true);
        _view?.Reset(_current, _resolved, _bindings);
        _view?.SelectDriven(_bindings[0].Player);
        _view?.SetPaused(_driver.Paused);
    }

    private void RefreshMotion(bool snap)
    {
        _motions.Clear();
        for (int index = 0; index < _current.Players.Count; index++)
        {
            PlayerSnapshot current = _current.Players[index];
            PlayerSnapshot previous = index < _previous.Players.Count ? _previous.Players[index] : current;
            _motions[current.PlayerId] = PracticeMotion.From(previous, current, Host.Configuration.StepSeconds,
                ContactRoles.PhysicalFor(_resolved, current.PlayerId));
        }

        _view?.UpdateMotion(_motions, _driver.Paused, snap);
    }

    private void Commit(StepResult result)
    {
        _previous = _current;
        _current = result.Snapshot;
        if (_protectPlayer is { } protect &&
            (BallOwner != protect || !_protectHeld))
        {
            _protectPlayer = null;
        }

        RefreshMotion(snap: false);
        _view?.Commit(result, _previous, _motions, _protectPlayer);
    }

    private void Present(double delta = 0)
    {
        _view.Present(_previous, _current, _driver.PoseAlpha, _motions, _driver.Paused,
            CurrentBinding?.Player, _explicitTarget, _protectPlayer, _rejection, _message, _lastContact);
        _view.TrackCamera(delta, CameraDistanceMeters, CameraPitchDegrees, _driver.Paused);
    }

    private MoveIntent ReadMovement()
    {
        float deadzone = float.IsFinite(ControllerDeadzone)
            ? Mathf.Clamp(ControllerDeadzone, 0, 0.95f)
            : PracticeInput.DefaultStickDeadzone;
        return PracticeInput.Read(_view.CameraBasis, locomotion: true, deadzone);
    }

    private static bool ReadProtectHeld()
    {
        bool held = Input.IsPhysicalKeyPressed(Key.X);
        var devices = Input.GetConnectedJoypads();
        if (devices.Count > 0)
        {
            held |= Input.IsJoyButtonPressed(devices[0], JoyButton.DpadLeft);
        }

        return held;
    }

    private void SubmitHeldInput()
    {
        if (RepEnded || CurrentBinding is not { } binding)
        {
            return;
        }

        if (_protectPlayer is { } protect &&
            (!_protectHeld || protect != binding.Player || BallOwner != protect))
        {
            _protectPlayer = null;
        }

        ContactIntent contact = default;
        if (_pendingContact is { } pending)
        {
            if (pending.Controller == binding.Controller && pending.Player == binding.Player)
            {
                contact = pending.Intent;
            }
            else
            {
                _pendingContact = null;
            }
        }

        if (contact.Kind == ContactActionKind.None && _protectHeld && BallOwner == binding.Player)
        {
            contact = ContactIntent.ProtectBall();
        }

        BallIntent ball = _pendingBall;
        CommandReceipt receipt = _controller.Submit(binding.Controller, binding.Player, _heldInput, contact, ball);
        if (receipt.IsScheduled)
        {
            if (contact.Kind == ContactActionKind.ProtectBall)
            {
                _protectPlayer = binding.Player;
            }

            if (contact.Kind != ContactActionKind.None)
            {
                _lastContact = contact;
            }

            if (ball.Kind != BallActionKind.None)
            {
                _pendingBall = default;
                _message = $"Pass queued to P{ball.Receiver?.Value}";
            }
            else if (contact.Kind != ContactActionKind.None)
            {
                _message = Describe(contact);
            }

            _pendingContact = null;
        }
        else
        {
            _pendingContact = null;
            _pendingBall = default;
            _message = $"Input rejected ({receipt.Rejection})";
        }

        _rejection = receipt.Rejection;
    }

    private void Apply(ContactCommand command)
    {
        switch (command)
        {
            case ContactCommand.Tackle:
                QueueContact(ContactActionKind.Tackle);
                break;
            case ContactCommand.Block:
                QueueContact(ContactActionKind.Block);
                break;
            case ContactCommand.Shed:
                QueueContact(ContactActionKind.Shed);
                break;
            case ContactCommand.ProtectBall:
                _protectHeld = true;
                QueueContact(ContactActionKind.ProtectBall);
                break;
            case ContactCommand.Recover:
                QueueContact(ContactActionKind.Recover);
                break;
            case ContactCommand.PassBall:
                QueuePass();
                break;
            case ContactCommand.Primary:
                if (IsContestedQuarterbackWithBall())
                {
                    QueuePass();
                }
                else
                {
                    QueueContact(ContactActionKind.Block);
                }

                break;
            case ContactCommand.SwitchController:
                SwitchController();
                break;
            case ContactCommand.CycleTarget:
                CycleTarget();
                break;
            case ContactCommand.Reset:
                ResetDrill();
                _message = "Reset";
                break;
            case ContactCommand.Camera:
                _view.CycleCamera();
                break;
            case ContactCommand.Debug:
                _view.CycleDebug();
                break;
            case ContactCommand.Model:
                _view.ToggleModel();
                break;
            case ContactCommand.Pause:
                _driver.TogglePause();
                _view.SetPaused(_driver.Paused);
                break;
            case ContactCommand.Step:
                StepWhilePaused();
                break;
            default:
                break;
        }
    }

    private void QueueContact(ContactActionKind kind)
    {
        if (RepEnded)
        {
            _message = "The repetition has ended; R rebuilds it.";
            return;
        }

        if (CurrentBinding is not { } binding)
        {
            return;
        }

        if (!TryBuildContact(binding, kind, out ContactIntent intent, out string reason))
        {
            _message = reason;
            return;
        }

        _pendingContact = new PendingContact(binding.Controller, binding.Player, intent);
        _message = reason;
    }

    private bool TryBuildContact(ContactBinding binding, ContactActionKind kind, out ContactIntent intent,
        out string message)
    {
        intent = default;
        message = string.Empty;
        BallSnapshot? ball = _current.Passing?.Ball;
        PlayerSnapshot? self = Find(binding.Player);
        if (self is null)
        {
            message = "The driven player is not in the committed roster.";
            return false;
        }

        switch (kind)
        {
            case ContactActionKind.Tackle:
                if (ball is not { Phase: BallPhase.Possessed or BallPhase.Preparing, Owner: { } tackleOwner })
                {
                    message = "Tackle needs a possessed or preparing ball.";
                    return false;
                }

                if (tackleOwner == binding.Player)
                {
                    message = "The ball carrier cannot tackle.";
                    return false;
                }

                if (Find(tackleOwner) is { } ownerPose && ownerPose.TeamId == self.TeamId)
                {
                    message = "Only an opponent may tackle the carrier.";
                    return false;
                }

                intent = ContactIntent.Tackle();
                message = "Tackle queued";
                return true;

            case ContactActionKind.Block:
                if (ball?.Owner is not { } blockOwner)
                {
                    message = "Block needs a possessed ball.";
                    return false;
                }

                if (blockOwner == binding.Player)
                {
                    message = "The carrier protects the ball; use ProtectBall instead of Block.";
                    return false;
                }

                if (ResolveBlockTarget(binding.Player) is not { } target)
                {
                    message = "No cross-team block target is available.";
                    return false;
                }

                intent = ContactIntent.Block(target);
                message = $"Block queued at P{target.Value}";
                return true;

            case ContactActionKind.Shed:
                if (!IsEngagedDefender(binding.Player))
                {
                    message = "Shed needs an active engagement.";
                    return false;
                }

                intent = ContactIntent.Shed();
                message = "Shed queued";
                return true;

            case ContactActionKind.ProtectBall:
                if (ball?.Owner != binding.Player)
                {
                    message = "ProtectBall is only available to the ball carrier.";
                    return false;
                }

                intent = ContactIntent.ProtectBall();
                message = "Protect ball";
                return true;

            case ContactActionKind.Recover:
                if (ball is not { Phase: BallPhase.Loose or BallPhase.Grounded })
                {
                    message = "Recover needs a loose or grounded ball.";
                    return false;
                }

                intent = ContactIntent.Recover();
                message = "Recover queued";
                return true;

            default:
                message = "No contact action.";
                return false;
        }
    }

    private void QueuePass()
    {
        if (RepEnded)
        {
            _message = "The repetition has ended; R rebuilds it.";
            return;
        }

        if (_setup.Options.Drill != ContactDrillKind.ContestedPassing)
        {
            _message = "Passing is only available in the contested drill.";
            return;
        }

        if (CurrentBinding is not { } binding || binding.Player != ContactDrill.CarrierId)
        {
            _message = "Only controller 1's quarterback may throw in the contested drill.";
            return;
        }

        if (_current.Passing?.Ball is not { Phase: BallPhase.Possessed, Owner: { } owner } ||
            owner != ContactDrill.CarrierId)
        {
            _message = "The quarterback does not have a possessed ball.";
            return;
        }

        PlayerId receiver = ContestedReceiver();
        _pendingBall = new BallIntent(BallActionKind.Pass, receiver, PassStyle.Touch);
        _message = $"Pass queued to P{receiver.Value}";
    }

    private bool IsContestedQuarterbackWithBall() =>
        _setup.Options.Drill == ContactDrillKind.ContestedPassing &&
        CurrentBinding?.Player == ContactDrill.CarrierId &&
        _current.Passing?.Ball is { Phase: BallPhase.Possessed, Owner: { } owner } &&
        owner == ContactDrill.CarrierId;

    private PlayerId ContestedReceiver()
    {
        foreach (PlayerSnapshot player in _current.Players)
        {
            if (player.PlayerId != ContactDrill.CarrierId && player.TeamId == new TeamId(1))
            {
                return player.PlayerId;
            }
        }

        return new PlayerId(2);
    }

    private void SwitchController()
    {
        if (_bindings.Count <= 1)
        {
            _message = "Only one controller is bound in this drill.";
            return;
        }

        _bindingIndex = (_bindingIndex + 1) % _bindings.Count;
        _pendingContact = null;
        _pendingBall = default;
        _protectPlayer = null;
        ContactBinding binding = _bindings[_bindingIndex];
        _explicitTarget = NearestOpponent(binding.Player);
        _view?.SelectDriven(binding.Player);
        _message = $"Driving {binding.Label} · controller {binding.Controller.Value}";
    }

    private void CycleTarget()
    {
        if (CurrentBinding is not { } binding)
        {
            return;
        }

        IReadOnlyList<PlayerId> opponents = ContactRoles.Opponents(_current, binding.Player);
        if (opponents.Count == 0)
        {
            _explicitTarget = null;
            _message = "No cross-team target is available.";
            return;
        }

        int index = -1;
        for (int candidate = 0; candidate < opponents.Count; candidate++)
        {
            if (opponents[candidate] == _explicitTarget)
            {
                index = candidate;
                break;
            }
        }

        PlayerId target = opponents[(index + 1) % opponents.Count];
        _explicitTarget = target;
        _message = $"Block target P{target.Value}";
    }

    private void StepWhilePaused()
    {
        _heldInput = ReadMovement();
        _protectHeld = ReadProtectHeld();
        if (_driver.StepWhilePaused(SubmitHeldInput) is { } step)
        {
            Commit(step);
        }
    }

    private PlayerId? ResolveBlockTarget(PlayerId blocker)
    {
        foreach (EngagementSnapshot engagement in _current.Contact?.Engagements ??
                     Array.Empty<EngagementSnapshot>())
        {
            if (engagement.Blocker == blocker)
            {
                return engagement.Defender;
            }
        }

        if (_explicitTarget is { } explicitTarget && IsOpponent(blocker, explicitTarget))
        {
            return explicitTarget;
        }

        return NearestOpponent(blocker);
    }

    private PlayerId? NearestOpponent(PlayerId player)
    {
        PlayerSnapshot? self = Find(player);
        if (self is null)
        {
            return null;
        }

        PlayerId? best = null;
        float bestDistance = float.MaxValue;
        foreach (PlayerSnapshot candidate in _current.Players)
        {
            if (candidate.TeamId == self.TeamId)
            {
                continue;
            }

            float distance = (candidate.PositionMeters - self.PositionMeters).LengthSquared();
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = candidate.PlayerId;
            }
        }

        return best;
    }

    private bool IsOpponent(PlayerId player, PlayerId other)
    {
        PlayerSnapshot? self = Find(player);
        PlayerSnapshot? target = Find(other);
        return self is not null && target is not null && self.TeamId != target.TeamId;
    }

    private bool IsEngagedDefender(PlayerId player)
    {
        foreach (EngagementSnapshot engagement in _current.Contact?.Engagements ??
                     Array.Empty<EngagementSnapshot>())
        {
            if (engagement.Defender == player)
            {
                return true;
            }
        }

        return false;
    }

    private PlayerSnapshot? Find(PlayerId player) =>
        _current.Players.FirstOrDefault(candidate => candidate.PlayerId == player);

    private PlayerId? BallOwner => _current.Passing?.Ball.Owner;

    private bool RepEnded => _current.Contact?.Diagnostics?.RepState == ContactRepState.Ended;

    private static string Describe(ContactIntent intent) => intent.Kind switch
    {
        ContactActionKind.Tackle => "Tackle queued",
        ContactActionKind.Block => $"Block queued at P{intent.Target?.Value}",
        ContactActionKind.Shed => "Shed queued",
        ContactActionKind.ProtectBall => "Protect ball",
        ContactActionKind.Recover => "Recover queued",
        _ => string.Empty
    };

    private void RunChecks()
    {
        try
        {
            ContactChecks.Run(this, _view, _setup, _resolved, _bindings);
            GD.Print($"OPENGRIDIRON_CONTACT_CHECK_OK contact_rigs={_view.ContactRigCount} drills=4 asset=True");
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private IMatchHost Host => _driver.Host;
}
