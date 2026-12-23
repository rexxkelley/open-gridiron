// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// Defenders a block, or a runner's shoulder, has put on the ground. The simulation says who goes down, how he slides and when he is back; the
/// same articulated body that finishes tackles shows the fall, and an ordinary rise brings him back onto his root.
/// </summary>
internal sealed partial class ContactView
{
    // He is on his way up well before the simulation lets him play again.
    private const float FlooredRiseSeconds = 0.82f;
    private const float FlooredRiseSpeed = 1.12f;

    private readonly List<FlooredMan> _floored = [];

    private sealed class FlooredMan(ContactActor actor, TackleFollowThrough fall)
    {
        public ContactActor Actor => actor;
        public TackleFollowThrough Fall => fall;
        public float Age;
    }

    /// <summary>Runs on each committed tick, before the line decides who is still fighting whom.</summary>
    private void UpdateFloored()
    {
        IReadOnlyList<PlayerContactSnapshot>? before = _previous.Contact?.Players;
        for (int i = 0; before is not null && i < _contacts.Length && i < before.Count; i++)
        {
            if (_contacts[i].Status == ContactStatus.Floored && before[i].Status != ContactStatus.Floored &&
                _rosterActors[i] is { OnGround: false, InTackle: false } actor)
            {
                Floor(actor);
            }
        }
    }

    private void Floor(ContactActor actor)
    {
        if (OwnFall(actor.PlayerId) || PoseFor(_current, actor.PlayerId) is not { } pose)
        {
            return;
        }

        LinePair? block = null;
        foreach (LinePair pair in _linePairs)
        {
            block = pair.Defender == actor.PlayerId && !pair.Escaped ? pair : block;
        }

        ContactActor? blocker = block is null
            ? NearestOpponent(pose, 1.6f) is { } near ? ActorFor(near) : null
            : ActorFor(block.Blocker);
        if (block is not null)
        {
            _linePairs.Remove(block);
        }

        // The committed knockback is the way he goes.
        TackleFacts facts = TackleFollowThrough.FactsFor(actor, pose, null, null,
            TackleSelection.Seed(_current, blocker?.PlayerId ?? actor.PlayerId, actor.PlayerId));
        actor.SetLinePose(null);
        var fall = new TackleFollowThrough(actor, null, facts, null, live: false, PresentTackleImpact, _tackling);
        fall.Fall = FallOf(actor);
        fall.TakeDown();
        _floored.Add(new FlooredMan(actor, fall));
        if (blocker is not null && fall.Fall is null && !Acting(blocker))
        {
            blocker.PlayLineAction("BlockFinish", 0.07f, interrupt: true);
        }
    }

    private void AdvanceFloored(float seconds)
    {
        for (int i = _floored.Count - 1; i >= 0; i--)
        {
            FlooredMan man = _floored[i];
            if (!man.Actor.InPhysicsTackle)
            {
                // Somebody else already got him up, which is what the after-play does at the whistle.
                _floored.RemoveAt(i);
                continue;
            }

            man.Age += seconds;
            man.Fall.Advance(seconds);
            if (man.Age >= FlooredRiseSeconds && !_repEnded)
            {
                (Vector3 offset, Vector3 facing) = man.Actor.RestingBody();
                man.Actor.BeginGetUp(FlooredRiseSpeed);
                man.Actor.RiseFrom(offset, facing);
                _floored.RemoveAt(i);
            }
        }
    }
}
