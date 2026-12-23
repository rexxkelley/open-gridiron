// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// Two men doing something together after the whistle. <see cref="AfterPlayChoreography"/> has put them about the right
/// distance apart and started both on one tick; this closes what is left of it and brings their hands together.
/// </summary>
internal sealed partial class ContactView
{
    private readonly List<Together> _together = [];

    private sealed record Together(ContactActor One, ContactActor Two, string Family, string First, string Second)
    {
        public bool Over { get; set; }
    }

    /// <summary>How the man is lying, for whoever is going to help him up: Prone, Seated or Kneeling.</summary>
    public static string LiesHow(ContactActor actor) => actor.RiseClip switch
    {
        "GetUpKneeling" => "Kneeling",
        "GetUpSupine" or "GetUpSeated" => "Seated",
        _ => "Prone"
    };

    /// <summary>Starts a pair. The first man of a help-up is the helper, and the second is still on the ground.</summary>
    public void StartTogether(PlayerId first, PlayerId second, string family, float pace)
    {
        if (ActorFor(first) is not { OnGround: false } one || ActorFor(second) is not { } two || !one.HasRig)
        {
            BeginGetUp(second, AfterPlayChoreography.GetUpPlaybackScale);
            return;
        }

        bool helps = family.StartsWith("TeammateHelpUp", StringComparison.Ordinal);
        string ours = family + (helps ? "Helper" : "First"), his = family + (helps ? "Helped" : "Second");
        if (helps)
        {
            // The hand that is offered is his right one; the ball goes in the other.
            two.BallInLeftArm = true;
            BeginGetUp(second, pace, his);
            one.PlayBodyClip(ours, 0f, 0.16f, pace);
        }
        else if (family == "TeammateShoulderBump")
        {
            one.PlayBodyClip(ours, 0f, 0.14f, pace);
            two.PlayBodyClip(his, 0f, 0.14f, pace);
        }
        else
        {
            one.PlayLayer(ours, LayerMask.Upper, 0f, 0.14f, 0.24f, pace);
            two.PlayLayer(his, two.CarriesInRight ? LayerMask.Upper.WithoutArm(left: false) : LayerMask.Upper, 0f, 0.14f, 0.24f, pace);
        }

        _together.RemoveAll(pair => pair.One == one || pair.Two == one || pair.One == two || pair.Two == two);
        _together.Add(new Together(one, two, family, ours, his));
    }

    private static float ClockOf(ContactActor actor, string clip) =>
        actor.LayerClip == clip ? actor.Layer!.Time : actor.PlayingClip == clip ? actor.ClipSeconds : -1f;

    /// <summary>Each frame: facing one another, the authored distance apart, palms together while the clip says so.</summary>
    private bool PresentTogether(ContactActor actor)
    {
        foreach (Together pair in _together)
        {
            if (pair.Over || pair.One != actor && pair.Two != actor)
            {
                continue;
            }

            float clock = ClockOf(pair.One, pair.First);
            if (clock < 0f || ClockOf(pair.Two, pair.Second) < 0f)
            {
                pair.Over = true;
                pair.One.Hands?.SetCatch(null, default, 0f, 0f);
                pair.Two.Hands?.SetCatch(null, default, 0f, 0f);
                return false;
            }

            ContactActor other = pair.One == actor ? pair.Two : pair.One;
            Vector3 apart = TackleSelection.Flat(actor.Root.GlobalPosition - other.Root.GlobalPosition);
            float distance = MathF.Max(apart.Length(), 0.05f), gap = AfterPlayChoreography.Meetings[pair.Family] * 0.5f * (actor.Height + other.Height) / 1.914f;
            float contact = ClipMarkers.Seconds(pair.First, "Contact", 0.3f);
            float release = ClipMarkers.Seconds(pair.First, "Release", contact + 0.06f);
            float near = Mathf.SmoothStep(contact - 0.28f, contact - 0.04f, clock) * (1f - Mathf.SmoothStep(release + 0.1f, release + 0.5f, clock));
            actor.SetVisualYawTarget(0f);
            // Near enough to reach is near enough: nobody is dragged across the field for it.
            float off = Mathf.Clamp(gap - distance, -0.8f, 0.8f) * 0.5f * near;
            actor.SetEngagementPose(VisualYawOffsetToward(actor, other.Root.GlobalPosition, 0.9f) * near, 0f, apart / distance * off, 2.2f);
            bool helps = pair.Family.StartsWith("TeammateHelpUp", StringComparison.Ordinal);
            bool palms = helps || pair.Family is "TeammateHandSlap" or "TeammateLowFive" or "TeammateHighFive";
            float hold = palms && distance < gap + 0.5f
                ? Mathf.SmoothStep(contact - 0.12f, contact - 0.01f, clock) * (1f - Mathf.SmoothStep(release, release + 0.12f, clock)) : 0f;
            if (hold > 0f && pair.One.Hands is { } mine && pair.Two.Hands is { } his)
            {
                Vector3 between = mine.Palm(true).Lerp(his.Palm(true), 0.5f);
                actor.Hands?.SetCatch(between, (other.Root.GlobalPosition - actor.Root.GlobalPosition).Normalized(), 0f, hold);
            }
            else
            {
                actor.Hands?.SetCatch(null, default, 0f, 0f);
            }

            return true;
        }

        return false;
    }
}
