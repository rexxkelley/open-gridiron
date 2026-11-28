# Base playbooks

These original fictional plays are licensed CC BY 4.0. Alignments are authored in meters relative to the line of scrimmage. Exhibition discovers the top-level offense and defense files and loads the kicking formations through special teams. Field goals and kicked tries run the defense's selected call through `field-goal-block` (a pressure call with five or more rushers, or no call) or `field-goal-safe` (a coverage call: five rushers, edge and flat contain and a deep returner). The two malformed documents under `invalid/` are loader test fixtures.

## Play-action, boot and run-pass option concepts

Schema v1 gained two optional, additive members in #13: `concept` (`Standard`, `PlayAction`, `Bootleg` or
`RunPassOption`) and `readTargetSlot`. Both default to the legacy behavior, so existing documents, digests and
replay hashes are unchanged. A non-standard concept must agree with `kind`: play-action and boot are pass plays;
a run-pass option is a run. An RPO names an eligible receiver with a `PassRoute` assignment as its conflict read.

| Call | Formation | Concept | Read and branch |
| --- | --- | --- | --- |
| `singleback-play-action` | Singleback, 21 | Play-action pass | The quarterback meshes with the back for the first 20 ticks, then drops and works Post, Dig, Seam and Curl. The back's `Carry` is a fake; the authority never hands off. |
| `pistol-boot-flood` | Pistol, 11 | Bootleg pass | The quarterback sells the fake to the back, rolls away from the back's alignment and reads the boot-side flood shallow to deep. If no window opens by tick 112, he keeps the ball and runs. |
| `shotgun-bubble-rpo` | Shotgun, 11 | Run-pass option | Inside-zone give against a light box, bubble throw when the conflict defender widens, or a quarterback pull when both answers are covered. The equal-answer tie-break is seeded. |

All three concepts execute through the existing authoritative run, fake, handoff and forward-pass timing. They
read only committed geometry; none reads the defensive playbook or coverage metadata. There is no pre-snap motion:
authored or manual motion, motion passes and motion sweeps are deferred with #18 because schema v1 has no motion
timing and adding it would be a contract change. The situational caller also discounts long-developing pass
concepts (`MaxRouteDepthMeters >= 18`) in the two-minute drill, so adding play-action and boot does not displace
the sideline-out package.

## Scrimmage inventory

At `e4730c9`, the 14 offensive calls were shotgun slants, levels, mesh, verticals, QB draw, QB sweep, inside zone and outside zone, plus goal-line power and fade, red-zone spacing, two-minute outs, kneel and spike. The seven defensive calls were Cover 1, Cover 2, Cover 3, Cover 1 pressure, Cover 3 fire zone, goal-line Bear and Cover 4 Prevent. The five conventional coverage calls all used a 4–2–5 front.

### Offense

| Formation | Personnel | Added calls |
| --- | --- | --- |
| Singleback | 12 | Dive, Curl Flat, Post Corner |
| I, Strong I, Weak I | 21 | Iso, Power, Toss Look, Counter |
| Pistol | 11 | Sweep, Flood |
| Shotgun | 11 | RB Screen |
| Goal line | 22 | QB Sneak |
| Empty | Five receivers | Choice |

The dive and iso use interior handoff lanes. Power, counter and sweep use different backfield alignments and landmarks with the existing drive, reach and lead blocking decisions. The toss look sends the back toward an outside landmark after a handoff. The sneak uses an under-center quarterback carry with immediate drive blocking. The screen combines a behind-the-line flat with an eligible tight end assigned to run block. Empty Choice gives the quarterback fixed shallow alternatives and a vertical clear-out to read through the existing progression policy.

### Defense

| Call | Personnel | Assignments |
| --- | --- | --- |
| Base 4–3 Cover 2 | 4 DL, 3 LB, 4 DB | Two deep halves and five underneath |
| Base 3–4 Three Deep Seam Match | 3 DL, 4 LB, 4 DB | Three deep, four underneath and a fourth rusher off the edge |
| Nickel Robber Bracket | 4 DL, 2 LB, 5 DB | Five man assignments with inside zone help over the slot and a deep post safety |
| Nickel Split Field | 4 DL, 2 LB, 5 DB | Two quarters to the positive lateral side and a half to the negative side |
| Dime Quarters | 4 DL, 1 LB, 6 DB | Four deep lanes and three underneath |
| Dime Palms Look | 4 DL, 1 LB, 6 DB | Two-high geometry, flat match corners and a quarterback spy |
| Dime Cross Pressure | 4 DL, 1 LB, 6 DB | Five rushers, five man assignments, one deep safety |
| Goal Line Bear | 5 DL, 3 LB, 3 DB | Six rushers with eight defenders initially in the box |
| Cover 4 Prevent | 3 DL, 2 LB, 6 DB | Three rushers and four deep quarters with deeper initial cushions |

Schema v1 has three legacy `shell` values. Split Field, Quarters and Prevent omit `shell` and derive individual deep lanes from their authored zone landmarks. The midpoint between neighboring deep landmarks separates their lanes. Defenders hold depth and match vertical threats within their own lane. Palms Look uses the existing two-high flat and half reads. Full Palms route exchanges, receiver choice-route branches, puller choreography and a pitched toss require additional mechanics. In the current exhibition caller, a missing legacy shell falls back to a Man badge. The data names identify the calls accurately.

### Strength alignment

Defensive calls are authored against an offense whose strength is to its left, play-frame `+Y` (ADR-019). Before each play the simulation reads the offensive alignment and calls strength with these ordered rules:

1. More receivers to one side of the ball. Tight ends, wings and detached backs count. Backs deeper than 2 m inside the box do not.
2. More tight ends to one side.
3. An offset fullback.
4. Otherwise the set is balanced and resolves to `+Y`, so the authored alignment is used.

The defense can submit a `Flip` call that sets the strength to the other side. If the applied strength is `−Y`, an eligible call is reflected. Front, zone and contain alignments and landmarks negate their lateral offset. Man defenders keep their target and depth and line up over that receiver. If one would crowd another defender, it steps deeper. Calls without coverage assignments, such as field-goal block and the return units, are never reflected. Author new defenses against a `+Y` strength. See `DefensiveStrength` in `src/OpenGridiron.Simulation/Intelligence/`.

## Reproduce

```powershell
dotnet test OpenGridiron.sln -c Release --filter 'FullyQualifiedName~ExpandedPlaybook'
dotnet test OpenGridiron.sln -c Release --filter 'FullyQualifiedName~PlayAction|FullyQualifiedName~Rpo'
dotnet run --project src/OpenGridiron.Cli -c Release -- play --offense pistol-sweep --defense base-43-cover2 --seed 42
dotnet run --project src/OpenGridiron.Cli -c Release -- play --offense empty-choice --defense dime-cross-pressure --seed 42
dotnet run --project src/OpenGridiron.Cli -c Release -- play --offense shotgun-bubble-rpo --defense cover1 --seed 42
dotnet run --project src/OpenGridiron.Cli -c Release -- play --offense shotgun-bubble-rpo --defense cover1 --seed 43
dotnet run --project src/OpenGridiron.Cli -c Release -- play --offense singleback-play-action --defense cover2 --seed 42
dotnet run --project src/OpenGridiron.Cli -c Release -- play --offense pistol-boot-flood --defense cover2 --seed 42
```

See [ADR-021](../../../docs/adr/021-versioned-content-and-replay.md) for replay identity and [M4 playbook schema](../../../docs/milestones/M4-playbook.md) for the original v1 slot and assignment vocabulary.
