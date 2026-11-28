# Play flip, favorites, packages and timeout access (#11)

This note covers GitHub issue #11 and its authoritative contract. The caller remains a projection of committed
state: it submits typed exhibition commands and never mutates the simulation.

## Shipped

### Authoritative offense flip

`ExhibitionCommandKind.FlipOffensePlay` mirrors the selected offensive play across the play-frame lateral axis.
`PlayFlip.Apply` negates only the lateral component of slot alignments, assignment landmarks (`ZoneCenter`) and
authored motion. Slot numbers, roles, eligibility, assignment kinds, route vocabulary, targets, depths and the read
target never change. The mirrored definition is re-validated with `PlayDefinition.Validate` and the snap-formation
rule (eleven slots, at least seven on the line, eligible ends) before commit.

Admission requires all of the following:

- the command's authenticated team is the current offense;
- the offense is human-controlled;
- the phase is `PlaySelection` (with a selected offense play) or `PreSnap`;
- the down is not a kickoff or try;
- no flip has been accepted for this call.

The authority emits `ExhibitionEventKind.PlayFlipped`, re-prepares the play, and publishes
`ExhibitionSnapshot.OffenseFlip` with the exact `PlayDefinition` it is executing. `SelectedOffensePlayId` does not
change. A second, late, malformed (carrying a play ID), defensive or AI-offense request is rejected by `Submit`
before it can change state. A new call, audible, hurry-up, try, kickoff, period change or rematch clears the flip
allowance. Manual pre-snap motion accepted before a flip is mirrored with the play.

Presentation reads `snap.OffenseFlip.CommittedPlay` for the caller inspector, play art and `PlayView` options. The
pre-snap bar shows `FLIP (R/R3)`, then `FLIPPED` disabled after the accepted request. The raw authored playbook is
never replaced, so other cards and audible lookups stay intact.

Determinism: the committed definition is part of the exhibition state hash, so twin command streams publish equal
hashes. Unit tests run the mirrored play through `PlayDrill` with attack signs `+1` and `-1` and compare player poses
and `IntelligenceSnapshot` assignment rows with the committed definition.

### Favorites persistence

`PlayCallerPreferences` is a session-scoped store shared by every caller in the process. `PlayCallerCatalog` reads
and writes offense/defense favorites through it, so `F`/gamepad `Y` favorites survive caller rebuilds, switching
offense/defense, pause/settings visits, a rematch and returning to the menu. Preferences are not persisted to disk.
Tests reset the shared store at the start of the headless caller check.

### Personnel packages

The caller adds a **Packages** category after the existing Suggestions, Formation, Concept, Favorites and Recent
tabs. Offense packages use `PersonnelGrouping.Code` (backs then tight ends, for example `11`, `21`); defense packages
use the existing DL-LB-DB label. The sub-filter lists every package present in the book and the active package keeps
all legal calls in that grouping regardless of formation or concept. Package cards pass the same
`IsSuggestionLegal` phase/down predicate as suggestions, and Formation/Concept/Suggestions still expose the full
book.

### Timeout access

`ExhibitionTimeouts.IsAvailable` is the single rule used by both `ExhibitionMatch.Allows(CallTimeout)` and the caller's
timeout controls. A timeout needs a remaining timeout, phase `BetweenPlays`/`PlaySelection`/`PreSnap`, and a
non-kickoff, non-try down. The pre-snap and play-selection controls are hidden whenever that rule is false.

### Shortcuts

- `R` or gamepad right-stick click: flip the selected offense play before the snap.
- `F` or gamepad `Y`: favorite the focused play.
- `T` or the timeout button: call a timeout when authoritative availability allows it.
- `Esc` or Start: pause/settings, including the existing coach settings entry point.

The caller footer, pre-snap bar and `src/OpenGridiron.Client/README.md` advertise these bindings.

## Deferred: manual substitutions

The authority has a validated automatic depth-chart substitution path (`DepthChartResolver` plus the fatigue
tracker), and the caller shows those authoritative reasons. There is no user-triggered substitution command, no
contract for choosing a specific incoming/outgoing player, and no rule that would validate manual eligibility,
uniqueness and lineup legality. This ticket does not invent a new roster contract. A future ticket should define the
command, legal substitution windows, eligible/unique personnel invariants and the committed lineup projection before
wiring a UI.

## Evidence

```powershell
dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release --filter "FullyQualifiedName~Flip|FullyQualifiedName~Favorite|FullyQualifiedName~Package|FullyQualifiedName~Exhibition" --nologo
& 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe' --headless --path src/OpenGridiron.Client -- --exhibition-check
```

Unit coverage: `PlayFlipExhibitionTests` (mirror contract, both field directions, pre-snap commit, late/duplicate/
defensive/AI rejection, determinism, assignment agreement) and `TimeoutAvailabilityTests` (legal and illegal phases,
exhausted timeouts, kickoffs and tries).

Headless client coverage (`PlayCallerChecks`): Package tab grouping and legality, a rebuilt caller reopening a
favorite, package/formation coexistence, the pre-snap flip control committing the mirrored definition, play art and
executed assignment rows matching that definition, and timeout-control visibility matching `ExhibitionTimeouts`.
