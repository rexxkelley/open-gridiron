# M6-03 playbook expansion

The built-in scrimmage catalog contains 49 offensive and 22 defensive calls, including 19 new offensive calls and eight new defensive calls. Exhibition exposes the complete catalog. The default interactive practice rotation includes the new calls, and explicit practice selections still accept a play ID or a pool.

## Offensive calls

| Family | Calls |
| --- | --- |
| Quick game and red zone | Gun Trips Y Stick, Gun Bunch Spot, Empty Quick Outs, Red Zone Bunch Snag |
| Dropback and play-action | Gun Doubles Dagger, Smash and Drive, Singleback Y Cross, Strong I Play Action Post, Pistol Offset Boot Corner |
| Runs | Singleback Ace Duo, Pistol Downhill Zone, Pistol Offset Power, Gun Trips Wide Zone |
| Run-pass options | Gun Bunch Y Flat, Gun Doubles Slant, Pistol Glance |
| Misdirection | Gun Jet Sweep, Singleback TE End Around |

Pistol Offset Power and Boot Corner share the same formation and personnel, so either can be called as an audible from the other. Singleback Y Cross pairs the same way with Singleback Play Action.

The receiver runs to a handoff in range of the quarterback behind the line. On the end-around the tight end crosses behind the quarterback while the back takes a downhill decoy path. The normal handoff input targets the authored carrier and control follows possession. RPO cards show the pass read together with the run path. AI uses committed geometry to give, keep or pass. In human play, the existing RPO input gives the player control of the choice.

## Defensive calls

| Call | Pressure and coverage |
| --- | --- |
| Nickel Double Mug Cover 0 | Six rushers attack both A-gaps with five man defenders |
| Nickel Double Mug Sim 2 | Four rushers, a dropping end and linebacker, and two deep halves |
| Nickel Slot Fire 3 | Five rushers including the slot corner, with three deep and three underneath |
| Nickel Safety Sim 3 | A safety replaces the dropping end in a four-man rush, with a three-deep rotation |
| Dime Single Mug Sim 3 | A mugged linebacker replaces a dropping edge defender in a four-man rush |
| Dime Two Man | Four rushers, five man defenders, and two deep safeties |
| Nickel 3 High Quarters | Four rushers with a middle safety underneath four deep zones |
| Base 3-4 Tite Cover 3 | Reduced three-man front with an outside linebacker rushing and three deep zones |

The two Double Mug calls use the same authored alignment before the snap. A rush assignment can use its existing `zoneCenter` as a first landmark on the offensive side of the line. The rush then tracks the quarterback. The diagram, field overlay, strength adjustment, and runtime use the same landmark.

## Research and provenance

- Madden NFL 20 introduced the RPO family. Doug Pederson's NFL film session grounds the give and pass reads. [EA Madden NFL 20 manual](https://www.ea.com/able/resources/madden-nfl/madden-nfl-20/xbox-one/text-manual), [NFL Film Session](https://www.nfl.com/videos/game-pass-film-session-the-art-of-the-rpo-run-pass-option-with-doug-pederson)
- Madden NFL 26 documents jet action, condensed passing formations, double-mug fronts, and four-man simulated pressures. The NFL film study and Steelers coach Mike Tomlin explain how a slot blitzer or safety can replace a dropping lineman. [EA October update](https://www.ea.com/games/madden-nfl/madden-nfl-26/news/title-update-october-22-2025), [EA November update](https://www.ea.com/games/madden-nfl/madden-nfl-26/news/title-update-november-19-2025), [NFL All-22 pressure breakdown](https://amp.nfl.com/news/andy-reid-s-kansas-city-chiefs-thriving-on-both-sides-of-the-ba-0ap1000000246391), [Steelers coach interview](https://www.steelers.com/news/tomlin-on-great-lamar-or-derrick-fun)
- Madden NFL 27's balanced, pass-heavy, and mobile-quarterback guidance covers Stick, Mesh, bunch and trips, quick and deep passes, and bootlegs. The AFCA guide and film examples ground the run and route combinations. Andy Reid describes how the edge and formation split affected a tight-end jet sweep. [EA playbook guide](https://help.ea.com/en/articles/madden-nfl/madden-playbooks-guide/), [AFCA game planning](https://www.afca.com/building-an-efficient-offensive-game-plan-through-organization-and-situational-football/), [AFCA Super Bowl 57 in motion](https://www.afca.com/wp-content/uploads/2023/03/Super-Bowl-57-In-Motion-2.pdf), [Chiefs coach interview](https://www.chiefs.com/news/what-we-learned-from-chiefs-coach-andy-reid-on-monday-18125095)

The checked-in alignments, routes, diagrams, and control logic are original OpenGridiron work. The references serve as research. The game loads the local schema-v1 files and needs no external data or service.

## Reproduce

```powershell
dotnet run --project src/OpenGridiron.Cli -c Release -- play --offense shotgun-jet-sweep --defense nickel-double-mug-sim-two --seed 42
dotnet run --project src/OpenGridiron.Cli -c Release -- play --offense shotgun-bunch-rpo-flat --defense cover2 --seed 42
dotnet test OpenGridiron.sln -c Release
```

## Verification and balance

- The Release solution built with zero warnings or errors. The full suite passed 2,182 tests. The final fixture and scenario rerun passed 175 tests. Architecture, license, and formatting gates passed. Godot headless play, practice, and exhibition checks passed, including the expanded caller, practice pools, and audible rebuild.
- The CLI matrix ran all 152 new offense/defense matchups with four seeds per matchup. All 608 reps ended. Both receiver-handoff plays exchanged possession in all 32 reps for each call. Each new RPO produced both gives and forward passes.
- The jet sweep averaged 9.9 yards and the end-around 5.6 yards in that pressure-heavy matrix. The Pistol Glance averaged 19.1 yards in the same sample. Full-game statistical balance remains a separate calibration target.
- The taped jet sweep against Double Mug Sim 2 replayed all 563 ticks with an identical final hash. The focused scenarios also replay the receiver exchanges in both attack directions and verify the authored entry landmarks under strength flips.
- On Windows x64 with a Ryzen 7 5800H and .NET 10.0.103 Release, p95 for the simulation tick was 0.075 ms for Jet Sweep against Sim 2 over 8,387 ticks, and 0.158 ms for Bunch Flat RPO against Cover 0 over 4,522 ticks. Each matchup used eight warm-up reps and 24 measured reps, with decision diagnostics off.

Pre-snap motion uses the existing committed destination model. Continuous pre-snap acceleration, multi-exchange trick plays, and higher-fidelity match coverage are separate gameplay work. The expanded catalog changes the exhibition catalog digest and can change AI selection for a fixed seed. The play JSON schema, command types, and existing play IDs are stable.
