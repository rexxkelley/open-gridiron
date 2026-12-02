// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// GF-15: after a score, a turnover or a long gain, a brief low field-level shot on the ball carrier with its own
/// shallow depth of field. It runs inside the existing whistle and after-play beat (shorter than the shortest one),
/// so it adds no time between plays, then hands back to the follow camera and the huddle glide. Presentation only.
/// </summary>
internal sealed partial class ExhibitionCutawayCamera : Node3D
{
    public const float MinimumGainYards = 20f;
    public const float ShotSeconds = 1.5f;
    public const float FieldOfViewDegrees = 36f;
    private const float StartDistance = 7.2f;
    private const float EndDistance = 5.6f;
    private const float Height = 1.25f;

    private readonly Camera3D _camera;
    private readonly CameraAttributesPractical _lens;
    private Camera3D? _returnTo;
    private float _elapsed = ShotSeconds;
    private int _alongSign = 1;

    public ExhibitionCutawayCamera()
    {
        Name = "CutawayCamera";
        // Camera attributes override the stadium's broadcast lens only while this camera is current.
        _lens = new CameraAttributesPractical
        {
            DofBlurFarEnabled = true,
            DofBlurFarTransition = 9f,
            DofBlurAmount = 0.12f
        };
        _camera = new Camera3D { Name = "CutawayLens", Fov = FieldOfViewDegrees, Far = 2000f, Attributes = _lens };
        AddChild(_camera);
    }

    public PlayerId? Subject { get; private set; }
    public bool Active => _elapsed < ShotSeconds;
    public int Count { get; private set; }
    internal Camera3D CameraForCheck => _camera;

    /// <summary>Scores, turnovers and gains of <see cref="MinimumGainYards"/> or more. Routine plays never cut away.</summary>
    public static bool IsSignificant(AfterPlayOutcome outcome, bool possessionChanged, float yardsGained) =>
        outcome is AfterPlayOutcome.Touchdown or AfterPlayOutcome.Safety || possessionChanged ||
        yardsGained >= MinimumGainYards;

    /// <summary>Arms a cutaway for a significant play. <paramref name="alongSign"/> is the carrier's running direction.</summary>
    public bool TryBegin(AfterPlayOutcome outcome, bool possessionChanged, float yardsGained, PlayerId? subject, int alongSign)
    {
        End();
        if (subject is null || !IsSignificant(outcome, possessionChanged, yardsGained))
        {
            return false;
        }

        Subject = subject;
        _alongSign = alongSign < 0 ? -1 : 1;
        _elapsed = 0;
        Count++;
        return true;
    }

    /// <summary>
    /// Frames the subject and keeps this camera current while the shot runs. Returns false once it is over (or the
    /// subject is gone), after giving the screen back to <paramref name="returnTo"/>.
    /// </summary>
    public bool Present(Vector3? subjectPosition, double delta, Camera3D returnTo)
    {
        if (!Active)
        {
            return false;
        }

        _returnTo = returnTo;
        _elapsed += (float)delta;
        if (!Active || subjectPosition is not { } subject)
        {
            End();
            return false;
        }

        float progress = _elapsed / ShotSeconds;
        _camera.GlobalTransform = Frame(subject, _alongSign, progress);
        _lens.DofBlurFarDistance = _camera.GlobalPosition.DistanceTo(subject) + 2.5f;
        if (!_camera.Current)
        {
            _camera.MakeCurrent();
        }

        return true;
    }

    /// <summary>Stops the shot and, if it still owns the screen, hands it back.</summary>
    public void End()
    {
        _elapsed = ShotSeconds;
        Subject = null;
        if (_camera.Current && _returnTo is not null && IsInstanceValid(_returnTo))
        {
            _returnTo.MakeCurrent();
        }

        _returnTo = null;
    }

    /// <summary>
    /// Low lens ahead of the carrier and toward the middle of the field, so the sideline and stands sit behind
    /// him and the camera never lands among the bench figures. Pushes in slowly over the shot.
    /// </summary>
    public static Transform3D Frame(Vector3 subject, int alongSign, float progress)
    {
        float side = subject.Z > 0 ? -1f : 1f;
        Vector3 away = new Vector3(0.55f * alongSign, 0, side).Normalized();
        float distance = Mathf.Lerp(StartDistance, EndDistance, ExhibitionHuddleTransition.Ease(Math.Clamp(progress, 0f, 1f)));
        Vector3 position = new Vector3(subject.X, 0, subject.Z) + away * distance + Vector3.Up * Height;
        return new Transform3D(Basis.Identity, position).LookingAt(new Vector3(subject.X, 1.05f, subject.Z), Vector3.Up);
    }
}
