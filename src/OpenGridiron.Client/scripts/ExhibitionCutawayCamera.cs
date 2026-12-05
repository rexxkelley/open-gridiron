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
    // Lens bearings from the carrier's running line, in degrees (0 = straight ahead, 90 = square to the sideline).
    // The default sits ahead and toward the middle; alternatives stay in front so the carrier's face is in shot.
    private static readonly float[] Bearings = [61.2f, 47f, 74f, 34f, 84f];
    private const float LensClearanceMeters = 1.1f;
    private const float SubjectGroupMeters = 1.3f;

    private readonly Camera3D _camera;
    private readonly CameraAttributesPractical _lens;
    private Camera3D? _returnTo;
    private float _elapsed = ShotSeconds;
    private int _alongSign = 1;
    private float _bearing = Bearings[0];
    private bool _aimed;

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

    /// <summary>True until the first framed frame of a shot, when the lens bearing is chosen against nearby bodies.</summary>
    public bool NeedsAim => Active && !_aimed;
    internal float BearingForCheck => _bearing;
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
        _bearing = Bearings[0];
        _aimed = false;
        Count++;
        return true;
    }

    /// <summary>
    /// Frames the subject and keeps this camera current while the shot runs. Returns false once it is over (or the
    /// subject is gone), after giving the screen back to <paramref name="returnTo"/>.
    /// </summary>
    /// <param name="obstacles">Players and officials near the play; read on the shot's first frame only.</param>
    public bool Present(Vector3? subjectPosition, double delta, Camera3D returnTo, IReadOnlyList<Vector3>? obstacles = null)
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

        if (!_aimed)
        {
            // Chosen once so the shot never swings: the first bearing whose lens and sight line keep clear of every
            // other body, so an official or a pursuing player never fills the frame or sits inside the lens.
            _bearing = ChooseBearing(subject, _alongSign, obstacles);
            _aimed = true;
        }

        float progress = _elapsed / ShotSeconds;
        _camera.GlobalTransform = Frame(subject, _alongSign, progress, _bearing);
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
    public static Transform3D Frame(Vector3 subject, int alongSign, float progress, float bearingDegrees = 61.2f)
    {
        Vector3 position = LensPosition(subject, alongSign, Distance(progress), bearingDegrees);
        return new Transform3D(Basis.Identity, position).LookingAt(new Vector3(subject.X, 1.05f, subject.Z), Vector3.Up);
    }

    /// <summary>
    /// The first bearing (in preference order) whose lens, at both ends of the push-in, keeps
    /// <see cref="LensClearanceMeters"/> from every body and whose sight line passes clear of bodies outside the
    /// carrier's own group; otherwise the clearest bearing.
    /// </summary>
    public static float ChooseBearing(Vector3 subject, int alongSign, IReadOnlyList<Vector3>? obstacles)
    {
        if (obstacles is not { Count: > 0 })
        {
            return Bearings[0];
        }

        float best = Bearings[0];
        float bestClearance = float.NegativeInfinity;
        foreach (float bearing in Bearings)
        {
            float clearance = MathF.Min(
                Clearance(subject, LensPosition(subject, alongSign, StartDistance, bearing), obstacles),
                Clearance(subject, LensPosition(subject, alongSign, EndDistance, bearing), obstacles));
            if (clearance >= LensClearanceMeters)
            {
                return bearing;
            }

            if (clearance > bestClearance)
            {
                bestClearance = clearance;
                best = bearing;
            }
        }

        return best;
    }

    /// <summary>Smallest ground distance from any body to the lens, or to the sight line for bodies away from the carrier.</summary>
    public static float Clearance(Vector3 subject, Vector3 lens, IReadOnlyList<Vector3> obstacles)
    {
        var s = new Vector2(subject.X, subject.Z);
        var e = new Vector2(lens.X, lens.Z);
        float min = float.PositiveInfinity;
        foreach (Vector3 obstacle in obstacles)
        {
            var p = new Vector2(obstacle.X, obstacle.Z);
            float toSubject = p.DistanceTo(s);
            if (toSubject < 0.35f)
            {
                continue; // the carrier
            }

            float clear = p.DistanceTo(e);
            if (toSubject > SubjectGroupMeters)
            {
                clear = MathF.Min(clear, Geometry2D.GetClosestPointToSegment(p, e, s).DistanceTo(p));
            }

            min = MathF.Min(min, clear);
        }

        return min;
    }

    private static float Distance(float progress) =>
        Mathf.Lerp(StartDistance, EndDistance, ExhibitionHuddleTransition.Ease(Math.Clamp(progress, 0f, 1f)));

    private static Vector3 LensPosition(Vector3 subject, int alongSign, float distance, float bearingDegrees)
    {
        float side = subject.Z > 0 ? -1f : 1f;
        float radians = Mathf.DegToRad(bearingDegrees);
        var away = new Vector3(MathF.Cos(radians) * (alongSign < 0 ? -1 : 1), 0, MathF.Sin(radians) * side);
        return new Vector3(subject.X, 0, subject.Z) + away * distance + Vector3.Up * Height;
    }
}
