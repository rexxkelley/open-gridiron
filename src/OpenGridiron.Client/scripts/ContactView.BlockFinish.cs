// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// The end of a block, written for both men at once (paired.py). The simulation says who has lost it, which way he goes and
/// when he is off his feet; both halves start on that tick and run on its clock. When he goes, his body is the solver's from
/// the pose and the motion it was last drawn in, and the winner's legs are his own again.
/// </summary>
internal sealed partial class ContactView
{
    private readonly List<BlockEnding> _endings = [];

    private sealed class BlockEnding(BlockFinishSnapshot finish, ContactActor winner, ContactActor loser, string wins, string loses)
    {
        public BlockFinishSnapshot Finish => finish;
        public ContactActor Winner => winner;
        public ContactActor Loser => loser;
        public string Wins => wins;
        public string Loses => loses;
        /// <summary>Another blocker on the same man, who shares his fall but not his own half of it.</summary>
        public bool Assists;
        public bool Over;
        public float Since;
    }

    private BlockEnding? EndingOf(ContactActor actor)
    {
        foreach (BlockEnding ending in _endings)
        {
            if (ending.Winner == actor || ending.Loser == actor)
            {
                return ending;
            }
        }

        return null;
    }

    /// <summary>Runs on each committed tick, before anybody is put on the ground: whose time has come.</summary>
    private void EndBlockFinishes()
    {
        IReadOnlyList<EngagementSnapshot> committed = _current.Contact?.Engagements ?? [];
        for (int i = _endings.Count - 1; i >= 0; i--)
        {
            BlockEnding ending = _endings[i];
            if (ending.Over)
            {
                ending.Since += LineTick;
                if (ending.Since > 0.75f || ending.Loser.PlayingClip != ending.Loses)
                {
                    _endings.RemoveAt(i);
                }

                continue;
            }

            bool going = false;
            for (int k = 0; k < committed.Count; k++)
            {
                going |= Matches(committed[k], ending);
            }

            if (!going)
            {
                Conclude(ending);
            }
        }
    }

    /// <summary>Once the pairs of this tick are known: the blocks that have just been won.</summary>
    private void BeginBlockFinishes()
    {
        IReadOnlyList<EngagementSnapshot> committed = _current.Contact?.Engagements ?? [];
        for (int i = 0; i < committed.Count; i++)
        {
            if (committed[i].Finish is { } finish && !_endings.Exists(known => !known.Over && Matches(committed[i], known)))
            {
                BeginEnding(committed[i], finish);
            }
        }
    }

    /// <summary>A second blocker has no finish of his own; his ends with the man they share.</summary>
    private static bool Matches(EngagementSnapshot now, BlockEnding known) => now.Finish is { } finish &&
        (finish.DefenderWins ? now.Blocker : now.Defender) == known.Loser.PlayerId &&
        (known.Assists || (finish.DefenderWins ? now.Defender : now.Blocker) == known.Winner.PlayerId);

    private void BeginEnding(EngagementSnapshot block, BlockFinishSnapshot finish)
    {
        if (ActorFor(finish.DefenderWins ? block.Defender : block.Blocker) is not { InTackle: false, OnGround: false } winner ||
            ActorFor(finish.DefenderWins ? block.Blocker : block.Defender) is not { InTackle: false, OnGround: false } loser ||
            !winner.HasClip("PancakeDrive"))
        {
            return;
        }

        // The winner's left is the mirror image: the loser goes to his own right.
        bool left = finish.Side > 0, even = winner.PlayerId.Value % 2 == 0;
        // Near enough square to him that he sees it coming: he goes over backwards, whichever shoulder took it.
        bool squared = MathF.Abs(TackleSelection.SignedAngle(loser.Root.GlobalBasis.Z,
            TackleSelection.Flat(winner.Root.GlobalPosition - loser.Root.GlobalPosition))) < 0.9f;
        (string wins, string loses) = finish.Kind switch
        {
            BlockFinishKind.Leverage => (Sided("PancakeLift", even), Sided("PancakeLiftLoser", even)),
            BlockFinishKind.Sideways => (Sided("PancakeSide", left), Sided("PancakeSideLoser", left)),
            BlockFinishKind.Overextended => (Sided("PancakeSlip", left), Sided("PancakeSlipLoser", left)),
            BlockFinishKind.OpenField => ("PancakeOpen", finish.Side == 0 || squared ? "PancakeOpenLoser" : Sided("PancakeBlindLoser", left)),
            BlockFinishKind.DoubleTeam => (DoubleHalf(block, winner), "PancakeDoubleLoser"),
            BlockFinishKind.BlockerCollapse when _runningBacks.Contains(block.Blocker) && winner.HasClip("BlitzRunsOver") => ("BlitzRunsOver", "RBBlockCollapse"),
            BlockFinishKind.BlockerCollapse => ("BullCollapse", "BullCollapseLoser"),
            BlockFinishKind.BlockerThrown => (Sided("RushThrow", left), Sided("BlockerThrown", left)),
            BlockFinishKind.Both => (Sided("PancakeBoth", even), Sided("PancakeBothLoser", even)),
            _ => ("PancakeDrive", "PancakeDriveLoser")
        };
        var ending = new BlockEnding(finish, winner, loser, wins, loses);
        _endings.Add(ending);
        float at = (_current.Tick.Value - finish.StartedTick.Value) * LineTick;
        float blend = finish.Kind == BlockFinishKind.OpenField ? 0.05f : 0.12f;
        winner.PlayLineAction(wins, blend, interrupt: true, seekSeconds: at);
        loser.PlayLineAction(loses, blend, interrupt: true, seekSeconds: at);
        if (finish.Kind == BlockFinishKind.DoubleTeam)
        {
            foreach (LinePair pair in _linePairs)
            {
                if (pair.Defender == loser.PlayerId && pair.Blocker != winner.PlayerId && !pair.Escaped && ActorFor(pair.Blocker) is { InTackle: false, OnGround: false } second)
                {
                    string half = wins == "PancakeDouble" ? "PancakeDoubleLeft" : "PancakeDouble";
                    _endings.Add(new BlockEnding(finish, second, loser, half, loses) { Assists = true });
                    second.PlayLineAction(half, blend, interrupt: true, seekSeconds: at);
                }
            }
        }
    }

    /// <summary>Which hip of the pair he is on: the base clip has the other blocker on his left.</summary>
    private string DoubleHalf(EngagementSnapshot block, ContactActor winner) => FightOf(block.Blocker) is { } fight &&
        DoubleSide(fight, winner) != ContactAnimationPlan.DoubleTeamDrive ? "PancakeDoubleLeft" : "PancakeDouble";

    /// <summary>The tick they come apart: the winner runs on, and a man who has only been shaken finds his feet.</summary>
    private void Conclude(BlockEnding ending)
    {
        ending.Over = true;
        ContactActor winner = ending.Winner, loser = ending.Loser;
        _linePairs.RemoveAll(pair => pair.Defender == loser.PlayerId || pair.Blocker == loser.PlayerId);
        bool down = ContactStatusFor(loser.PlayerId) == ContactStatus.Floored;
        if (ContactStatusFor(winner.PlayerId) != ContactStatus.Floored && winner.PlayingClip == ending.Wins)
        {
            float at = winner.ClipSeconds;
            winner.EndClip(ending.Wins);
            if (down || ending.Finish.Kind == BlockFinishKind.BlockerThrown)
            {
                winner.PlayLayer(ending.Wins, LayerMask.Upper, at, 0f, 0.24f);
            }
        }

        if (!down && ending is { Assists: false, Finish.Kind: not BlockFinishKind.BlockerThrown } && loser.PlayingClip == ending.Loses)
        {
            // Somebody knocked him out of it before it was done.
            loser.PlayLineAction("BlockerThrown", 0.12f, interrupt: true, seekSeconds: ClipMarkers.Seconds("BlockerThrown", "Down"));
        }
    }

    /// <summary>What he was falling in, for the solver to go on with; null when nobody wrote his fall.</summary>
    private (string Clip, float At)? FallOf(ContactActor actor)
    {
        foreach (BlockEnding ending in _endings)
        {
            string clip = ending.Loser == actor ? ending.Loses : ending.Winner == actor ? ending.Wins : string.Empty;
            if (actor.PlayingClip == clip)
            {
                return (clip, actor.ClipSeconds);
            }
        }

        return null;
    }

    /// <summary>His feet, his bearing and the room between the two of them while it lasts.</summary>
    private bool PoseEnding(ContactActor actor, ref LineMan man)
    {
        if (EndingOf(actor) is not { } ending || ending.Over && ending.Loser != actor)
        {
            return false;
        }

        bool wins = ending.Winner == actor;
        ContactActor other = wins ? ending.Loser : ending.Winner;
        FootworkStyle feet = wins
            ? ending.Finish.Kind is BlockFinishKind.Leverage or BlockFinishKind.Overextended ? FootworkStyle.PassSet : FootworkStyle.Drive
            : ending.Finish.Kind is BlockFinishKind.Overextended or BlockFinishKind.BlockerThrown ? FootworkStyle.Fight : FootworkStyle.Reel;
        man.Posture = null;
        man.Lean = 0f;
        actor.SetLinePose(new LinePose(ContactAnimationPlan.BlockFit, 1f, feet));
        if (ending.Over || ending.Finish.Kind is BlockFinishKind.Overextended)
        {
            man.Yaw = 0f;
            man.Offset = Vector3.Zero;
            return true;
        }

        Vector3 gap = TackleSelection.Flat(other.Root.GlobalPosition - actor.Root.GlobalPosition);
        float distance = MathF.Max(gap.Length(), 0.01f);
        bool faces = wins || ending.Finish.Kind != BlockFinishKind.OpenField;
        man.Yaw = faces ? VisualYawOffsetToward(actor, other.Root.GlobalPosition, 1.5f) : 0f;
        float room = MathF.Max(0f, 0.92f * 0.5f * (actor.Height + other.Height) / 1.914f - distance);
        man.Offset = -gap / distance * room * 0.5f;
        return true;
    }

    /// <summary>Each frame: the grips the clip has, until the hands come off.</summary>
    private bool PresentEnding(ContactActor actor, int index)
    {
        if (EndingOf(actor) is not { } ending || ending.Over && ending.Loser != actor)
        {
            return false;
        }

        ref LineMan man = ref _lineMen[index];
        actor.SetVisualYawTarget(0f);
        actor.SetEngagementPose(man.Yaw, man.Lean, man.Offset);
        bool wins = ending.Winner == actor;
        float off = ClipMarkers.Seconds(ending.Wins, wins ? "WinnerOff" : "LoserOff");
        float hold = ending.Over ? 0f : 1f - Mathf.SmoothStep(off - 0.05f, off + 0.05f, actor.ClipSeconds);
        HandSpot spot = wins ? HandSpot.Chest : HandSpot.Shoulder;
        actor.Hands?.SetBlockHands(hold > 0.01f ? wins ? ending.Loser : ending.Winner : null, spot, hold, spot, hold);
        return true;
    }
}
