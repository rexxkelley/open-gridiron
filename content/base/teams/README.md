# Exhibition teams and rosters (M6-06)

Original fictional teams for the M6 exhibition game. Every club, player name, attribute and geometric
logo in this directory is invented for OpenGridiron. No real professional or collegiate team, athlete,
logo or uniform is represented.

## Teams

| Team | Abbrev. | Identity | Pass rate | Blitz rate | Tempo | Deep shots | Colors |
|---|---|---|---|---:|---:|---:|---:|---|
| `ironworks-forge` | FOR | Power run and heavy blitz | 0.42 | 0.44 | 0.38 | 0.16 | `#2f4f6f` / `#d96b27` / `#f0c419` |
| `cascadia-timber` | CAS | Balanced West Coast and Cover 3 | 0.55 | 0.24 | 0.46 | 0.20 | `#1f5c3a` / `#d8e2dc` / `#e09f3e` |
| `sunbelt-zephyrs` | ZEP | Air Raid and speed spread | 0.70 | 0.28 | 0.78 | 0.42 | `#6d28d9` / `#f59e0b` / `#38bdf8` |
| `harbor-sentinels` | SEN | Lockdown defense and ball control | 0.46 | 0.30 | 0.34 | 0.14 | `#0f3460` / `#94a3b8` / `#22d3ee` |

Each document is schema version 1 and contains a 46-player roster:

| Group | Count | Notes |
|---|---:|---|
| Quarterback | 2 | starter and reserve |
| Running back | 3 | depth chart 1-3 |
| Wide receiver | 6 | depth 6 carries the place-kicking profile |
| Tight end | 2 | inline and move roles |
| Center | 2 | |
| Guard | 4 | |
| Tackle | 4 | |
| Defensive end | 4 | |
| Defensive tackle | 4 | |
| Linebacker | 6 | |
| Cornerback | 5 | |
| Safety | 4 | depth 4 carries the punting profile |

Depth order is contiguous per primary role. Jersey numbers are unique within a team and use
position-appropriate ranges. Every player has a distinct physical, contact, catch, quarterback,
intelligence and optional kicking attribute payload; the validator rejects exact clones.

`leftHanded` and `leftFooted` are optional and default to `false`. The Sentinels have a left-handed quarterback; the
Timber and the Zephyrs have a left-footed specialist.

## Kicking specialists

The contract has no separate kicker or punter position, so the specialists occupy the last receiver and
last safety roster slots and are identified by populated `kicker` attributes:

- The **place-kicker** is the specialist with the strongest accuracy, consistency and technique profile.
- The **punter** is the strongest remaining leg-strength, technique and consistency profile.

`DepthChartResolver.SelectKickerPlayer` and `SelectPunterPlayer` apply the same ordering, and resolving a
side returns the active `KickerAttributes` for field goals, extra points and kickoffs plus the punter
attributes. The validator requires two distinct specialists with credible profiles.

## Runtime use

```csharp
DepthChartMatchup matchup = DepthChartResolver.ResolveMatchup(
    offenseTeam, offensePlay, defenseTeam, defensePlay, fatigueTracker);
var options = new PlayOptions(
    offensePlay, defensePlay, CoverageShell.Man, Seed: 42,
    AbilityOverrides: matchup.AbilityOverrides);
```

Call `FatigueTracker.RecordLiveTick` for each participant during live play, then
`RecoverBetweenPlays`, `RecoverTimeout`, `RecoverQuarterBreak` or `RecoverHalftime` at the
corresponding phase transition. The resolver reads the current fatigue and substitutes automatically.
Special-teams formations may request more tight ends, linebackers or fullbacks than the 46-man roster
carries at that position; after role depth is exhausted the resolver shifts to the next group
(fullback to running back, tight end to tackle then guard, linebacker to safety then cornerback).

## Deterministic generation

The checked-in files are the canonical output of:

```csharp
RosterGenerator.Generate(TeamArchetype.PowerRun, RosterGenerator.CanonicalSeed);   // ironworks-forge
RosterGenerator.Generate(TeamArchetype.WestCoast, RosterGenerator.CanonicalSeed);  // cascadia-timber
RosterGenerator.Generate(TeamArchetype.AirRaid, RosterGenerator.CanonicalSeed);    // sunbelt-zephyrs
RosterGenerator.Generate(TeamArchetype.Lockdown, RosterGenerator.CanonicalSeed);   // harbor-sentinels
```

`CanonicalSeed` is 2026. Generation uses `SplitMix64`, bounded arithmetic and fixed role/name pools;
it reads no clock, performs no I/O and always reproduces the same roster for the same archetype and
seed. Name blocks are disjoint per archetype, so the four canonical teams also carry 184 unique names.

To change a checked-in team, change the generator or its inputs and regenerate rather than hand-editing
the JSON. `TeamCatalog.Serialize` produces the canonical formatting, and the tests assert that the
checked-in documents still match generator output.

## Validation

`TeamCatalog.LoadDefaultTeams()` walks upward from the application base or current directory to find
`content/base/teams`, loads every `*.team.json` in ordinal file-name order, rejects unknown or duplicate
JSON members, and runs `TeamValidator` on every document. The validator checks:

- exactly 46 players and the formation-compatible role minimums used by the M4/M5 play concepts;
- unique player ids, jersey numbers, names and (role, depth) pairs;
- contiguous depth orders and realistic position-appropriate physical and skill ranges;
- distinct attribute payloads and two credible, distinct kicking specialists;
- distinct team colors, a valid SVG logo path and contract-valid tendencies.

`DepthChartResolver` resolves every checked-in offense and defense play into an 11-player lineup and 11
typed `SlotAbilityOverride` entries, offsets defense to slots 11-21, and substitutes a fresh backup when
a starter's fatigue reaches the configured threshold.

## Logos

`content/assets/export/logos/*.svg` contains four original 256x256 geometric emblems. Each file carries an
XML comment with `SPDX-License-Identifier: CC-BY-4.0` and is licensed CC BY 4.0 as part of the project
content. The team `logoAssetPath` is repository-relative.

## Focused verification

```powershell
dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release --filter "FullyQualifiedName~OpenGridiron.Tests.Teams"
```
