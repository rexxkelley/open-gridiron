# M7 gameplay flow polish

Tickets from the 4-minute footage review of `main` (one offense drive, one defense drive, AI vs AI)
against a published NFL 27 gameplay video. The comparison is a reference for pacing and readability only:
no layout, art, branding or interface is copied. Every ticket keeps OpenGridiron's own character:

- fictional franchises with bold end-zone wordmarks and crests;
- the chevron stadium wall and the 3D crest scoreboard;
- a clean, bright, stylized look and a top-centre scorebug;
- tactical transparency (stamina, wear, ratings, read logic) as an opt-in layer, not clutter;
- a faster cadence than a TV broadcast. Beats are added, not dead air.

All tickets are presentation-only unless marked **[sim]**. Presentation never writes simulation state;
simulation tickets keep fixed tick, seeded streams and stable ordering, and re-pin fixtures only with
reviewed before/after measurements.

Gap numbers (G1–G28) refer to the footage review. Iteration 1 means the uncommitted changes on
`polish/gameplay-flow-and-broadcast` (kick camera, AI fourth-down kick setup, label and banner cleanup,
human-control gating, synthesized crowd/kick audio, kick holds, AI QB pocket tuning).

## Ticket format

Each ticket lists scope, dependencies, owned paths, acceptance and out-of-scope. Owned paths are exclusive
while the ticket is open; a ticket that needs a hook in a file it does not own asks that file's stream
owner (see the plan below).

---

## Gate

### GF-00 · Land iteration 1
- **Scope:** Build, run the full test suite and Godot checks against the iteration 1 diff. Split it into a
  client commit and a **[sim]** commit (`ExhibitionMatch.cs`, `OffenseCoordination.cs`). Re-pin seeded
  fixtures moved by the QB tuning and the planned AI kick with before/after numbers (sack rate, completion
  rate, yards per play, kick setup tick).
- **Depends on:** none.
- **Paths:** the 8 modified files; `tests/OpenGridiron.Tests/**` fixtures only where moved.
- **Acceptance:** `scripts/test.ps1` green; Godot `ExhibitionChecks`, `KickCameraChecks`, `AfterPlayChecks`
  green; determinism replay passes; calibration report shows sack rate down without completion rate or
  scramble rate leaving their calibrated bands.
- **Out of scope:** new tuning beyond what iteration 1 already contains.

### GF-01 · Reproducible review capture
- **Scope:** One documented command that records the 4-minute AI-vs-AI review (fixed seed, fixed teams,
  1280×720 @ 30 fps, audio on) through Godot Movie Maker, plus a frame-sheet script. Every later ticket
  attaches before/after frames from it.
- **Depends on:** GF-00 (audio under Movie Maker).
- **Paths:** `src/OpenGridiron.Client/scripts/ReviewFinalCapture.cs`, `MainMenuRouter.cs` (option parsing
  only), `docs/TOOLCHAIN.md`.
- **Acceptance:** two runs from a clean build produce the same play sequence (same box score); capture
  confirms the M7 lighting/grade settings are active (see GF-24).
- **Out of scope:** shipping the capture in release builds.

---

## Stream A · HUD and result cues

### GF-02 · Hide developer readouts by default (G7)
- **Scope:** The drive chip (`DRIVE #n (CAS): … QB 3/3 68y 1SK`) and other diagnostic HUD text are off by
  default behind a `GameplayFeelConfig` toggle. The drive data moves to GF-04.
- **Paths:** `ExhibitionResultCues.cs` (`FormatDriveChip`), `ExhibitionHud.cs`, `GameplayFeelConfig.cs`.
- **Acceptance:** default capture shows no diagnostic text; toggle restores it; existing checks updated.

### GF-03 · First downs in the scorebug; banners reserved for big moments (G6)
- **Scope:** First downs flash the scorebug down-and-distance strip (≤1.2 s) instead of a centre banner.
  Centre banners only for scores, turnovers, sacks, missed/blocked kicks and safeties.
- **Depends on:** GF-00 (banner fade and dismissal).
- **Paths:** `ExhibitionResultCues.cs`, `ExhibitionHud.cs`.
- **Acceptance:** cue-category tests cover every `ResultCueCategory`; capture shows no centre banner on a
  first down.

### GF-04 · Scoring-drive card (G3)
- **Scope:** On a touchdown or field goal, a compact card with team crest, plays, yards and time of
  possession, using the existing `DriveSummary`.
- **Paths:** `ExhibitionResultCues.cs`, `ExhibitionHud.cs`.
- **Acceptance:** values match the box score for the drive; card never overlaps the extra-point setup.

### GF-05 · Crests in the scorebug (G11)
- **Scope:** Team crests beside the abbreviations, from existing team art. Placement stays top-centre.
- **Paths:** `ExhibitionHud.cs`; reads `TeamArt.cs`.
- **Acceptance:** both fictional teams render; no layout shift at 1280×720 and 1920×1080.

### GF-06 · Contextual player card (G12)
- **Scope:** The bottom-left stamina/wear card shows on control switch, when a player becomes winded, or
  on request, then fades after 2.5 s.
- **Paths:** `FieldVisualCues.cs` (player card section only, coordinated with Stream B).
- **Acceptance:** card visible on switch and on `WINDED`; hidden otherwise in capture.

### GF-07 · Crowd-noise meter (G13)
- **Scope:** Show the existing home-field pressure as a small decibel-style meter on 3rd and 4th down for
  the away offense.
- **Paths:** `HomeFieldPressureCue.cs`, `ExhibitionHud.cs`.
- **Acceptance:** meter reflects the authoritative pressure value; hidden on early downs and for the home
  offense.

### GF-08 · Quarter-end card and QB introductions (G4, G5)
- **Scope:** A short end-of-quarter card (score, quarter, field flip). A QB intro card (name, number, two
  ratings) on each team's first offensive snap. The halftime summary already exists and is not rebuilt.
- **Depends on:** GF-05 (crests).
- **Paths:** `ExhibitionHud.cs`, `ExhibitionResultCues.cs`.
- **Acceptance:** Q1→Q2 transition shows the card for ≤2.5 s; QB card appears once per team per game.

---

## Stream B · On-field overlays

### GF-09 · Live player labels: name only (G9)
- **Scope:** During live play, labels show last name only; numbers, stars and percentages stay in the
  player card. Pre-snap shows eligible receivers' last names only for the human side.
- **Depends on:** GF-00 (label size change).
- **Paths:** `ContactActor.cs` (identity label section only), `PlayView.cs`.
- **Acceptance:** capture shows no percentage text over players during live play.

### GF-10 · Pre-snap art as lines and icons (G8)
- **Scope:** Replace text such as `RUN LEFT · BLK 9 …`, `BOX 6`, `BLK BLOCK`, `MIKE`, `RUN CARRY` with
  coloured route and block lines and small icons on the human side. The full text stays available in the
  existing inspect mode.
- **Depends on:** GF-00 (human-control gating).
- **Paths:** `PlayRoutePreview.cs`, `PlayProtectionPreview.cs`, `PlayDefensePreview.cs`,
  `PlayOffenseArt.cs`, `PlayDefenseArt.cs`, `PlayView.cs`.
- **Acceptance:** `PlayAssignmentArtChecks` and `PlayDefenseArtChecks` updated; no overlapping text at the
  line in a goal-line capture.

### GF-11 · On-field down-and-distance plate (G10)
- **Scope:** A 3D plate at the line of scrimmage with down, distance and play clock, using the chevron motif
  and team colour. Driven from committed snapshots.
- **Paths:** `FieldVisualCues.cs` (`FieldScrimmageMarkers`).
- **Acceptance:** plate matches the scorebug every snap; hidden during live play and kicks.

### GF-12 · Chain crew (G21)
- **Scope:** Sideline chain crew and box holder figures that stand at the existing line-to-gain pylons and
  move between plays.
- **Depends on:** GF-11.
- **Paths:** `FieldVisualCues.cs`, new `ChainCrew.cs`; reuses `SidelineTeams.cs` baking (read-only).
- **Acceptance:** crew positions match the line to gain after every first down; zero effect on the
  simulation hash.

---

## Stream C · Between-play flow and camera

`ExhibitionController.cs` is owned by this stream. Other streams' hooks land through it.

### GF-13 · Default camera framing (G14)
- **Scope:** Tighten the gameplay camera height and field of view by about 15–20% so players read larger,
  and close the empty band behind the QB in shotgun. Keep the follow behaviour.
- **Paths:** `PlayCameraRig.cs`, `PlayCameraChecks.cs`.
- **Acceptance:** median player height in capture rises by ≥15%; all receivers on a 4-wide set stay in
  frame at the snap.

### GF-14 · Play-call card (G1) — removed
- **Status:** removed at the user's request (the lower-third with "first call of the game" / per-call averages
  was unwanted). `ExhibitionCallCard.cs` and its check were deleted.
- **Scope:** A 1.5–2.5 s lower-third between plays: offense play name, defense call, one insight line from
  `PlayCallerInsights`. Skippable; never extends the authoritative play clock.
- **Paths:** new `ExhibitionCallCard.cs`; hook in `ExhibitionController.cs`; reads
  `PlayCallerInsights.cs`.
- **Acceptance:** shows for AI-vs-AI and human plays; total between-play time rises ≤2 s.

### GF-15 · Post-play cutaways (G2, G15)
- **Scope:** After scores, turnovers and gains of 20+ yards, a 1–2 s low sideline camera on the ball
  carrier, with depth of field only in that shot. Returns to the huddle transition.
- **Paths:** new `ExhibitionCutawayCamera.cs`; hook in `ExhibitionController.cs`.
- **Acceptance:** cutaway count in capture between 4 and 10; no cutaway on routine plays.

### GF-16 · Celebration triggers (G19, trigger side)
- **Scope:** Queue score and turnover reactions for scrimmage touchdowns, interceptions and fumble
  recoveries, mirroring the kick-return path added in iteration 1.
- **Depends on:** GF-19 for new poses (can land with existing reaction clips first).
- **Paths:** `ExhibitionController.cs`.
- **Acceptance:** scorer and teammates react on every touchdown in capture.

---

## Stream D · Stadium and world

### GF-17 · Officials (G20)
- **Scope:** Stylized referee figures (presentation only) who spot the ball, signal first downs and
  touchdowns, and drift with the play. Original assets only.
- **Paths:** new `Officials.cs`; asset work in `content/assets/source/` via the technical artist.
- **Acceptance:** officials never occlude the ball carrier in the default camera; capsule fallback works;
  provenance recorded.

### GF-18 · Home-colour crowd and sign waves (G22)
- **Scope:** Weight crowd colours to the home team's allegiance, which already exists, and add a brief
  card/sign flash on scores.
- **Paths:** `StadiumBowl.cs`.
- **Acceptance:** home colour share ≥65% in a wide shot; frame time change measured.

### GF-20 · Event-driven ribbon boards (G23)
- **Scope:** Ribbon boards show `FIRST DOWN`, `DEFENSE` (3rd down, home defense) and score messages, from
  committed events.
- **Paths:** `StadiumBowl.cs` (LED boards), `VideoBoards.cs`.
- **Acceptance:** board message matches the event each time; patterns only, no copied branding.

### GF-24 · Capture grade audit (G24)
- **Scope:** The footage looks flatter than the M7 broadcast pass describes. Confirm whether Movie Maker or
  the default quality setting disables the grade, SSAO or SSIL. Fix the capture or settings first; only
  then consider grass wear between the hashes.
- **Paths:** `StadiumPresentation.cs`, `StadiumShaders.cs`.
- **Acceptance:** capture frames match the `--graphics-review` shots; frame times measured.

---

## Stream E · Characters and animation

### GF-19 · Celebration and turnover poses (G19, animation side)
- **Scope:** Scorer celebration, team mob and turnover reaction clips, following the asset pipeline.
- **Paths:** `content/assets/source/**`, `content/assets/export/**`, provenance entries;
  `ContactActor.cs` reaction playback only.
- **Acceptance:** clips import; capsule fallback intact; animation never writes gameplay state.

### GF-21 · After-the-whistle piles (G18)
- **Scope:** More players go to the ground at tackles, with help-up and walk-off beats.
- **Paths:** `AfterPlayChoreography.cs`, `AfterPlayChecks.cs`.
- **Acceptance:** in a run play pile, at least the carrier and one tackler are down; get-up anchor
  preserved.

### GF-22 · Position body types (G17)
- **Scope:** Visual bulk scaling by position group (OL/DL, LB/TE/RB, WR/DB, QB/K/P). Visual only: collision
  radii stay authoritative.
- **Paths:** `ContactActor.cs` (model scale section), asset rig if needed.
- **Acceptance:** linemen readable at gameplay distance; foot planting and hand poses unchanged.

---

## Stream F · Audio

### GF-23 · Event audio pass (G25)
- **Scope:** Whistle on every dead ball, hit impacts scaled by contact strength, crowd build before 3rd-down
  snaps for the home defense. No commentary.
- **Depends on:** GF-00 (synthesized crowd and kick voices).
- **Paths:** `PlayAudio.cs`; one-line hooks in `ExhibitionController.cs` through Stream C.
- **Acceptance:** audio events fire once per event on replay; headless runs stay silent.

---

## Stream G · Simulation **[sim]**

One owner at a time: each ticket re-pins seeded fixtures.

### GF-25 · Sack-rate verification (G26)
- **Scope:** After GF-00, measure sack, scramble and throwaway rates over 1,000 simulated games and compare
  to the calibration targets. Tune only if still out of band.
- **Paths:** `src/OpenGridiron.Simulation/Intelligence/OffenseCoordination.cs`,
  `tests/OpenGridiron.Tests/Exhibition/ExhibitionCalibrationTests.cs`.
- **Acceptance:** CLI `simulate` + `validate` report within bands; replay determinism green.

### GF-26 · Pass accuracy investigation (G28)
- **Scope:** Confirm or reject the "throws sail long / bounce short" observation by measuring miss distance
  for incompletions. Fix only if confirmed.
- **Paths:** `src/OpenGridiron.Simulation/Passing/**`, `tests/OpenGridiron.Tests/Passing*/**`.
- **Acceptance:** measured miss-distance distribution reported before and after; completion rate stays in
  its band.

### GF-27 · Kickoff coverage lanes (G27)
- **Scope:** Coverage keeps lane integrity and contain on kickoff returns, so long returns become rare
  without removing them.
- **Paths:** `src/OpenGridiron.Simulation/Kicking/**`, kick return tests.
- **Acceptance:** over 1,000 kickoffs, return touchdown rate and average return within the calibration
  targets; `ReturnCallIntegrationTests` green.

---

## Parallel work plan

### Ownership map

| Stream | Owns exclusively | Tickets |
|---|---|---|
| Gate | iteration 1 files, review capture | GF-00, GF-01 |
| A · HUD | `ExhibitionHud.cs`, `ExhibitionResultCues.cs`, `HomeFieldPressureCue.cs`, `GameplayFeelConfig.cs` | GF-02–GF-08 |
| B · Overlays | `PlayView.cs`, `Play*Preview.cs`, `Play*Art.cs`, `FieldVisualCues.cs`, `ContactActor.cs` label section | GF-09–GF-12 |
| C · Flow/camera | `ExhibitionController.cs`, `PlayCameraRig.cs`, new call card and cutaway files | GF-13–GF-16 |
| D · Stadium | `StadiumBowl.cs`, `VideoBoards.cs`, `StadiumPresentation.cs`, `StadiumShaders.cs`, new `Officials.cs` | GF-17, GF-18, GF-20, GF-24 |
| E · Characters | `AfterPlayChoreography.cs`, `ContactActor.cs` animation and scale sections, `content/assets/**` | GF-19, GF-21, GF-22 |
| F · Audio | `PlayAudio.cs` | GF-23 |
| G · Simulation | `src/OpenGridiron.Simulation/**`, sim tests | GF-25–GF-27 |

Shared-file rules:
- `ExhibitionController.cs` changes only through Stream C. Other streams hand C a single call to add.
- `ContactActor.cs`: Stream B edits only the identity label; Stream E edits only reaction, animation and
  scale. GF-09 lands before E starts.
- `FieldVisualCues.cs`: Stream B owns it. GF-06 (Stream A) is made by B on A's request, or waits for B.
- Contracts are not changed by any ticket. If one needs a contract change, stop and raise it.

### Waves

Run at most four streams at once. The project rules ask for useful parallelism, not maximum agents.

| Wave | Runs in parallel | Why this order |
|---|---|---|
| 0 | GF-00 → GF-01 (serial, one owner) | Everything builds on iteration 1 and needs comparable footage |
| 1 | A: GF-02, GF-03, GF-04 · B: GF-09, GF-10 · C: GF-13 · G: GF-25 | Cheapest readability wins; camera framing changes what every later capture shows; sack check settles iteration 1 |
| 2 | A: GF-05, GF-06, GF-07 · B: GF-11, GF-12 · C: GF-14 · D: GF-24, GF-17 · G: GF-26 | Call card and down plate shape between-play rhythm; grade audit precedes any art change |
| 3 | A: GF-08 · C: GF-15, GF-16 · E: GF-19, GF-21, GF-22 · F: GF-23 · D: GF-18, GF-20 · G: GF-27 | Cutaways need celebrations and piles to cut to; audio hooks land after C's controller work settles |

Within a wave, each stream runs its tickets in the listed order on its own branch off the latest integrated
main.

### Integration

- Merge order within a wave: G (sim fixtures) → C (controller) → A → B → D → E → F. Simulation first so
  presentation evidence is recorded on final behaviour; controller next because others hook into it.
- After each wave: full test suite, Godot checks, a fresh GF-01 capture and a frame sheet compared to the
  previous wave. A human reviews the capture before the next wave starts.
- Each PR: before/after frames, tests run with actual output, frame-time numbers for D and E tickets.

### Out of scope

Commentary, online play, replay timeline UI and any new contracts. Those belong to later M7 or M8 work.
