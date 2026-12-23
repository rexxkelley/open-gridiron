# M7 animation inventory

Every action in `player-contact` after the [player motion pass](M7-player-motion.md): 330 clips. The pass added 116 motions, 85 of them with a mirror image, and a mirror of the existing dive (202 clips). The other 128 were there before and were not redrawn.

- **±** marks a motion with a mirror image, named with `Left` at the end. Mirrors are not counted as motions.
- **Plays** is how often the game started it, either side, in 600 ordinary computer-run plays, then in 300 plays chosen because the runner makes a move. Counts come from `--tackle-lab --coverage`.
- **Seen** is what was looked at in Godot, drawn on real plays: *live* means the computer did it by itself, *pressed* means the move was called for with the player's button. Mirrors were captured too, except where noted.

Every new clip can be reached in normal play; none is waiting for a feature.

## Line stances and first steps

New. Chosen in `ContactView.Line.cs`.

- **Starts:** Pre-snap alignment for a stance; the third committed tick after the snap for a first step.
- **Ends:** A stance gives way to the first step; a first step to the engaged posture when the simulation engages the pair, or to the run.

| Clip | Length | Used for | Plays | Seen |
|---|---:|---|---:|---|
| `OLStanceTall` ± | 1.60 s loop | Tackle in front of a shotgun quarterback | 808 / 344 | live |
| `DLStanceFour` | 1.40 s loop | Inside tackle against a two-back run look | 149 / 117 | live |
| `EdgeStance` ± | 1.50 s loop | Defensive end, outside hand down | 1200 / 600 | live |
| `BlockFireOut` | 0.43 s | Run block straight ahead, and contact made with speed | 1792 / 1793 | live |
| `BlockReach` ± | 0.47 s | Run block one gap over | 448 / 467 | live |
| `BlockDown` ± | 0.43 s | Run block inside | 262 / 252 | live |
| `BlockPull` ± | 0.53 s | First step more than 65° off straight ahead (upper body only) | 130 / 108 | live |
| `PassSetKick` ± | 0.53 s | Tackle's kick slide | 680 / 110 | live |
| `PassSetQuick` | 0.43 s | Guard or center setting | 664 / 122 | live |
| `RushGetOff` | 0.57 s | Defensive lineman off the ball | 2017 / 1034 | live |

## Engaged postures

New. Chosen in `ContactView.Line.cs`.

- **Starts:** A committed engagement, by assignment, technique, leverage and number of blockers. Feet come from `FootworkModifier`, hands from `PlayerHands`.
- **Ends:** The engagement ends; hands stay up for at most 0.62 s while the men are within 1.22 m.

| Clip | Length | Used for | Plays | Seen |
|---|---:|---|---:|---|
| `PassSet` | 1.23 s loop | Pass blocker waiting for his man | 2207 / 387 | live |
| `PassProtectFit` | 1.37 s loop | Pass blocker with his man | 3881 / 750 | live |
| `PassProtectAnchor` | 0.97 s loop | Pass blocker being bull rushed or giving ground | 2501 / 445 | live |
| `BlockFit` | 1.10 s loop | Run blocker losing the block | 439 / 472 | live |
| `BlockSeal` ± | 1.17 s loop | Run block moving sideways | 1259 / 1432 | live |
| `DoubleTeamDrive` ± | 0.90 s loop | Two blockers on one man | 1020 / 357 | live |
| `DoubleTeamHeld` | 1.03 s loop | The man they have | 475 / 128 | live |
| `OpenFieldBreakdown` | 0.80 s loop | Blocker at a walk within 2.4 m of an opponent | 3223 / 2620 | live |
| `RushFight` | 1.30 s loop | Rusher working square | 7026 / 4507 | live |
| `RushEdge` ± | 0.67 s loop | Speed rush around the shoulder | 2143 / 396 | live |
| `RushLongArm` ± | 1.20 s loop | Rusher locked out on one arm | 1119 / 540 | live |

## Hand fighting

New. Chosen in `ContactView.Line.cs`.

- **Starts:** Contact, then exchanges every 0.3 to 1 s from a seeded roll while the pair is engaged.
- **Ends:** Plays out into the posture; a shed or a tackle interrupts it.

| Clip | Length | Used for | Plays | Seen |
|---|---:|---|---:|---|
| `BlockPunch` | 0.37 s | Pass blocker's strike at contact | 3230 / 858 | live |
| `BlockPunchSide` ± | 0.33 s | One-hand strike at a man on his edge | 1348 / 1036 | live |
| `BlockAbsorb` | 0.47 s | Pass blocker met with speed | 833 / 157 | live |
| `BlockHandReplace` ± | 0.40 s | Blocker loses a hand and puts it back | 2748 / 1584 | live |
| `BlockDeflect` ± | 0.30 s | Blocker answers a hand swipe (hands only) | 453 / 244 | live |
| `RushPunch` | 0.37 s | Rusher's strike at contact | 5537 / 3182 | live |
| `RushChop` ± | 0.33 s | Rusher chops at the wrists | 796 / 455 | live |
| `RushSwipe` ± | 0.33 s | Rusher sweeps the hands aside | 1569 / 708 | live |
| `RushClear` | 0.40 s | Rusher frees both hands | 67 / 33 | live |

## Rush moves and block endings

New. Chosen in `ContactView.Line.cs`.

- **Starts:** A committed `BlockShed` picks the move from the technique that won it and the one tried before; the blocker reacts when the man is past him.
- **Ends:** Back to running, or to a new engagement.

| Clip | Length | Used for | Plays | Seen |
|---|---:|---|---:|---|
| `RushRip` ± | 0.63 s | Shed off a rip or a speed rush | 968 / 624 | live |
| `RushSwim` ± | 0.63 s | Shed off speed, or as a counter to a bull rush | 854 / 669 | live |
| `RushClub` ± | 0.63 s | Rip that follows a speed rush | 608 / 412 | live |
| `RushSpin` ± | 0.60 s | Slow counter to the inside | 581 / 340 | live |
| `RushSplit` ± | 0.67 s | Shed from between two blockers | 251 / 142 | live |
| `ShedPush` ± | 0.60 s | Bull rusher throws him off | 553 / 438 | live |
| `ShedPull` ± | 0.63 s | Rusher pulls him by | 599 / 383 | live |
| `ShedFailed` ± | 0.57 s | An attempt that did not come off | 771 / 446 | live |
| `BlockBeaten` ± | 0.77 s | Blocker beaten to one side | 1468 / 938 | live |
| `BlockClubbed` ± | 0.50 s | Blocker knocked aside, by a club or by a man splitting a double team | 1126 / 703 | live |
| `BlockDrivenBack` | 0.73 s | Blocker walked back by a bull rush | 156 / 39 | live |
| `BlockOverextend` | 0.77 s | Blocker lunging after a man in front of him | 503 / 427 | live |
| `BlockGlance` ± | 0.57 s | Two men who only brushed at speed | 5 / 6 | live, left only |
| `BlockFinish` | 0.73 s | Blocker over a man he put down | 34 / 45 | live |
| `OpenFieldMiss` ± | 0.80 s | Blocker beaten in space | 105 / 120 | live |

## Catching

New. Chosen in `CatchSelection.Receive`, `ContactView.Catch.cs`.

- **Starts:** Up to 0.95 s before the ball arrives, from where it will meet him, its direction relative to his run, his speed, the sideline and the nearest opponent. The hands are steered to the ball.
- **Ends:** Into the carry, a carrier move or a tackle. A miss or a drop goes back to the run.

| Clip | Length | Used for | Plays | Seen |
|---|---:|---|---:|---|
| `CatchChest` | 0.83 s | Ball at the numbers from ahead | 34 / 2 | live |
| `CatchHighRun` | 0.83 s | Above the shoulders in stride | 7 / 0 | live |
| `CatchLowRun` | 0.83 s | Below the waist in stride | 4 / 1 | live |
| `CatchOverShoulder` ± | 0.83 s | Running away from the throw | 137 / 36 | live |
| `CatchOverShoulderDeep` ± | 0.90 s | The same, dropping in from high | 8 / 4 | live |
| `CatchAcross` ± | 0.83 s | Ball from the side | 57 / 14 | live |
| `CatchBehind` ± | 0.83 s | Thrown behind him | 1 / 1 | live |
| `CatchBackShoulder` ± | 0.97 s | Behind him from the side | 17 / 3 | live |
| `CatchOneHand` ± | 0.90 s | More than 0.6 m to one side | 18 / 11 | live |
| `CatchJump` | 1.03 s | Over his head, standing | 2 / 0 | live |
| `CatchJumpRun` ± | 0.97 s | Over his head, or contested high, running | 29 / 9 | live |
| `CatchDive` | 1.10 s | Lay-out straight ahead | 1 / 2 | live |
| `CatchDiveSide` ± | 1.10 s | Lay-out to one side | 2 / 0 | live, left only |
| `CatchToeTap` ± | 1.07 s | Within 1.15 m of the sideline | 6 / 2 | live |
| `CatchBobble` | 0.93 s | Some catches at the chest or from the side with an opponent within 1.3 m | 6 / 0 | live |
| `CatchDropChest` | 0.87 s | Drop at the chest | 25 / 0 | live |
| `CatchDropHigh` | 0.87 s | Drop overhead | 1 / 0 | live |
| `CatchDropLow` | 0.87 s | Drop below the waist | 0 / 0 | live |
| `CatchDislodged` | 0.80 s | Knocked loose by a hit | 40 / 1 | live |
| `CatchReachMiss` | 0.83 s | Ball too far ahead | 10 / 1 | live |
| `CatchBehindMiss` ± | 0.83 s | Ball too far behind | 1 / 1 | live |

## Pass defense

New. Chosen in `CatchSelection.Defend`.

- **Starts:** A defender within reach of the ball at its arrival. Outcomes come from the simulation; an interception uses a catching clip.
- **Ends:** Back to pursuit. After a dive he stays down and rises.

| Clip | Length | Used for | Plays | Seen |
|---|---:|---|---:|---|
| `BreakupSwipe` ± | 0.73 s | Across the body | 47 / 4 | live |
| `BreakupLow` ± | 0.73 s | Low ball, and touching a man who is down | 51 / 13 | live |
| `BreakupTrail` ± | 0.77 s | From behind the receiver | 47 / 6 | live |
| `BreakupThrough` | 0.77 s | Both hands through the catch | 8 / 1 | live |
| `BreakupFailed` ± | 0.83 s | Late to a completed catch | 57 / 17 | live |
| `BreakupDive` ± | 1.40 s | At the end of his reach on the run | 0 / 0 | live |

## Running and cutting

New. Chosen in `ContactView.Movement.cs`.

- **Starts:** Committed speed, acceleration and turn. Played from the hips up; `StrideModifier` leans the body and places the feet.
- **Ends:** 0.18 s fade back into the stride. Any contact, catch or carrier move replaces it.

| Clip | Length | Used for | Plays | Seen |
|---|---:|---|---:|---|
| `RunRelease` ± | 0.70 s | Driving off from a stand | 6539 / 3366 | live |
| `StopSink` ± | 0.60 s | Braking harder than 5 m/s² | 4715 / 1685 | live |
| `CutPlant` ± | 0.45 s | A turn past 24° at speed | 7128 / 4353 | live |
| `CutSharp` ± | 0.60 s | Past 55° | 6184 / 3437 | live |
| `CutReturn` ± | 0.83 s | Past 100° | 3177 / 1632 | live |
| `Pivot` ± | 0.63 s | Turning round at a walk | 1540 / 711 | live |
| `HipOpen` ± | 0.58 s | Backpedal into a run | 2526 / 1162 | live |
| `BreakForward` ± | 0.63 s | Defender breaking on the ball or the runner | 2348 / 1256 | live |
| `RouteNod` ± | 0.40 s | Head fake 0.6 to 2.2 m before a route break | 206 / 45 | live |

## Jukes

New. Chosen in `CarrierMoveSelection`.

- **Starts:** A committed `Juke`, by speed, time to the defender and a seeded roll.
- **Ends:** Into the stride, another move or contact. A lost juke becomes a stumble.

| Clip | Length | Used for | Plays | Seen |
|---|---:|---|---:|---|
| `JukeQuick` ± | 0.32 s | Defender within 0.2 s or 1.6 m | 3 / 13 | live |
| `JukeSpeed` ± | 0.40 s | Above 6.8 m/s with room | 10 / 38 | live |
| `JukeHard` ± | 0.57 s | 4.5 to 6.8 m/s with room | 2 / 25 | live |
| `JukeDeadLeg` ± | 0.60 s | The same, less often | 6 / 14 | live |
| `JukeHesitation` | 0.63 s | The same, least often | 4 / 9 | live |
| `JukeJumpCut` ± | 0.53 s | Below 4.5 m/s | 2 / 8 | live |

## Spins

New. Chosen in `CarrierMoveSelection`.

- **Starts:** A committed `Spin`.
- **Ends:** One full turn, back in stride. If he is wrapped the tackle takes over where he is.

| Clip | Length | Used for | Plays | Seen |
|---|---:|---|---:|---|
| `SpinTight` ± | 0.52 s | Below 4.2 m/s | 2 / 4 | live |
| `SpinRunning` ± | 0.55 s | Above 4.2 m/s | 6 / 35 | live |
| `SpinContact` ± | 0.67 s | Defender within 1.15 m | 0 / 1 | pressed |
| `SpinFailed` ± | 0.80 s | The move is lost before anyone has hold of him | 2 / 3 | live |

## Stiff arms

New. Chosen in `CarrierMoveSelection`.

- **Starts:** A committed `StiffArm`. The free arm does it; the ball changes arms first when there is time.
- **Ends:** Hand released, back in stride; or the failed version and the tackle.

| Clip | Length | Used for | Plays | Seen |
|---|---:|---|---:|---|
| `StiffArmQuick` ± | 0.43 s | Defender within 0.2 s or 1.4 m | 5 / 6 | live |
| `StiffArmExtended` ± | 0.73 s | With time to lock the arm out | 29 / 86 | live |
| `StiffArmPower` ± | 0.77 s | The heavier or stronger man below 6.5 m/s | 5 / 17 | live |
| `StiffArmGlancing` ± | 0.50 s | Defender alongside | 3 / 7 | live |
| `StiffArmFailed` ± | 0.60 s | Arm knocked away | 4 / 15 | live |
| `StiffArmed` ± | 0.73 s | The defender held off | 6 / 19 | live |

## Trucks

New. Chosen in `CarrierMoveSelection`.

- **Starts:** A committed `Truck`.
- **Ends:** Back in stride; the tackler is shoved back and may go down. Or the failed version and the tackle.

| Clip | Length | Used for | Plays | Seen |
|---|---:|---|---:|---|
| `TruckPower` ± | 0.63 s | 3.2 to 6.2 m/s | 3 / 7 | live |
| `TruckSpeed` ± | 0.50 s | Above 6.2 m/s | 2 / 3 | live |
| `TruckGlancing` ± | 0.50 s | Defender more than 30° off his line | 4 / 38 | live |
| `TruckShortYardage` ± | 0.90 s | Below 3.2 m/s, or close to the goal line | 2 / 8 | live |
| `TruckFailed` ± | 0.70 s | Stopped by the tackler | 0 / 4 | live |
| `TruckMutual` ± | 0.77 s | Both men staggered | 0 / 0 | live |
| `Trucked` ± | 0.83 s | The defender run over | 2 / 4 | live |

## Hurdles

New. Chosen in `CarrierMoveSelection`.

- **Starts:** A committed `Hurdle`. The computer only hurdles a man on the ground; the others need the player's button.
- **Ends:** Lands in stride, or caught in the air.

| Clip | Length | Used for | Plays | Seen |
|---|---:|---|---:|---|
| `HurdleLow` ± | 0.67 s | Defender bent or still far off | 0 / 0 | pressed |
| `HurdleHigh` ± | 0.80 s | Upright defender within 3.5 m | 0 / 1 | pressed |
| `HurdleFallenPlayer` ± | 0.60 s | A man on the ground | 1 / 0 | live |
| `HurdleDivingDefender` ± | 0.70 s | Clears a tackler who dived | 0 / 0 | pressed |
| `HurdlePartialContact` ± | 0.97 s | Clips him and lands off balance | 0 / 0 | pressed |
| `HurdleFailed` ± | 1.00 s | Caught, before the tackle takes over | 0 / 0 | pressed |

## Dives

New. Chosen in `CarrierMoveSelection`.

- **Starts:** A committed `Dive`.
- **Ends:** He stays down; the after-play gets him up.

| Clip | Length | Used for | Plays | Seen |
|---|---:|---|---:|---|
| `DiveExtended` ± | 0.60 s | The dive will carry him over the goal line | 0 / 0 | pressed |
| `DivePylon` ± | 0.60 s | The same near the sideline | 0 / 0 | pressed |
| `DiveLow` ± | 0.57 s | Under a tackler, or already off balance | 0 / 0 | pressed |
| `DiveThroughContact` ± | 0.63 s | Into an upright tackler | 0 / 0 | pressed |
| `DiveFailed` ± | 0.67 s | Dives while held | 0 / 0 | pressed |
| `DiveRecovery` ± | 1.30 s | Getting up after a dive | 0 / 0 | pressed |

## Clips from before this pass

### Tackling (unchanged by this pass)

`TackleSelection.cs`; see [M7 tackling](M7-tackling.md).

| Clip | Length | Plays |
|---|---:|---:|
| `TackleWrap` ± | 0.80 s | 124 / 91 |
| `TackleLowWrap` ± | 0.70 s | 138 / 119 |
| `TackleHit` ± | 0.55 s | 42 / 38 |
| `TackleDrive` ± | 0.70 s | 80 / 39 |
| `TackleSide` ± | 0.70 s | 115 / 78 |
| `TackleDive` ± | 1.00 s | 88 / 52 |
| `TackleRearDrag` ± | 0.80 s | 28 / 24 |
| `TackleShoestring` ± | 0.95 s | 14 / 6 |
| `TackleStrip` ± | 0.70 s | 16 / 25 |
| `WrapDrive` ± | 0.57 s loop | 17 / 11 |
| `DragHold` ± | 0.67 s loop | 8 / 3 |
| `LegDrive` | 0.53 s loop | 509 / 309 |
| `MissInside` | 0.80 s | 13 / 24 |
| `MissOutside` | 0.80 s | 16 / 25 |
| `MissOverrun` ± | 0.75 s | 12 / 15 |
| `MissArmSlip` ± | 0.70 s | 9 / 22 |
| `MissBrokenWrap` ± | 0.85 s | 0 / 0 |
| `MissDive` | 1.40 s | 28 / 11 |
| `BreakArmTackle` ± | 0.55 s | 3 / 12 |
| `BreakHighStep` ± | 0.65 s | 0 / 3 |
| `BreakPowerThrough` | 0.60 s | 0 / 0 |
| `BreakShrugOff` ± | 0.60 s | 2 / 1 |
| `StumbleMinor` ± | 0.45 s | 2 / 6 |
| `Stumble` | 0.70 s | 41 / 106 |
| `StumbleSevere` ± | 1.05 s | 12 / 1 |
| `FinishDefenderUnderCarrier` ± | 0.90 s | 23 / 29 |
| `FinishDefenderUnderTackler` ± | 0.90 s | 24 / 29 |
| `FinishDriveBackCarrier` ± | 0.90 s | 84 / 19 |
| `FinishDriveBackTackler` ± | 0.90 s | 134 / 58 |
| `FinishFallForwardCarrier` ± | 0.90 s | 70 / 76 |
| `FinishFallForwardTackler` ± | 0.90 s | 32 / 31 |
| `FinishGangAssist` ± | 0.95 s | 61 / 81 |
| `FinishGangCarrier` ± | 0.95 s | 48 / 54 |
| `FinishGangTackler` ± | 0.95 s | 48 / 54 |
| `FinishLowCollapseCarrier` ± | 0.90 s | 80 / 46 |
| `FinishLowCollapseTackler` ± | 0.90 s | 93 / 72 |
| `FinishRearDragCarrier` ± | 0.90 s | 93 / 49 |
| `FinishRearDragTackler` ± | 0.90 s | 38 / 26 |
| `FinishSideRollCarrier` ± | 0.90 s | 46 / 34 |
| `FinishStonewallCarrier` ± | 1.00 s | 33 / 15 |
| `FinishStonewallTackler` ± | 1.00 s | 41 / 19 |
| `FinishTwistDownCarrier` ± | 0.90 s | 47 / 22 |
| `FinishTwistDownTackler` ± | 0.90 s | 58 / 28 |
| `Grounded` | 1.20 s loop | 1 / 2 |
| `GetUp` | 1.30 s | 760 / 538 |
| `GetUpSupine` | 1.30 s | 335 / 218 |
| `GetUpSide` ± | 1.30 s | 42 / 27 |
| `GetUpSeated` | 1.30 s | 11 / 15 |
| `GetUpKneeling` | 1.30 s | 2 / 3 |

### Stances, specialists and reactions (unchanged)

Role label, live kick clock, play ruling; see [M7 stances and reactions](M7-stances-and-reactions.md).

| Clip | Length | Plays |
|---|---:|---:|
| `OLStance` | 1.00 s loop | 2192 / 1156 |
| `DLStance` | 1.00 s loop | 970 / 425 |
| `WRStance` | 2.00 s loop | 1626 / 738 |
| `TEStance` | 2.00 s loop | 797 / 465 |
| `RBStance` | 2.40 s loop | 577 / 297 |
| `LBStance` | 1.80 s loop | 1252 / 627 |
| `DBStance` | 1.60 s loop | 1802 / 901 |
| `SafetyStance` | 3.00 s loop | 1227 / 630 |
| `SnapperStance` | 2.00 s loop | 0 / 0 |
| `LongSnap` | 0.70 s | 0 / 0 |
| `KickerReady` | 2.50 s loop | 0 / 0 |
| `PunterReady` | 2.00 s loop | 0 / 0 |
| `HolderKneel` | 2.00 s loop | 0 / 0 |
| `HolderPlace` | 1.40 s | 0 / 0 |
| `CelebrateScore` | 2.30 s | 0 / 0 |
| `CelebrateTeam` | 1.80 s | 0 / 0 |
| `Dejected` | 3.00 s loop | 0 / 0 |

### Kept in use beside the new clips

Run blocking and bull rush postures, the tucked carry, the plain dive (now mirrored), the quarterback slide and the straight-up breakup.

| Clip | Length | Plays |
|---|---:|---:|
| `BlockDrive` | 0.80 s loop | 3332 / 3445 |
| `BullRushDrive` | 0.80 s loop | 1407 / 312 |
| `CarryProtect` | 0.80 s loop | 185 / 208 |
| `CarrierDive` ± | 0.57 s | 0 / 0 |
| `CarrierSlide` | 0.50 s | 0 / 0 |
| `CarrierSlideDown` | 1.00 s loop | 0 / 0 |
| `PassBreakup` | 0.80 s | 44 / 12 |

### Superseded

Only played by the contact drills, the animation review, a missing newer clip, or a tackle escape no move explains.

| Clip | Length | Plays |
|---|---:|---:|
| `BlockEngage` | 0.60 s | 0 / 0 |
| `BlockShed` | 0.70 s | 0 / 0 |
| `BullRush` | 0.80 s | 0 / 0 |
| `BrokenTackle` | 0.80 s | 0 / 0 |
| `TackleMiss` | 0.57 s | 0 / 0 |
| `CatchElevated` | 0.90 s | 0 / 0 |
| `CarrierJukeLeft` | 0.40 s | 0 / 0 |
| `CarrierJukeRight` | 0.40 s | 0 / 0 |
| `CarrierSpinLeft` | 0.50 s | 2 / 1 |
| `CarrierSpinRight` | 0.50 s | 0 / 1 |
| `CarrierStiffArm` | 0.60 s | 0 / 0 |
| `CarrierStiffArmRight` | 0.60 s | 0 / 0 |
| `CarrierTruck` | 0.45 s | 0 / 0 |
| `FallForward` | 0.75 s | 0 / 0 |
| `WrapDriveFinish` | 0.85 s | 0 / 0 |
| `WrapDrivenDown` | 0.85 s | 0 / 0 |
| `WrapDrivenDownRight` | 0.85 s | 0 / 0 |

Special-teams, score and sideline clips show zero because the lab runs scrimmage plays only.
