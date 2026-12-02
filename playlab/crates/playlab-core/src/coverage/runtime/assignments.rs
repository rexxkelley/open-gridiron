// SPDX-License-Identifier: Apache-2.0

use super::*;

impl Coverage<'_> {
    pub(super) fn resolve_assignments(&mut self, tick: &mut Tick<'_>) {
        self.commit_green_dogs(tick);
        for slot in 0..self.check.assignments.len() {
            if !tick.live(self.defender(slot)) {
                continue;
            }
            let Job::Zone(zone) = self.job(slot) else {
                continue;
            };
            tick.selected[slot] = self.select_rule(tick, slot, zone, 0);
        }

        self.authored_exchanges(tick);
        self.short_stop_switches(tick);
        self.accept_carries(tick);
    }

    fn select_rule(
        &self,
        tick: &Tick<'_>,
        slot: usize,
        zone: &ZoneJob,
        start: usize,
    ) -> Option<RuleMatch> {
        zone.rules
            .iter()
            .enumerate()
            .skip(start)
            .find_map(|(ordinal, rule)| {
                let target = self.index(action_receiver(rule.action));
                let pick = RuleMatch {
                    ordinal,
                    action: rule.action,
                    target,
                };
                (tick.live(self.receiver(target).player)
                    && self.reads(tick, slot, rule.when)
                    && rule.and.is_none_or(|read| self.reads(tick, slot, read))
                    && (!matches!(
                        pick.action,
                        MatchAction::Drive { .. } | MatchAction::Wall { .. }
                    ) || self.transient_aim(tick, slot, zone, pick).is_some()))
                .then_some(pick)
            })
    }

    fn commit_green_dogs(&mut self, tick: &Tick<'_>) {
        for slot in 0..self.check.assignments.len() {
            let Job::Man(man) = self.job(slot) else {
                continue;
            };
            if man.green_dog.is_none() {
                continue;
            }
            let Some(claim) = self.defenders[slot].claim else {
                continue;
            };
            // An exchange cannot give a defender permission to dog on a different man.
            if claim.target != self.index(man.target) {
                continue;
            }
            let state = self.recognition[claim.target];
            if state.released() || state.moving_now() {
                continue;
            }
            let back = self.receiver(claim.target).player;
            let p = tick.pose(back).position;
            let stayed = tick.elapsed > i64::from(self.doc.recognition.early_read_ticks)
                && in_backfield(self.field.depth(p), p.y, self.field.tackle_box_y);
            if stayed || flag(tick.observation.protecting, back) {
                self.defenders[slot].claim = None;
                self.defenders[slot].green_dog = true;
            }
        }
    }

    fn authored_exchanges(&mut self, tick: &mut Tick<'_>) {
        for (ordinal, exchange) in self.check.exchanges.iter().copied().enumerate() {
            match exchange {
                CoverageExchange::HandOff {
                    from_slot,
                    to_slot,
                    when,
                } => {
                    let (from, to) = (usize::from(from_slot), usize::from(to_slot));
                    let target = self.index(when.receiver);
                    let Some(claim) = self.defenders[from].claim.filter(|c| c.target == target)
                    else {
                        continue;
                    };
                    if flag(u32::from(tick.exchanged), target) || !self.reads(tick, from, when) {
                        continue;
                    }
                    let pose = self.target_pose(tick, target).position;
                    if self.defenders[to].claim.is_none()
                        && self.reads(tick, to, when)
                        && self.in_reach(tick, from, pose, 1.0)
                        && self.exchange_window(tick, to, pose)
                    {
                        self.defenders[from].claim = None;
                        self.defenders[to].claim = Some(self.exchange_claim(to, claim));
                        tick.exchanged |= 1 << target;
                        let note = Some(AssignmentNote {
                            rule: CoverageRule::HandOff { ordinal },
                            target,
                        });
                        tick.notes[from] = note;
                        tick.notes[to] = note;
                    } else {
                        tick.notes[from] = Some(AssignmentNote {
                            rule: CoverageRule::ExchangeDeclined { ordinal },
                            target,
                        });
                    }
                }
                CoverageExchange::Swap {
                    first_slot,
                    second_slot,
                    first_receiver,
                    second_receiver,
                    when,
                    require_bunch,
                } => {
                    let (first, second) = (usize::from(first_slot), usize::from(second_slot));
                    let (a, b) = (self.index(first_receiver), self.index(second_receiver));
                    let (Some(old_a), Some(old_b)) =
                        (self.defenders[first].claim, self.defenders[second].claim)
                    else {
                        continue;
                    };
                    if old_a.target != a
                        || old_b.target != b
                        || tick.exchanged & ((1 << a) | (1 << b)) != 0
                        || require_bunch && !self.formation.bunch_for(a, b)
                        || !self.reads(tick, first, when)
                        || !self.reads(tick, second, when)
                    {
                        continue;
                    }
                    if self.exchange_window(tick, first, self.target_pose(tick, b).position)
                        && self.exchange_window(tick, second, self.target_pose(tick, a).position)
                    {
                        self.defenders[first].claim = Some(self.exchange_claim(first, old_b));
                        self.defenders[second].claim = Some(self.exchange_claim(second, old_a));
                        tick.exchanged |= (1 << a) | (1 << b);
                        tick.notes[first] = Some(AssignmentNote {
                            rule: CoverageRule::Swap { ordinal },
                            target: b,
                        });
                        tick.notes[second] = Some(AssignmentNote {
                            rule: CoverageRule::Swap { ordinal },
                            target: a,
                        });
                    } else {
                        tick.notes[first] = Some(AssignmentNote {
                            rule: CoverageRule::ExchangeDeclined { ordinal },
                            target: a,
                        });
                        tick.notes[second] = Some(AssignmentNote {
                            rule: CoverageRule::ExchangeDeclined { ordinal },
                            target: b,
                        });
                    }
                }
            }
        }
    }

    fn exchange_claim(&self, slot: usize, other: Claim) -> Claim {
        let leverage = match self.job(slot) {
            Job::Man(man) => man.leverage,
            Job::Zone(zone) => zone
                .rules
                .iter()
                .find_map(|rule| match rule.action {
                    MatchAction::Carry { receiver, leverage }
                        if self.index(receiver) == other.target =>
                    {
                        Some(leverage)
                    }
                    _ => None,
                })
                .unwrap_or(Leverage {
                    position: LeveragePosition::HeadUp,
                    help_slot: None,
                }),
            _ => unreachable!("only man and zone jobs accept an exchange"),
        };
        Claim {
            target: other.target,
            leverage,
            source: None,
        }
    }

    fn exchange_window(&self, tick: &Tick<'_>, slot: usize, target: Vec2) -> bool {
        self.in_reach(tick, slot, target, 1.0)
            && match self.job(slot) {
                Job::Zone(zone) if zone.deep_lane.is_some() => self.field.deep_window(zone, target),
                Job::Zone(zone) => self.field.underneath_window(zone, target),
                Job::Man(_) => true,
                _ => false,
            }
    }

    /// Complementary compound Carry/Drive rules encode the Rip/Liz short-stop switch.
    /// Their observations can mature on different ticks. Neither job releases a man early.
    fn short_stop_switches(&mut self, tick: &mut Tick<'_>) {
        for corner in 0..self.check.assignments.len() {
            let Some(pick) = tick.selected[corner] else {
                continue;
            };
            let Job::Zone(zone) = self.job(corner) else {
                continue;
            };
            let rule = zone.rules[pick.ordinal];
            let MatchAction::Carry { receiver, leverage } = rule.action else {
                continue;
            };
            let Some((short, seam)) = short_stop_keys(rule) else {
                continue;
            };
            if receiver != seam {
                continue;
            }
            let Some((flat, flat_ordinal)) = self.check.assignments.iter().enumerate().find_map(|(slot, a)| {
                let Job::Zone(zone) = &a.job else { return None };
                let ordinal = zone.rules.iter().position(|&r| short_stop_keys(r) == Some((short, seam))
                    && matches!(r.action, MatchAction::Drive { receiver } if receiver == short))?;
                (corner != slot).then_some((slot, ordinal))
            }) else { continue };

            let (short, seam) = (self.index(short), self.index(seam));
            let seam_owner = self.owner(seam);
            if seam_owner == Some(corner) {
                continue;
            }
            // Remove both independent proposals when either part of the switch cannot be played.
            tick.selected[corner] = None;
            let flat_ready = tick.selected[flat].is_some_and(|r| r.ordinal == flat_ordinal);
            let short_owner = self.owner(short);
            let corner_free = self.defenders[corner].claim.is_none() || short_owner == Some(corner);
            let flat_free = self.defenders[flat].claim.is_none() || seam_owner == Some(flat);
            let not_exchanged = tick.exchanged & ((1 << short) | (1 << seam)) == 0;
            if flat_ready
                && corner_free
                && flat_free
                && not_exchanged
                && seam_owner.is_none_or(|slot| slot == flat)
                && short_owner.is_none_or(|slot| slot == corner)
                && self.exchange_window(tick, corner, self.target_pose(tick, seam).position)
                && self.exchange_window(tick, flat, self.target_pose(tick, short).position)
            {
                let previous = self.defenders[corner].claim;
                self.defenders[corner].claim = Some(Claim {
                    target: seam,
                    leverage,
                    source: Some(pick),
                });
                self.defenders[flat].claim = previous.map(|claim| self.exchange_claim(flat, claim));
                tick.exchanged |= (1 << short) | (1 << seam);
                tick.notes[corner] = Some(AssignmentNote {
                    rule: CoverageRule::ShortStopSwitch,
                    target: seam,
                });
                tick.notes[flat] = Some(AssignmentNote {
                    rule: CoverageRule::ShortStopSwitch,
                    target: short,
                });
            } else if self.defenders[corner].claim.is_none() {
                tick.notes[corner] = Some(AssignmentNote {
                    rule: CoverageRule::ExchangeDeclined {
                        ordinal: pick.ordinal,
                    },
                    target: seam,
                });
            }
        }
        // The underneath half of an authored switch must wait even if it reads the
        // compound cue before the corner, or if the corner is unavailable.
        for slot in 0..self.check.assignments.len() {
            let Some(pick) = tick.selected[slot] else {
                continue;
            };
            let Job::Zone(zone) = self.job(slot) else {
                continue;
            };
            let rule = zone.rules[pick.ordinal];
            let Some((short, seam)) = short_stop_keys(rule) else {
                continue;
            };
            if !matches!(rule.action, MatchAction::Drive { receiver } if receiver == short) {
                continue;
            }
            let seam_owner = self.owner(self.index(seam));
            let awaiting_corner = self.check.assignments.iter().enumerate().any(|(other, a)| {
                matches!(&a.job, Job::Zone(z) if other != slot && seam_owner != Some(other) &&
                    z.rules.iter().any(|&r| short_stop_keys(r) == Some((short, seam))
                        && matches!(r.action, MatchAction::Carry { receiver, .. } if receiver == seam)))
            });
            if awaiting_corner {
                tick.selected[slot] = self.select_rule(tick, slot, zone, pick.ordinal + 1);
            }
        }
    }

    fn accept_carries(&mut self, tick: &mut Tick<'_>) {
        let mut winner = [None::<(usize, usize)>; SIDE_CAPACITY];
        for (slot, pick) in tick.selected.iter().copied().enumerate() {
            let Some(pick) = pick else { continue };
            if !matches!(pick.action, MatchAction::Carry { .. })
                || self.defenders[slot].claim.is_some()
                || flag(u32::from(tick.exchanged), pick.target)
                || tick.notes[slot].is_some()
            {
                continue;
            }
            let priority = (pick.ordinal, slot);
            let place = &mut winner[pick.target];
            if place.is_none_or(|other| priority < other) {
                *place = Some(priority);
            }
        }
        for (target, winner) in winner.into_iter().enumerate() {
            if let Some((_, slot)) = winner
                && self.owner(target).is_none()
            {
                let pick = tick.selected[slot].unwrap();
                let MatchAction::Carry { leverage, .. } = pick.action else {
                    unreachable!()
                };
                self.defenders[slot].claim = Some(Claim {
                    target,
                    leverage,
                    source: Some(pick),
                });
            }
        }
        for (slot, pick) in tick.selected.iter().copied().enumerate() {
            if let Some(pick) = pick
                && matches!(pick.action, MatchAction::Carry { .. })
                && self.defenders[slot].claim.is_none()
                && tick.notes[slot].is_none()
                && let Some(owner) = self.owner(pick.target)
            {
                tick.notes[slot] = Some(AssignmentNote {
                    rule: CoverageRule::CarryConflict {
                        ordinal: pick.ordinal,
                        owner: owner as u8,
                    },
                    target: pick.target,
                });
            }
        }
    }
}

fn short_stop_keys(rule: MatchRule) -> Option<(ReceiverKey, ReceiverKey)> {
    let (a, b) = (rule.when, rule.and?);
    match (a.cue, b.cue) {
        (RouteCue::SettledShort, RouteCue::Vertical) => Some((a.receiver, b.receiver)),
        (RouteCue::Vertical, RouteCue::SettledShort) => Some((b.receiver, a.receiver)),
        _ => None,
    }
}
