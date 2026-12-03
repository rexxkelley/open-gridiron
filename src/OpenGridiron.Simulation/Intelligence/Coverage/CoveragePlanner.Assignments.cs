// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using static OpenGridiron.Simulation.Intelligence.Coverage.CoverageFormation;

namespace OpenGridiron.Simulation.Intelligence.Coverage;

internal sealed partial class CoveragePlanner
{
    private void ResolveAssignments(ref Tick t)
    {
        CommitGreenDogs(t);
        for (int slot = 0; slot < _defenders.Length; slot++)
        {
            if (t.Live(DefenderPlayer(slot)) && JobAt(slot) is ZoneJob zone)
                _selected[slot] = SelectRule(t, slot, zone, 0);
        }
        AuthoredExchanges(ref t);
        ShortStopSwitches(ref t);
        AcceptCarries(t);
    }

    private RuleMatch? SelectRule(in Tick t, int slot, ZoneJob zone, int start)
    {
        ReadOnlySpan<MatchRule> rules = zone.Rules.AsSpan();
        for (int ordinal = start; ordinal < rules.Length; ordinal++)
        {
            MatchRule rule = rules[ordinal];
            int target = Index(rule.Action.Receiver);
            var pick = new RuleMatch(ordinal, rule.Action, target);
            if (t.Live(ReceiverPlayer(target)) && Reads(t, slot, rule.When) &&
                (rule.And is not { } and || Reads(t, slot, and)) &&
                (rule.Action is not (Drive or Wall) || TransientAim(t, slot, zone, pick).HasValue))
                return pick;
        }
        return null;
    }

    private void CommitGreenDogs(in Tick t)
    {
        for (int slot = 0; slot < _defenders.Length; slot++)
        {
            if (JobAt(slot) is not ManJob { GreenDog: not null } man ||
                _defenders[slot].Claim is not { } claim || claim.Target != Index(man.Target))
                continue;
            RouteRecognition route = _recognition[claim.Target];
            if (route.Released || route.Moving) continue;

            int player = ReceiverPlayer(claim.Target);
            Vector2 p = t.Players[player].Position;
            if (Flag(t.Signals.Protecting, player) ||
                t.Elapsed > _settings.EarlyReadTicks && InBackfield(_field.Depth(p), p.Y, _field.Snap))
            {
                _defenders[slot].Claim = null;
                _defenders[slot].GreenDog = true;
            }
        }
    }

    private void AuthoredExchanges(ref Tick t)
    {
        ReadOnlySpan<CoverageExchange> exchanges = _check.Exchanges.AsSpan();
        for (int ordinal = 0; ordinal < exchanges.Length; ordinal++)
        {
            switch (exchanges[ordinal])
            {
                case HandOff hand:
                {
                    int from = hand.FromSlot, to = hand.ToSlot, target = Index(hand.When.Receiver);
                    if (_defenders[from].Claim?.Target != target || Flag(t.Exchanged, target) || !Reads(t, from, hand.When))
                        continue;
                    Vector2 p = Target(t, target).Position;
                    if (_defenders[to].Claim is null && Reads(t, to, hand.When) &&
                        InReach(t, from, p, 1) && ExchangeWindow(t, to, p))
                    {
                        _defenders[from].Claim = null;
                        _defenders[to].Claim = ExchangeClaim(to, target);
                        t.Exchanged |= 1 << target;
                        _notes[from] = _notes[to] = new Note(new(CoverageRule.HandOff, ordinal), target);
                    }
                    else
                    {
                        _notes[from] = new Note(new(CoverageRule.ExchangeDeclined, ordinal), target);
                    }
                    break;
                }
                case Swap swap:
                {
                    int first = swap.FirstSlot, second = swap.SecondSlot;
                    int a = Index(swap.FirstReceiver), b = Index(swap.SecondReceiver);
                    int mask = (1 << a) | (1 << b);
                    if (_defenders[first].Claim?.Target != a || _defenders[second].Claim?.Target != b ||
                        (t.Exchanged & mask) != 0 || swap.RequireBunch && !Flag(_formation.Bunch[a], b) ||
                        !Reads(t, first, swap.When) || !Reads(t, second, swap.When))
                        continue;
                    if (ExchangeWindow(t, first, Target(t, b).Position) &&
                        ExchangeWindow(t, second, Target(t, a).Position))
                    {
                        _defenders[first].Claim = ExchangeClaim(first, b);
                        _defenders[second].Claim = ExchangeClaim(second, a);
                        t.Exchanged |= mask;
                        _notes[first] = new Note(new(CoverageRule.Swap, ordinal), b);
                        _notes[second] = new Note(new(CoverageRule.Swap, ordinal), a);
                    }
                    else
                    {
                        _notes[first] = new Note(new(CoverageRule.ExchangeDeclined, ordinal), a);
                        _notes[second] = new Note(new(CoverageRule.ExchangeDeclined, ordinal), b);
                    }
                    break;
                }
                case BunchRotate rotate:
                    Rotate(ref t, rotate, ordinal);
                    break;
            }
        }
    }

    private void Rotate(ref Tick t, BunchRotate rotate, int ordinal)
    {
        int outside = rotate.OutsideSlot, point = rotate.PointSlot, inside = rotate.InsideSlot;
        int a = Index(rotate.OutsideReceiver), b = Index(rotate.PointReceiver), c = Index(rotate.InsideReceiver);
        int mask = (1 << a) | (1 << b) | (1 << c);
        if (_defenders[outside].Claim?.Target != a || _defenders[point].Claim?.Target != b ||
            _defenders[inside].Claim?.Target != c || (t.Exchanged & mask) != 0 ||
            !Flag(_formation.Bunch[a], b) || !Flag(_formation.Bunch[a], c) || !Flag(_formation.Bunch[b], c))
            return;

        // Each defender reads his own direction after his reaction delay; both breaks must declare.
        int first = -1, last = -1;
        foreach (int r in (ReadOnlySpan<int>)[a, b, c])
        {
            ReceiverKey key = _formation.Keys[r];
            if (Reads(t, outside, new RouteRead(key, RouteCue.Flat)) || Reads(t, outside, new RouteRead(key, RouteCue.Out)))
                first = first < 0 ? r : -2;
            if (Reads(t, inside, new RouteRead(key, RouteCue.Under)) || Reads(t, inside, new RouteRead(key, RouteCue.In)))
                last = last < 0 ? r : -2;
        }
        if (first < 0 || last < 0 || first == last) return;
        int middle = a + b + c - first - last;
        if (first == a && last == c) return;

        if (ExchangeWindow(t, outside, Target(t, first).Position) && ExchangeWindow(t, point, Target(t, middle).Position) &&
            ExchangeWindow(t, inside, Target(t, last).Position))
        {
            _defenders[outside].Claim = ExchangeClaim(outside, first);
            _defenders[point].Claim = ExchangeClaim(point, middle);
            _defenders[inside].Claim = ExchangeClaim(inside, last);
            t.Exchanged |= mask;
            _notes[outside] = new Note(new(CoverageRule.Swap, ordinal, RelatedSlot: point), first);
            _notes[point] = new Note(new(CoverageRule.Swap, ordinal, RelatedSlot: inside), middle);
            _notes[inside] = new Note(new(CoverageRule.Swap, ordinal, RelatedSlot: outside), last);
        }
        else
        {
            _notes[outside] = new Note(new(CoverageRule.ExchangeDeclined, ordinal), a);
            _notes[point] = new Note(new(CoverageRule.ExchangeDeclined, ordinal), b);
            _notes[inside] = new Note(new(CoverageRule.ExchangeDeclined, ordinal), c);
        }
    }

    private Claim ExchangeClaim(int slot, int target)
    {
        if (JobAt(slot) is ManJob man) return new Claim(target, man.Leverage);
        var zone = (ZoneJob)JobAt(slot);
        foreach (MatchRule rule in zone.Rules.AsSpan())
        {
            if (rule.Action is Carry c && Index(c.Receiver) == target) return new Claim(target, c.Leverage);
        }
        return new Claim(target, new Leverage(LeveragePosition.HeadUp));
    }

    private bool ExchangeWindow(in Tick t, int slot, Vector2 target) =>
        InReach(t, slot, target, 1) && JobAt(slot) switch
        {
            ZoneJob { DeepLane: not null } deep => _field.DeepWindow(deep, target),
            ZoneJob zone => _field.UnderneathWindow(zone, target),
            ManJob => true,
            _ => false
        };

    // Complementary compound Carry and Drive rules form one atomic Rip/Liz switch.
    private void ShortStopSwitches(ref Tick t)
    {
        for (int corner = 0; corner < _defenders.Length; corner++)
        {
            if (_selected[corner] is not { Action: Carry carry } pick || JobAt(corner) is not ZoneJob zone ||
                ShortStopKeys(zone.Rules[pick.Ordinal]) is not { } keys || carry.Receiver != keys.Seam ||
                FindSwitchPartner(keys, corner, drive: true) is not { } partner)
                continue;

            int flat = partner.Slot, shortTarget = Index(keys.Short), seam = Index(keys.Seam);
            int? seamOwner = Owner(seam), shortOwner = Owner(shortTarget);
            if (seamOwner == corner) continue;
            _selected[corner] = null;
            int mask = (1 << shortTarget) | (1 << seam);
            if (_selected[flat]?.Ordinal == partner.Ordinal &&
                (_defenders[corner].Claim is null || shortOwner == corner) &&
                (_defenders[flat].Claim is null || seamOwner == flat) &&
                (t.Exchanged & mask) == 0 && (seamOwner is null || seamOwner == flat) &&
                (shortOwner is null || shortOwner == corner) &&
                ExchangeWindow(t, corner, Target(t, seam).Position) &&
                ExchangeWindow(t, flat, Target(t, shortTarget).Position))
            {
                Claim? previous = _defenders[corner].Claim;
                _defenders[corner].Claim = new Claim(seam, carry.Leverage, pick);
                _defenders[flat].Claim = previous.HasValue ? ExchangeClaim(flat, previous.Value.Target) : null;
                t.Exchanged |= mask;
                _notes[corner] = new Note(new(CoverageRule.ShortStopSwitch), seam);
                _notes[flat] = new Note(new(CoverageRule.ShortStopSwitch), shortTarget);
            }
            else if (_defenders[corner].Claim is null)
            {
                _notes[corner] = new Note(new(CoverageRule.ExchangeDeclined, pick.Ordinal), seam);
            }
        }

        for (int slot = 0; slot < _defenders.Length; slot++)
        {
            if (_selected[slot] is not { Action: Drive drive } pick || JobAt(slot) is not ZoneJob zone ||
                ShortStopKeys(zone.Rules[pick.Ordinal]) is not { } keys || drive.Receiver != keys.Short)
                continue;
            if (FindSwitchPartner(keys, slot, drive: false, Owner(Index(keys.Seam))) is not null)
                _selected[slot] = SelectRule(t, slot, zone, pick.Ordinal + 1);
        }
    }

    private (int Slot, int Ordinal)? FindSwitchPartner(
        (ReceiverKey Short, ReceiverKey Seam) keys, int exclude, bool drive, int? owner = null)
    {
        for (int slot = 0; slot < _defenders.Length; slot++)
        {
            if (slot == exclude || slot == owner || JobAt(slot) is not ZoneJob zone) continue;
            ReadOnlySpan<MatchRule> rules = zone.Rules.AsSpan();
            for (int i = 0; i < rules.Length; i++)
            {
                MatchAction action = rules[i].Action;
                bool matches = drive ? action is Drive && action.Receiver == keys.Short :
                    action is Carry && action.Receiver == keys.Seam;
                if (matches && ShortStopKeys(rules[i]) == keys) return (slot, i);
            }
        }
        return null;
    }

    private static (ReceiverKey Short, ReceiverKey Seam)? ShortStopKeys(MatchRule rule) =>
        (rule.When.Cue, rule.And?.Cue) switch
        {
            (RouteCue.SettledShort, RouteCue.Vertical) => (rule.When.Receiver, rule.And!.Value.Receiver),
            (RouteCue.Vertical, RouteCue.SettledShort) => (rule.And!.Value.Receiver, rule.When.Receiver),
            _ => null
        };

    private void AcceptCarries(in Tick t)
    {
        Span<int> winner = stackalloc int[_recognition.Length];
        winner.Fill(-1);
        for (int slot = 0; slot < _selected.Length; slot++)
        {
            if (_selected[slot] is not { Action: Carry } pick || _defenders[slot].Claim.HasValue ||
                Flag(t.Exchanged, pick.Target) || _notes[slot].HasValue)
                continue;
            int prior = winner[pick.Target];
            if (prior < 0 || pick.Ordinal < _selected[prior]!.Value.Ordinal) winner[pick.Target] = slot;
        }
        for (int target = 0; target < winner.Length; target++)
        {
            int slot = winner[target];
            if (slot < 0 || Owner(target).HasValue) continue;
            RuleMatch pick = _selected[slot]!.Value;
            _defenders[slot].Claim = new Claim(target, ((Carry)pick.Action).Leverage, pick);
        }
        for (int slot = 0; slot < _selected.Length; slot++)
        {
            if (_selected[slot] is { Action: Carry } pick && _defenders[slot].Claim is null &&
                _notes[slot] is null && Owner(pick.Target) is { } owner)
                _notes[slot] = new Note(new(CoverageRule.CarryConflict, pick.Ordinal, RelatedSlot: owner), pick.Target);
        }
    }
}
