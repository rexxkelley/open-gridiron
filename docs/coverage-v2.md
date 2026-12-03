# Coverage v2 design

P2-8, PlayLab module 2.6. Proposed for owner football review under D-011 and D-025. This ticket defines and validates call data. The next module 2.6 ticket interprets it. C# goldens continue to verify the other modules through scripted defender intents. Coaching fixtures and Tier-3 sanity bands evaluate the new defense. See [decisions](decisions.md), [engine audit](engine-audit.md), [defense notes](review/phase-0-notes/defense-ai.md) and [Phase 0 coverage review](review/phase-0-gemini.md).

## 1. Number the formation

Use the last authoritative pre-snap alignment. Eligible identities come from offense and rules admission. A covered receiver, ineligible lineman, or snap recipient stays out of the distribution. An eligible tight end counts wherever he lines up, including attached to the formation.

- Split the formation through the **snap spot** using offense-relative left and right. Number each side outside-in, starting with #1 nearest the sideline. Break equal widths by proximity to the LOS, then ascending entity ID. Bunch members follow those same rules. The point can be #1, #2 or #3. Bunch membership is a separate traffic and exchange read.
- Place eligible players at least 2 yd (1.8288 m) behind the LOS and between the outside shoulders of the tackles in the **backfield** group. Detached backs and wing players who fail that test number like other eligibles. Order backs shallowest first, then farthest from the snap spot laterally, then ascending entity ID. An eligible straddling the snap line outside the backfield belongs to offensive left. “Final #3” means the third threat after release. A back can become final #3 without changing his authored backfield key.
- Determine **passing strength** by numbered receiver count, then count of attached eligible tight ends, then the field side. An attached tight end is on the LOS per formation admission and within 1.5 yd (1.3716 m) outside the tackle. The **field side** has more distance from the snap spot to the sideline. With the ball centered, use offensive right as field and left as boundary.
- A call orients by passing strength, field or boundary. **Call** is the chosen side and **Away** its opposite. Each check specifies exact (Call, Away, Backfield) counts. Trips normally counts 3×1 plus a back. Empty can be 3×2 or 4×1 with a suitable check. Number beyond #3 when a formation requires it. A split-field call can distinguish trips into the field from trips into the boundary.
- Recompute numbers, strength and the check after an admitted shift or pre-snap motion changes alignment. `AtSnap` motion uses its resolved destination (D-015), and return motion uses its actual snap alignment. Freeze those receiver identities at snap. A crosser, wheel, post or motion that continues after the snap keeps its number until the play ends. A pass-off changes ownership of the receiver. Pre-snap travel, bump and rotation change how the defense arrives at the check.

## 2. Assign a job to each defender

The host binds authored slots to defenders in a prepared front. Each slot has one starting job per check.

| Job | Coaching instruction |
| --- | --- |
| **Man** | **Press** challenges release, mirrors the first step and requests legal contact if justified. **Off** starts with cushion, closes under control and reacts to the break. **Bail** opens from a tighter look and gains depth before matching. Follow the snap identity through traffic unless the call installs an exchange. |
| **Leverage** | Inside protects the initial route toward the ball, outside protects the sideline release, and head-up plays square. Trail plays underneath and behind. Inside/outside can combine with trail, top (goal-line side/deeper) or low (shallower). A help slot says whose leverage permits the initial technique. Cover 1 can funnel inside to the post. In 2-Man, inside-trail takes away the inside throw and plays under the half safety. Start from the release lane and retain the technique through cross-field traffic. Regain top position if the help has vacated the window. |
| **Zone** | Open to the called landmark, depth and width. Eyes read the QB, receiver releases, the pressure-side hot route, or run/pass before shifting to the receivers. Each zone tracks its declared primary release keys. A spot drop keeps its depth through a shallow threat when deeper danger remains, then drives the ball. |
| **Pattern match / help** | Ordered rules test one or two observed cues. `Wall` obstructs a release if contact rules permit. `Drive` closes a threat from within a reachable zone window. `Carry` takes durable man responsibility. `Cap` stays on top from a deep lane while the target threatens it. `Support` shades a target with complementary leverage and leaves its durable owner in place. Each defender can carry one target. The landmark is the fallback. |
| **Rush** | A gaps flank the center, B is guard–tackle, C is outside tackle, D is outside an attached TE, and Edge is outside the last blocker. Follow ordered approach landmarks to the called entry at or behind the LOS. A contain player holds outside/upfield leverage before bending toward the QB. An end may spike inside when another rusher has contain. |
| **Spy / green-dog** | A spy mirrors the QB from the called depth and width and closes on a declared scramble. A back's man defender may green-dog in the called lane after observing the back commit to protection. Release wins over protection on the same tick. If the back leaks before the pass, recall the dog to his man job and record the late-release risk. |
| **Pressure replacement** | Author the blitzer, dropper and primary hot key. The dropper opens toward the seam vacated by the blitzer, with eyes on the hot, then expands to the called landmark. Rush and zone jobs already exist in the check. A replacement pairs them for validation and film. Timed paired stunts need separate rules for the two active rushers and their ordered paths. |

**Field landmarks.** Depth is `attack_sign × (world_x − los_x)`. Y direction uses the same attack sign. Anchor to the snap spot, field middle, same-side inbound hash, numbers or sideline, then apply the signed outward offset. Use the authored numbers inset from the sideline, 10 yd (9.144 m) in the examples. The width is a half-width around the lateral target. Halves, thirds and quarters use field-width fractions counted from the Away sideline. A deep lane constrains zone occupancy. An accepted carry can take its defender across a lane. Clamp aims to the field and defending end line. Defenders can gain depth with vertical threats past the starting landmark.

**Named match rules.**

- **Rip/Liz.** Rotate a seam/flat defender down with three deep. In the 2×2 check the corner takes #1 vertical and the seam/flat takes #2 vertical through the entire route. On #2 under, return to curl/flat and alert the hook. On early #1 short and #2 vertical, the coached exchange sends the corner to #2 and the seam/flat to #1. The example encodes paired reads and exposes a missed new seam claim. The hook distributes the back or final #3 release. A 3×1 push is a separate check. [Coach Cogan’s Rip/Liz install](https://blogs.usafootball.com/blog/7272-high-school-coordinator-explains-the-details-of-rip-liz-coverage/)
- **Read, MOD, MEG, Solo/Poach, Cone.** In this Quarters Read install, the corner plays MOD (“man only deep”), taking #1 on confirmed vertical and falling back to the quarter after a short exit. The safety reads #2, matching vertical or wheel and helping over #1 when #2 goes under or to the flat. MEG (“man everywhere he goes”) locks onto #1 through all releases. This Solo check leaves the isolated corner in MEG and sends the backside safety to poach trips #3 vertical. Here Cone calls a complementary two-defender bracket on one target. [College coach’s Quarters install](https://blogs.usafootball.com/blog/7382/college-coach-details-quarters-coverage)
- **Cover 2 trap / Palms (2-Read).** The corner keys #2. On an early #2 flat, the corner traps it and the safety caps/carries #1 vertical. When #2 stays vertical, the corner takes #1 and the safety matches #2. On #2 under, the hook alerts the cross and the top pair protects #1 and the deep window. On a wheel after an early trap, a corner who took durable ownership stays with it. A late declaration follows the called wheel rule. Ordinary Cover 2 corners reroute, sink and drive without making the Palms exchange.
- **Pass-off and banjo.** `HandOff` names the old owner, destination zone defender and observed trigger. For example, deliver an under route when it enters the destination window. `Swap` names two initial owners and their keys. A bunch-only swap can give one defender the first out and the other the first in. A three-receiver bunch still needs a third owner's job. The old owner stays with the route until the exchange succeeds.

## 3. Recognize releases and maintain ownership

Example defaults at 60 Hz are 5 yd (4.572 m) short depth, 10 yd (9.144 m) vertical depth, 1.5 m/s minimum directional speed, three consecutive observations to confirm, 36 ticks (0.60 s) for early reads, and six ticks (0.10 s) to react to a confirmed break.

| Cue | Observable test |
| --- | --- |
| `Release` | Eligible player begins a route based on observed movement and freedom from protection contact. A back can release to a flat behind the LOS. An unengaged stationary back remains a read. |
| `VerticalStem` / `Vertical` | Forward speed is dominant and reaches the direction threshold. `Vertical` additionally requires depth past 10 yd. After accepting a carry, run with a later post or corner break. |
| `Flat` / `EarlyFlat` / `Out` | Outward lateral speed dominates and reaches the threshold. `Flat` is at or below short depth and includes swings and bubbles. `EarlyFlat` confirms by the deadline. `Out` is deeper. Outward means toward the receiver's snap side or, for a back, the side of his first lateral release. |
| `Under` / `In` | Inward speed dominates and reaches the threshold. `Under` is at or below short depth. `In` is deeper. Keep the inward cue as the crosser continues past the snap line in the same direction. |
| `SettledShort` | A released receiver settles below the speed threshold at or below short depth, confirmed by the early deadline. This is the short stop in the illustrated Smash check. |
| `Wheel` | After a confirmed flat, forward speed dominates for the confirmation window. The new cue can appear before vertical depth. |

Use downfield depth from the current observation and identity from snap. Give the longitudinal component a tie in magnitude. Restart tentative dwell when the observation no longer qualifies. A confirmed direction change emits one break, due after the reaction delay (D-016). The early-flat cue applies while flat movement persists and its confirmation met the deadline. A steady lateral stem retains its deadline and does not start a new delay. Multiple cues can be true simultaneously, such as `Wheel` and `Vertical`.

1. Use one immutable observation for all defenders. At snap bind the check and man targets. Derive route cues only from committed movement and engagement, with no access to the offense's authored routes.
2. A zone starts in **Read** at its landmark and evaluates its ordered rules using cues whose reaction delay has elapsed. Both predicates in a compound rule must apply on the same tick. The first applicable rule wins. Wall, drive, cap and support are transient and reevaluated in Read. A successful carry moves the defender to **Own**. A man defender starts in Own.
3. Resolve authored handoffs and swaps in order against the current owner table before accepting new carry proposals. Both parties must have a playable exchange window and live slots. A handoff destination must have capacity. Commit both changes together or keep the old ownership. A receiver changes hands at most once per tick.
4. For competing new carries, accept earlier rule ordinal, then lower slot. An existing owner wins over a new claim. A losing defender stays with the zone window and records the conflict. In the illustrated Smash check, paired cues direct the corner to the seam and the seam/flat to the short stop. An earlier accepted seam match persists. A failed new seam claim takes the ordinary unclaimed path.
5. If no owner accepts, check reachable authored zone help. When neither an owner nor a zone can handle the release, emit an unclaimed read. Preserve other deep lanes and contain responsibilities. On ball release, a loose ball, a catch or a run, the authority selects the applicable coverage, pursuit and contact phase.

## 4. Ruleset applicability

A call embeds one `Ruleset`, a format tag and a numbers inset. Validate against the tag's roster count and the host's full ruleset. Field length, end zone, width, hash inset, numbering and roster shape participate. The three Pro 2025 files are [Cover 1](../playlab/content/coverages/cover-1.json), [Cover 3 Match](../playlab/content/coverages/cover-3-match.json) and [Quarters](../playlab/content/coverages/quarters.json).

| Tag | Side size | Geometry and rules boundary |
| --- | --- | --- |
| `Pro11` | 11 | 48.768 m wide, inbound hash 70 ft 9 in from the sideline (D-022). |
| `College11` | 11 | D-022 lists a 60 ft hash inset for Phase 4 verification. |
| `HighSchool11` | 11 | D-022 lists a 53 ft 4 in inset for Phase 4 verification. |
| `EightMan` | 8 | Specify the field and hash for the association. |
| `SevenOnSeven` | 7 | Field, hash, box and QB/rush restrictions depend on the league. |
| `FiveOnFiveFlag` | 5 | Field, hash, no-run zones, rush line and contact depend on the competition. |

The host admits eligibility and enforces contact, rush timing and ineligible-downfield rules. D-045 defers RPO ineligible-downfield detection to Phase 4. Coverage consumes those rules' observations and permissions.

## 5. Worked installs

All examples use these 11 slots in a nickel teaching front. **C** is Call, **A** is Away, `C1` through `C3` and `A1` through `A2` are receiver keys, and `B1` is the first back. Depths below are teaching landmarks in yards.

| Slot | Defender | Base job if unchanged in the install |
| --- | --- | --- |
| 0 | End-A | Away edge/contain |
| 1 | Tackle-A | Away B gap, compress the pocket |
| 2 | Tackle-C | Call B gap, compress the pocket |
| 3 | End-C | Call edge/contain |
| 4 | Will | Install below |
| 5 | Mike | Install below |
| 6 | CB-A | Install below |
| 7 | CB-C | Install below |
| 8 | Nickel | Install below |
| 9 | F | Install below |
| 10 | S | Install below |

In **2×2 verticals**, #1 and #2 on each side go vertical with the back checking short. **Trips** sends three Call receivers and the isolated Away #1 vertical, with B1 releasing Away. **Mesh** sends the slots shallow across each other underneath #1 clear-outs, with a late back checkdown. **Flat-wheel** sends C2 to the flat and upfield, with C1 vertical, Away releases occupying their defenders, and B1 initially protecting.

### Cover 0 — six rush, five lock

Slots 0–3 keep their base rush. Will and Mike mug and rush Away A and Call A. CB-A and CB-C press A1 and C1 inside/top. Nickel takes C2, S takes A2 (C3 in trips), and F takes B1 off-man with inside leverage. They protect inside and recover to the upfield hip without safety help.

- **2×2 verticals.** Four assigned men run with the verticals and F mirrors B1. A clean release puts immediate stress on a six-man pressure.
- **Trips.** S takes C3, Nickel takes C2, both corners lock #1, and F stays on B1.
- **Mesh.** Nickel and S chase through the rub. A separate banjo check can exchange the releasing pair in a bunch.
- **Flat-wheel.** Nickel turns upfield with C2; CB-C stays on C1 and F takes B1 if the back checks out late.

### Cover 1 — man free with a hole player

Slots 0–3 keep their base rush. Will takes A2 (B1 in trips); Mike takes B1 (C3 in trips). CB-A and CB-C press A1 and C1 with outside leverage. Nickel takes C2 off and outside. F has the middle third/post at 20 yd. S has the low hole at 8 yd. B1's man uses the low-hole helper and other man assignments funnel to the post. In 3×2 empty Mike takes C3 and Will takes A2.

- **2×2 verticals.** The corners run with #1s and Will/Nickel with #2s. F shades the most dangerous post or seam. Mike has B1 and S guards the dig/cross window.
- **Trips.** Mike bumps to C3, Will takes B1, and F shades the three-receiver side. S protects the low inside window.
- **Mesh.** Will and Nickel lock through the rub. S closes a reachable cross when the QB keys it and F stays high. A particular install can call an exchange.
- **Flat-wheel.** Nickel owns C2 through both breaks and F helps if it bends inside. CB-C keeps C1.

### Cover 2 — hard corners and two deep halves

Slots 0–3 keep their base rush. CB-A and CB-C reroute #1 inside, sink underneath the corner route and drive late to the flat. F has the Away half and S the Call half at 18–22 yd. Will and Nickel own Away and Call hook/curl (8–12 yd), walling #2s. Mike has middle hook and the B1 read, pushing to C3 in trips. For a trap tag use the 2-Read rules above.

- **2×2 verticals.** Corners funnel, hooks wall and safeties midpoint #1/#2. Four verticals can stretch two safeties.
- **Trips.** S widens with C1/C2; Nickel walls C2 and Mike walls C3. F squeezes from depth while staying responsible for the Away half.
- **Mesh.** Nickel and Will deliver the slots through Mike's window. The corners retain flat vision and stay below a late corner break.
- **Flat-wheel.** CB-C drives when the throw or distribution warrants it, then sinks beneath the wheel. S caps from above if reachable with C1 also vertical. The early trap tag can give CB-C the wheel through a durable claim while S takes C1.

### 2-Man — five trails under two halves

Slots 0–3 keep their base rush. CB-A/CB-C take A1/C1, Will takes A2, Nickel takes C2, Mike takes B1. All five play inside-trail with top help. F/S stay deep in the Away/Call halves at 18–22 yd. Against trips Mike takes C3 and Will takes B1. The back's man can green-dog if given a free lane.

- **2×2 verticals.** Every receiver has a trail player. Each safety stays deeper than the pair in his half, and Mike watches B1.
- **Trips.** All three have man defenders including Mike on C3. S midpoints C1/C2, squeezing toward C3 if F can overlap the inside throw.
- **Mesh.** Will and Nickel run through traffic underneath. F and S stay over the clear-outs and the crosses can win away from the trails.
- **Flat-wheel.** Nickel trails C2 up the sideline. S takes away the top if it enters his reachable half window. CB-C stays underneath C1.

### Cover 3 Sky — safety down to the Call flat

Slots 0–3 keep their base rush. CB-A/CB-C have outside thirds (18–20 yd), F the middle third. S rotates down to Call curl/flat, Will owns Away curl/flat, Mike Away hook, Nickel Call hook. Flat players widen through curl and the hooks wall seams.

- **2×2 verticals.** Corners stay above #1, flat defenders carry #2 through the curl window, and F midpoints seams. A split seam can stretch F.
- **Trips.** Nickel walls C2, Mike pushes to C3, and F shades trips. Both corners retain their thirds.
- **Mesh.** Hooks exchange crossers by window and S/Will settle for the late out or swing.
- **Flat-wheel.** S widens and sinks under C2. CB-C manages two routes entering the Call third. Sky has a short carry window and the seam can get behind it.

### Cover 3 Cloud — corner down to the Call flat

Slots 0–3 keep their base rush. CB-C reroutes #1 into the third and takes the Call flat. S rolls to the Call outside third. CB-A owns the Away third, F middle third, Will Away curl/flat, Nickel Call hook/curl and Mike Away hook.

- **2×2 verticals.** CB-C funnels C1, S caps C1, Nickel walls C2 and Mike walls A2. F stays over the seams and the Away jobs play as in Sky.
- **Trips.** CB-C reroutes C1 then waits on the flat. S gains width over C1. Nickel walls C2, Mike reads C3 and F leans above both.
- **Mesh.** Mike and Nickel exchange shallow routes through their windows. CB-C squats underneath a new flat threat, with S high.
- **Flat-wheel.** CB-C drives and sinks as C2 climbs. S midpoints at depth if C1 also threatens his third. A late sink leaves a wheel window.

### Cover 3 Match — Rip/Liz with a trips push

Slots 0–3 keep their base rush. CB-A/CB-C match #1 vertical in the outside thirds and can take #2 vertical on the short-stop switch. Will/Nickel are Away/Call seam/flat match. Mike keys the back/final third and distributes inside releases. F caps from the middle third, and S has the Call inside hook for a crosser or the back entering his window. In trips, Will takes the B1 read Away and Mike keys C3 with F over him. In 3×2 empty, Will and Nickel keep their #2s and Mike carries C3 vertical.

- **2×2 verticals.** Corners match #1, Will/Nickel match #2 through the seams, Mike has the B1 checkdown through his window, and F stays over the most dangerous inside throw.
- **Trips.** Corners match #1s, Nickel carries C2 and Mike carries C3 vertical, with F capping. On a quick C3 flat, Mike walls C2 as needed and expands to C3. Will keeps the B1 read.
- **Mesh.** Will and Nickel go back to curl/flat on their #2 under. Mike and S drive the crossers in their hook windows. Corners stay over the clear-outs and F protects the post.
- **Flat-wheel.** Nickel drives C2 in the flat and matches on the wheel cue. CB-C stays on C1 vertical. The short-stop switch requires C1 to settle, and a previously accepted wheel owner follows through the break.

### Cover 4 — Quarters Read / Solo

Slots 0–3 keep their base rush. CB-A/CB-C have outside quarters with MOD on #1. F/S have the inside quarters (16–18 yd), reading #2 to #1. Will/Nickel are Away/Call curl/flat and Mike has the inside hook and B1. Solo locks CB-A on A1 while F poaches C3 and Will reads B1 Away. Mike works under C3, Nickel walls C2, and CB-C and S keep the trips-side quarters. In 3×2 empty F reads A2 again and Mike carries C3 vertical.

- **2×2 verticals.** Both corners match #1 and both safeties match #2 from depth. Will/Nickel wall and look for short threats, and Mike reads B1.
- **Trips.** CB-A plays A1 everywhere, CB-C takes C1 deep, S takes C2, and F poaches C3 vertical. Mike works under C3 while Will reads B1. Solo leaves the isolated side thin when its corner loses.
- **Mesh.** Underneath players distribute crossers in their windows. Safeties see #2 under and remain high or cap #1.
- **Flat-wheel.** Nickel drives the initial flat. S takes C2 when the wheel declares. CB-C keeps C1 vertical.

### Cover 6 — field quarters, boundary half

Orient by field. Slots 0–3 keep their base rush. CB-C plays MOD in the field outer quarter, S reads field #2 from the inner quarter, and Nickel supports from curl/flat. CB-A is the boundary cloud corner, F has the boundary half and Will the boundary hook. Mike has middle hook and B1, pushing to #3 in trips.

- **2×2 verticals.** CB-C and S match the field pair. CB-A reroutes A1 and Will walls A2 while F midpoints both from depth. One boundary safety can be stretched.
- **Trips.** Into the field, CB-C and S match C1/C2, Mike walls C3, and F squeezes while still capping A1. Into the boundary, the 1×3 check puts Mike under A3 and Will under A2; F caps the pair driving his half and CB-A funnels A1. Field S can squeeze inside with CB-C on C1.
- **Mesh.** Mike passes the crossers into Will and Nickel's windows. S can cap C1 after C2 goes under. F stays over the boundary clear-out and CB-A helps in the flat.
- **Flat-wheel.** Nickel to S handles the field wheel as in Quarters. Into the boundary, CB-A sinks below the wheel and F caps while respecting A1.

### Tampa 2 — two halves and the Mike pole

Slots 0–3 keep their base rush. CB-A/CB-C reroute #1 then sink to the flats. Will/Nickel own the seam/hook windows. F/S take deep halves around 20 yd, widening after Mike opens on a pass read and runs over the ball to cap the central vertical around 18–22 yd. Declare both overlaps between his middle third and the halves. [Nebraska Coaches Association clinic](https://ncacoach.org/wp-content/uploads/2025/07/FB11-Day-2-Buro-both-sessions.pdf#page=37)

- **2×2 verticals.** Will and Nickel wall seams. Mike gains depth inside them and takes the dangerous central release. F/S can widen above the outside pair.
- **Trips.** Mike runs with C3 into the pole, Nickel walls C2, S midpoints C1/C2, CB-C sinks and F holds the Away half.
- **Mesh.** Will and Nickel take crossers in their windows. Mike gains pole depth on the pass read, opening shallow middle space before the inside pursuit closes.
- **Flat-wheel.** CB-C sinks underneath C2 and S stays above the wheel and clear-out. Mike protects the inside bender.

### Fire zone — two replacements, five rush, three-under/three-deep

End-A drops to Away seam/flat with hot eyes. Tackle-A and Tackle-C rush B and End-C spikes Call C. Will replaces End-A at Away edge/contain and Nickel rushes Call edge/contain. CB-A/CB-C have the outside thirds and F middle third. S replaces Nickel in the Call seam/flat with hot eyes. Mike plays the middle hook around 8 yd over the ball and relates to the inside release on either side. Author A2 (B1 in trips) as End-A's hot key and C2 as S's hot key.

- **2×2 verticals.** Corners cap #1. End-A and S wall #2s and expand to hot flats. F protects both seams as long as the pressure keeps the timing short.
- **Trips.** S reads C2 hot and Mike walls C3. F leans above the inside verticals and End-A handles B1's Away release.
- **Mesh.** Mike shuffles to the first cross in his window. S and End-A take crossers entering their windows and watch for late hots.
- **Flat-wheel.** S takes C2 hot then sinks underneath, alerting CB-C to the two verticals in his third. Nickel contains the hot side. A seam can open behind S if the ball is held.

### Robber / Bracket — separate tags on Cover 1

Slots 0–3 keep their base rush. Will, Mike, CB-A, CB-C and Nickel retain the Cover 1 keys, including its trips switch. F stays in the post. With **Robber**, S opens to the low hole with QB eyes to cut a crosser or dig. With **Bracket C1**, S stays inside/low on C1 and CB-C plays outside/top as the primary. S supplies complementary help and F retains the post job.

- **2×2 verticals.** Every vertical has its man. Robber S waits on the inside throw. Bracket S shades C1 inside/low while CB-C stays outside/high and F helps a seam.
- **Trips.** Mike takes C3 and Will B1. Robber S cuts a dangerous in-break. Bracket S keeps C1 and the C2/C3 defenders have no low-hole help.
- **Mesh.** Robber S closes when the QB keys a crosser and the man defenders keep ownership. In Bracket, S stays under C1 and the man defenders handle mesh.
- **Flat-wheel.** Nickel owns the wheel and F can cap it if it bends into the post. Robber S can close on a short throw. Bracket S keeps C1 inside/low.

## 6. Validation

`load_coverage` takes strict serde JSON, rejects unknown and duplicate fields, and caps files at 256 KiB. `CoverageDocument::validate` checks constructed values. Diagnostics return the first error with its code, check index and slot when available.

- Require schema version 2, a lowercase ASCII ID of letters, digits and hyphens, no leading or trailing hyphen, and a nonblank name. ID and name have an 80-byte limit.
- Match the format's roster count, require a valid ruleset and a positive numbers inset below half width. Recognition depths must be positive and ordered from short to vertical within the field length. Direction threshold is in (0, 20] m/s. Early read is 1–120 ticks, confirmation is 1 through the early window, and reaction is 0–120 ticks.
- Require at least one unique authored distribution and at least one eligible key with room for a snap recipient. Every defensive slot appears once in ascending order, from 0 through side size minus one. Every eligible key in the distribution has one primary read, either a man target or an entry in a zone's `reads`. Reject zero and out-of-range keys anywhere and duplicate primaries. Help and conditional reads may reference those keys independently. Zone reads record who distributes the release.
- Require finite depths within field length plus end-zone depth in either direction, offsets within field width and widths positive and at most field width. Zone and spy drop depths are nonnegative, and deep drops must be beyond the LOS. Cushion is between zero and field length. Leverage help must name a different zone defender. `Cap` needs a deep lane. Reject redundant paired predicates and rules shadowed by identical or broader earlier predicates.
- Reject interior overlap of two deep lanes, including differing shapes, unless `sharedDeep` names the two slots in ascending order with an explanation. A declared pair must actually overlap. Adjacent lanes may touch. A deliberate deep gap can occur when a MEG defender takes over the isolated side in Solo.
- Rush and green-dog paths have one to four waypoints and end at or behind the LOS. Green-dog requires a man assignment on a backfield key. Prevent two rushers, including simultaneous dogs, sharing a lane or sharing contain on one side. A/B gaps cannot claim outside contain.
- Exchanges require distinct valid slots and compatible roles. A handoff needs a potential man/carry owner and a destination zone. A swap names two potential owners in slot order, distinct keys and a trigger on one of those keys. Reject duplicate exchanges. Each fire-zone replacement names a unique rush slot and a unique underneath hot-eyes zone defender whose primary keys include the hot read.
- At snap admission, the interpreter must bind all receiver keys and defensive slots from the admitted formation. An unsupported distribution should report those counts so the caller can select a supported check. Actual exchange acceptance and playable spacing are scenario-test responsibilities.

## 7. Engine primitives for the next ticket

1. **Observe.** Read immutable tick, setup and eligible identities, poses/velocities, snap/QB/ball state, protection engagement and observable run/pass signals. QB eyes use observed orientation as a proxy. Keep authored route and progression data outside this observation.
2. **Resolve and remember.** Bind keys, orient the check and resolve landmarks from the LOS and hash. Per receiver remember release cue, dwell, wheel precursor, break deadline and owner. Per defender remember read/own, pending exchange or pressure job and aim. Use roster-bounded arrays and stable rule/slot priority.
3. **Emit.** Output target/aim, movement intent and eligible press/reroute/contest or pursuit requests through existing authority. Report key, active rule or cue, owner changes, exchange outcome and exposed windows for film. Contact, possession, rulings and scoring stay with their owning systems.

Check worked reps at specific ticks for receiver identity, leverage, lane or exposed window. Add bunch swaps and declined handoffs, empty, equal-width ties, motion across the snap spot, both attack signs and hashes, threshold edges, late green-dog release, and the hot window immediately after replacement. Exercise persistent vertical ownership and timed breaks independently of completion counts. Tier-3 sanity bands follow these football fixtures (D-011).

## 8. Assumptions and ambiguities for owner review

1. **Coaching labels.** Approve the proposed Rip/Liz rotation, Read/Solo/Poach, MOD/MEG and Cone meanings. Systems use the same labels for different reads. Confirm half/quarter orientation in Cover 6, trap versus cloud, and the distinction between Robber and a designated bracket.
2. **Numbering and strength.** Confirm 2 yd in-box back classification, relative body split and attached TE cue, strength ordering, width/depth/ID ties, centerline receiver tie and right-side field default. A format without tackles needs a box-width convention with observable inputs. Confirm who supplies legal eligibility and whether a later check should account for a snap recipient eligible after a transfer.
3. **Motion and bunch.** Confirm snap freeze and the pre-snap travel/bump boundary. The provisional bunch trigger is three receivers on one side within 3 yd (2.7432 m) across and 2 yd (1.8288 m) of one another in depth. The three files cover 2×2 + back, 3×1 + back and 3×2 empty. Other distributions need authored checks.
4. **Geometry.** Confirm numbers inset, inbound hash, field-centered fraction lanes, example drop depths/widths and end-line clamping. Short red-zone space can prevent a vertical from reaching 10 yd, so a red-zone install may need its own threshold.
5. **Recognition.** Confirm the depth bands, 1.5 m/s threshold, three-tick dwell, 36-tick early window and six-tick reaction. Confirm component ties, speed-based lateral direction for backs, the available pass-release/protection evidence, and whether awareness later adjusts reaction.
6. **Leverage and match.** Confirm Cover 0 inside/top, the Cover 1 funnel, 2-Man inside-trail, recovery when help leaves, the early short-stop switch, fast #3 assignment, wheel decision and legal contact for press/wall. Decide whether the short-stop switch should require an atomic acceptance guard when neither defender has yet established ownership. These are teaching defaults with no calibration.
7. **Exchanges and exposure.** Confirm the one-owner limits and tie order, declined-handoff retention and how film shows unclaimed releases. Two-way banjo is representable. A three-way bunch exchange, its traffic predicate and failure behavior remain open.
8. **Pressure.** Confirm contact evidence for green-dog, simultaneous release priority, late recall, the worked contain/replace responsibilities, and the gap meaning against unusual fronts. Reserve timed paired stunts and detailed run-fit exchanges for owner review.
9. **Formats.** Confirm tag vocabulary, exact ruleset matching and validation bounds. D-022 and D-045 leave league/association rules, non-pro hash verification and RPO ineligible-downfield detection to Phase 4.
10. **Legacy.** Keep schema-v1 calls for migration and scripted replays. The audited “Seam Match,” “Palms Look,” and “Robber Bracket” provide design cues. Their live behavior and special-teams paths remain governed by their existing systems.

## 9. Original implementation (P2-9)

- The host binds Coverage v2 from the final admitted snap alignment. It supplies eligible entity IDs and their authored roles and on-line status, the QB and defender bindings, and the tackle-box shoulders. A backfield key uses the two-yard depth and the box shoulders. A confirmed first lateral release sets a back's outside direction. Pre-snap previews can bind again after an admitted shift, and post-snap motion keeps its frozen key.
- Each step borrows the committed kernel and ball and returns defender movement, optional legal-contact requests, and film records. A durable owner stays with the target across confirmed breaks. A missing owner can resolve to a reachable zone window. An exposure emits one Uncovered event until the receiver is covered again. The host supplies protection, contact permissions and observable pass/run reads and retains contact, pursuit and rules authority.
- Break recognition confirms a change once, then each defender reacts after six ticks plus the rounded awareness adjustment from D-077. The authored base-delay field remains readable and serializable for schema compatibility. Vertical-band and drop compression use the distance from the LOS to the defending end line. Direction and depth dwell use the committed velocity and depth.
- A complementary short-stop Drive and seam Carry share one acceptance check. A declined exchange preserves the previous owner. Once committed, a green-dog stays on the rush even if the back leaks. Bunch exchanges apply to two members of the same snap cluster, with the third retaining his existing assignment.
- Underneath reads can meet an observed shallow crosser in an adjacent playable window. A primary back read checks the meeting point ahead of an observed swing. The Quarters 2x2 and empty checks widened their curl/flat windows and added the opposite shallow read to distribute mesh while Mike takes the late back. Sky and the fire zone use transient support for a short carry window. Cover 6 checks trips toward both the field and boundary, with quarters on the field side.
- These are coaching fixtures for the standalone interpreter. Live use through the full match runner and Phase 4 calibration are downstream work.

## 10. C# engine

[D-082](decisions.md) moves the Coverage v2 planner into [OpenGridiron.Simulation](../src/OpenGridiron.Simulation/Intelligence/Coverage/). The 13 original JSON installs remain shared fixtures under [playlab/content/coverages](../playlab/content/coverages/). The C# loader validates the same schema version, ruleset, distributions, receiver reads, leverage, rush lanes and exchange requirements.

Bind the planner to admitted snap alignment, eligibility, field geometry and authored defender slots. For each consecutive committed tick, the host supplies roster observations and writes decisions into its own fixed-size buffers. Receiver decisions report confirmed breaks and new exposure in frozen receiver order. Defender decisions carry movement and optional press or wall requests. The match host retains physics, pursuit and rules authority.

Practice and exhibition offer the 13 built-in installs as `(v2)` calls. The CLI uses a `v2-` prefix on the authored ID. The .NET simulation assembly embeds the shared JSON and includes the selected install's digest and committed planner state in replay identity.

The live match runner stages coverage decisions from the previous committed tick. Human defender input takes precedence. Press and wall requests can initiate existing contact interactions within five yards of the line. Run fits, yards after catch, loose-ball recovery and tipped-pass pursuit use the existing scrimmage policies. Formations with no authored distribution, including some strength flips, use the base scrimmage assignments for that call.

**Coverage matrix (P2-Coverage-Matrix).** A survey of the 57 base offense plays against all 13 installs found one common unauthored formation: two-back sets (I-form, strong/weak I, pistol offset, jet motion) numbered 2×1 plus two backs. Every install now has a (2, 1, 2) check derived from its 2×2 check, with the Away #2 job reading B2. Field-oriented Cover 6 also has (1, 2, 2) for two backs set to the boundary, with the Call #2 job reading B2. Remaining fallbacks are flipped 1×3, 1×2+2 and 2×3 (a deliberate weak-side call, pending owner football review), kneel, spike and kicking formations.

The matrix test runs all 13 installs against six concepts (verticals, trips both ways, mesh, flat-wheel, two-back). A released receiver may stay unowned outside every reachable window for at most 15 ticks (0.25 s). Two exceptions are intentional teaching costs: the committed 2-Man green-dog (D-077) and the checkdown under the Tampa 2 pole. The fixture exposed the back swinging to the trips side against 3×1 zone checks (39–58 ticks). The trips-side curl/flat (Sky S, Cloud CB-C, fire-zone S, Cover 6 boundary CB-A) or Quarters Mike now drives a reachable back flat after the #2 flat/under reads, reducing that exposure to 0–13 ticks.

Two opt-in vocabulary items are validated and tested but not authored in any install, pending owner review of D-077 items 7–8. `BunchRotate` names outside, point and inside owners of three bunched receivers on one side. Once the outside defender reads exactly one out/flat release and the inside defender a different in/under release, the outside takes the out, the inside the in and the point the other. All three change together or none do. A check's `stunts` entry pairs two rushers on one side. The looper (two or more waypoints) holds his first waypoint for 1–60 ticks, then loops behind the penetrator. Both items use the existing ownership, window and film records (`Swap`/`ExchangeDeclined`, `Rush` with the partner as related slot).

Run the worked installations against C# locomotion.

```powershell
dotnet test tests/OpenGridiron.Tests -c Release --filter FullyQualifiedName~OpenGridiron.Tests.Coverage
dotnet run --project src/OpenGridiron.Cli -c Release -- play --offense shotgun-trips-stick --defense v2-fire-zone --seed 42
```

### Eleven-player field formats

The shared engine supports professional, college and high-school scrimmage hash geometry. The standard 100-yard field and 11-player roster stay in use. The two additional profiles apply their hash spots and ineligible-downfield settings within the existing game flow, whose clock, kick and competition rules are still professional-style.

Pass `--format pro|college|high-school` to the CLI play command, Godot practice or the direct exhibition launch. In practice, `--hash left|middle|right` picks a starting spot. The selected format participates in play-replay identity. Coverage v2 revalidates the same 11-player assignments against the selected field geometry before use.

The reference hash insets are 70 ft 9 in, 60 ft, and 53 ft 4 in, respectively. The rules profiles use the 2025 editions for the scrimmage laws. [Professional rulebook](https://media.nfl.com/content/dam/communications/Official%20Playing%20Rules/2025%20Official%20Playing%20Rules.pdf) · [NCAA rulebook](https://www.sccfoa.org/docs/2025/2025%20NCAA%20Rules%20Book.pdf) · [NFHS field diagrams](https://assets.nfhs.org/umbraco/media/4294825/2025_football_field_diagrams.pdf)

```powershell
dotnet run --project src/OpenGridiron.Cli -c Release -- play --format college --hash left --offense shotgun-trips-stick --defense v2-cover-6 --seed 42
```
