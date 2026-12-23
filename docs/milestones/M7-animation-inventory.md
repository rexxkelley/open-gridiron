# M7 animation inventory

Every action in `player-contact`: 1,171 clips. A clip that is still used is either new in one of the three passes below or was there before them.

| Pass | Motions | Clips with mirror images |
|---|---:|---:|
| [Coverage, loose balls, back protection and after the whistle](M7-coverage-recovery.md) | 289 new | 508 new |
| [Ball handling, special teams and two-man plays](M7-ball-handling.md) | 192 new, 6 redrawn | 333 new |
| [Player motion](M7-player-motion.md) | 116 new | 202 new |
| Earlier, still used or kept as a fallback | | 128 |

- **±** marks a motion with a mirror image, named with `Left` at the end. Mirrors are not counted as motions. A right-handed or right-footed man uses the base clip, a left-handed or left-footed man the mirror; for other motions the side comes from the situation.
- **Seen** is what was looked at in Godot. *live*: drawn on a real play or kick in the lab. *game*: seen from the broadcast camera in an exhibition. *pressed*: the move was called for with the player's button. *sheet only*: looked at on the authoring sheet, and wired up, but not seen on a real play. *not seen*: wired up and counted, but not looked at.

## Coverage, loose balls, back protection and after the whistle

All new in this pass and all wired into practice and exhibition. What happens after the whistle is drawn in exhibition only.

- **Marks** are the plant, contact, hand and get-up times the client plans with.
- **Starts** is how often the clip was started, either side: in 1,274 plays in the lab, many of them picked to bring up
  loose balls, blocks by backs and presses, or, for the clips after the whistle, in 1,348 plays of exhibition games between
  computer teams. They show reach and not how common something is.
- *live* here means that the lab followed the man himself from the snap and he was showing the clip in the picture.

### Corners: before the snap

- **Role:** Defensive backs.
- **Starts:** The committed press look, leverage and assignment while the ball is not snapped.
- **Ends:** The snap.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `DBPressStance` | 1.97 s loop | - | Head up, a yard away | 97 | live |
| `DBPressStanceInside` ± | 2.10 s loop | - | Half a man inside | 96 | live |
| `DBPressStanceOutside` ± | 1.87 s loop | - | Half a man outside | 212 | live |
| `DBSoftPressStance` | 2.03 s loop | - | Soft press | 226 | live |
| `DBCatchStance` | 2.17 s loop | - | Flat-footed, to meet him later | 48 | live |
| `DBOffManStance` ± | 1.80 s loop | - | Man coverage from depth | 1171 | live |
| `DBZoneStance` ± | 2.43 s loop | - | Zone, eyes on the quarterback | 2278 | live |
| `DBPressBailReady` ± | 1.97 s loop | - | Looks like press, weight already going back | 176 | live |

### Receivers: before the snap

- **Role:** Receivers, tight ends split out.
- **Starts:** Where he is lined up and who is in front of him.
- **Ends:** The snap.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `WRStanceOutside` ± | 2.07 s loop | - | Split wide | 1149 | live |
| `WRStanceSlot` ± | 2.23 s loop | - | In the slot | 591 | live |
| `WRStancePress` ± | 1.83 s loop | - | A man in his face | 1179 | live |
| `WRStanceReducedSplit` ± | 2.13 s loop | - | Tight to the line | 323 | live |
| `WRStanceMotion` ± | 1.93 s loop | - | Just set after motion; exhibition only | 155 | live |
| `WRStanceTwoPoint` ± | 2.33 s loop | - | Backs and tight ends standing up | 707 | live |
| `WRReleaseReady` ± | 1.50 s loop | - | The cadence has started; exhibition only | 540 | live |

### Corners: mirror and jam

- **Role:** The press defender.
- **Starts:** `PressSnapshot`: his phase, technique, hand and what he has seen. The Contact mark falls on the committed contact tick.
- **Ends:** The pair of clips for how it came out, or he turns and runs.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `DBMirrorIdle` | 1.03 s loop | - | Square, waiting | 1166 | live |
| `DBMirrorRetreat` | 0.67 s loop | - | Giving ground in front of him | 225 | live |
| `DBMirrorRight` ± | 0.53 s loop | Load 0.05, Lead 0.15, Replace 0.25 | Shuffling with him | 329 | live |
| `DBMirrorDiagonalRight` ± | 0.53 s loop | Load 0.05, Lead 0.15, Replace 0.25 | Shuffling and giving ground | 272 | live |
| `DBMirrorRecover` ± | 0.50 s | Catch 0.13, Set 0.33 | Back in front after a step the wrong way | 13 | live |
| `DBMirrorFalseStep` ± | 0.63 s | Step 0.12, Stuck 0.22, Back 0.42 | Fooled by a committed fake | 48 | live |
| `DBJamTwoHand` | 0.60 s | Load 0.07, Contact 0.20, Extend 0.32, Off 0.42 | Both hands | 100 | live |
| `DBJamInsideHand` ± | 0.53 s | Load 0.07, Contact 0.18, Off 0.33 | Inside hand | 60 | live |
| `DBJamOutsideHand` ± | 0.57 s | Load 0.07, Contact 0.18, Off 0.37 | Outside hand | 88 | live |
| `DBJamQuickStabRight` ± | 0.33 s | Contact 0.10, Off 0.17 | Quick stab | 112 | live |
| `DBJamPatient` | 0.73 s | Wait 0.23, Contact 0.40, Off 0.53 | Waits until the receiver has declared | 65 | live |
| `DBJamRedirectRight` ± | 0.63 s | Contact 0.12, Turn 0.28, Off 0.43 | Hands on, turns him off his line | 13 | live |
| `DBJamMissRight` ± | 0.80 s | Reach 0.13, Past 0.23, Step 0.38, Run 0.60 | Committed miss | 15 | live |
| `DBJamOverextend` | 0.73 s | Reach 0.13, Fall 0.25, Catch 0.42 | Committed miss, reaching too far | 3 | live |
| `DBJamHandReplace` ± | 0.50 s | Lost 0.08, Contact 0.25, Off 0.37 | His hands were knocked off | 10 | live |
| `DBJamRecover` | 0.47 s | Off 0.08, Set 0.30 | Letting go and getting square | 32 | live |

### Receivers: release

- **Role:** The pressed receiver.
- **Starts:** `PressSnapshot`: footwork, hands and side.
- **Ends:** The stem, or the pair of clips for how it came out.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `WRReleaseSpeed` ± | 0.67 s | Punch 0.10, Drive 0.27, Clear 0.47 | Straight off the ball | 111 | live |
| `WRReleaseInside` ± | 0.70 s | Jab 0.08, Drive 0.22, Clear 0.45 | Jab and inside | 92 | live |
| `WRReleaseOutside` ± | 0.70 s | Jab 0.08, Drive 0.22, Clear 0.45 | Jab and outside | 34 | live |
| `WRReleaseFootFire` ± | 0.77 s | Sink 0.07, Chop 0.13, Commit 0.30, Clear 0.53 | Foot fire | 79 | live |
| `WRReleaseSplit` ± | 0.63 s | Split 0.10, Commit 0.18, Clear 0.42 | Split | 51 | live |
| `WRReleaseHesitation` ± | 0.77 s | Start 0.08, Hold 0.22, Commit 0.35, Clear 0.57 | Hesitation | 96 | live |
| `WRReleaseDiamond` ± | 0.87 s | Threaten 0.10, Plant 0.28, Commit 0.38, Clear 0.63 | Diamond | 46 | live |
| `WRReleaseSwipeRight` ± | 0.63 s | Meet 0.13, Clear 0.23 | Swipes the hand down | 23 | live |
| `WRReleaseSwimRight` ± | 0.70 s | Slap 0.12, Over 0.23, Clear 0.38 | Arm over | 14 | live |
| `WRReleaseRipRight` ± | 0.70 s | Dip 0.12, Under 0.22, Clear 0.38 | Arm under | 20 | live |
| `WRReleasePower` ± | 0.73 s | Brace 0.12, Clear 0.28, Through 0.47 | Through him | 9 | live |
| `WRReleaseDoubleMove` ± | 0.93 s | One 0.08, Two 0.22, Commit 0.37, Clear 0.63 | Two fakes | 62 | live |
| `WRReleaseAvoid` ± | 0.60 s | Slip 0.13, Clear 0.33 | The jam missed | 18 | live |
| `WRReleaseRecover` ± | 0.60 s | Gather 0.13, Go 0.30 | Free, getting his stride | 32 | live |
| `WRReleaseDisrupted` ± | 0.77 s | Hit 0.07, Stagger 0.22, Gather 0.42 | Hit and turned | 13 | live |

### Press: both men

- **Role:** Corner and receiver, on one clock.
- **Starts:** The committed contact, hand technique and outcome. Both halves start on the same tick.
- **Ends:** Coverage and stem.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `PressJamVsSpeedReleaseDefender` ± | 0.80 s | Contact 0.13, Clear 0.40 | Jam on a man running by | 14 | live |
| `PressJamVsSpeedReleaseReceiver` ± | 0.80 s | Contact 0.13, Clear 0.40 | The receiver's half | 14 | live |
| `PressJamVsFootFireDefender` ± | 0.80 s | Contact 0.13, Clear 0.40 | Jam on foot fire | 19 | live |
| `PressJamVsFootFireReceiver` ± | 0.80 s | Contact 0.13, Clear 0.40 | The receiver's half | 19 | live |
| `PressJamVsSwipeDefender` ± | 0.80 s | Contact 0.13, Clear 0.40 | Jam swiped away | 112 | live |
| `PressJamVsSwipeReceiver` ± | 0.80 s | Contact 0.13, Clear 0.40 | The receiver's half | 112 | live |
| `PressJamVsSwimDefender` ± | 0.80 s | Contact 0.13, Clear 0.40 | Jam and arm over | 68 | live |
| `PressJamVsSwimReceiver` ± | 0.80 s | Contact 0.13, Clear 0.40 | The receiver's half | 68 | live |
| `PressJamVsRipDefender` ± | 0.80 s | Contact 0.13, Clear 0.40 | Jam and arm under | 74 | live |
| `PressJamVsRipReceiver` ± | 0.80 s | Contact 0.13, Clear 0.40 | The receiver's half | 74 | live |
| `PressJamVsPowerReleaseDefender` ± | 0.80 s | Contact 0.13, Clear 0.43 | Pads on pads | 28 | live |
| `PressJamVsPowerReleaseReceiver` ± | 0.80 s | Contact 0.13, Clear 0.43 | The receiver's half | 28 | live |
| `PressSuccessfulRedirectDefender` ± | 0.73 s | Contact 0.02, Turn 0.23, Clear 0.40 | Steered off his line | 36 | live |
| `PressSuccessfulRedirectReceiver` ± | 0.73 s | Contact 0.02, Turn 0.23, Clear 0.40 | The receiver's half | 36 | live |
| `PressReceiverCleanWinDefender` ± | 0.77 s | Contact 0.02, Clear 0.17 | Receiver gone | 26 | live |
| `PressReceiverCleanWinReceiver` ± | 0.77 s | Contact 0.02, Clear 0.17 | The receiver's half | 26 | live |
| `PressDefenderCleanWinDefender` ± | 0.77 s | Contact 0.02, Rock 0.17, Clear 0.40 | Receiver stopped | 11 | live |
| `PressDefenderCleanWinReceiver` ± | 0.77 s | Contact 0.02, Rock 0.17, Clear 0.40 | The receiver's half | 11 | live |
| `PressNeutralHandFightDefender` ± | 0.77 s | Contact 0.02, Clear 0.47 | Nobody has it | 89 | live |
| `PressNeutralHandFightReceiver` ± | 0.77 s | Contact 0.02, Clear 0.47 | The receiver's half | 99 | live |
| `PressMissedJamDefender` ± | 0.87 s | Contact 0.13, Past 0.27, Clear 0.33 | Nothing there | 22 | live |
| `PressMissedJamReceiver` ± | 0.87 s | Contact 0.13, Past 0.27, Clear 0.33 | The receiver's half | 22 | live |
| `PressReceiverDisruptedDefender` ± | 0.77 s | Contact 0.02, Stagger 0.22, Clear 0.40 | Caught in mid-step | 16 | live |
| `PressReceiverDisruptedReceiver` ± | 0.77 s | Contact 0.02, Stagger 0.22, Clear 0.40 | The receiver's half | 16 | live |

### Receivers: stem

- **Role:** A receiver on a pass route.
- **Starts:** Committed movement, the route left to run and where his man is.
- **Ends:** The break.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `WRStemVertical` ± | 0.73 s | Drive 0.13 | Selling the go | 1559 | live |
| `WRStemInside` ± | 0.57 s | Bend 0.20 | Bending in | 357 | live |
| `WRStemOutside` ± | 0.57 s | Bend 0.20 | Widening | 140 | live |
| `WRStemAttackLeverage` ± | 0.67 s | Attack 0.17, Square 0.40 | At the defender's leverage | 1538 | live |
| `WRStemStackDefender` ± | 0.70 s | Feel 0.17, Over 0.37 | Past him, sliding in front | 552 | live |
| `WRStemThrottle` ± | 0.67 s | Ease 0.15, Ready 0.40 | Easing before a break | 199 | live |
| `WRStemLean` ± | 0.63 s | Lean 0.18, Off 0.42 | Leaning on him | 1926 | live |
| `WRStemShoulderFake` ± | 0.47 s | Sell 0.13, Back 0.28 | Shoulders only | 39 | live |
| `WRStemHeadFake` ± | 0.43 s | Look 0.13, Back 0.27 | Helmet only | 39 | live |
| `WRStemReaccelerate` ± | 0.67 s | Drop 0.10, Drive 0.23, Up 0.47 | Going again | 350 | live |

### Receivers: break

- **Role:** A receiver on a pass route.
- **Starts:** The called route and its double move. The Plant mark falls where he reaches his depth.
- **Ends:** A run, or the catch.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `WRBreakSpeedOutRight` ± | 0.63 s | Plant 0.15, Exit 0.33, Look 0.47 | Rounded out | 47 | live |
| `WRBreakSquareInRight` ± | 0.77 s | Sink 0.10, Plant 0.23, Drive 0.37, Exit 0.52 | Dig and in | 254 | live |
| `WRBreakSquareOutRight` ± | 0.80 s | Sink 0.10, Plant 0.23, Drive 0.37, Look 0.53 | Out | 151 | live |
| `WRBreakSlantRight` ± | 0.57 s | Plant 0.12, Drive 0.23, Look 0.37 | Slant | 305 | live |
| `WRBreakPostRight` ± | 0.70 s | Plant 0.15, Drive 0.28, Look 0.47 | Post | 337 | live |
| `WRBreakCornerRight` ± | 0.77 s | Lie 0.08, Plant 0.20, Drive 0.33, Look 0.53 | Corner | 324 | live |
| `WRBreakCurl` ± | 0.97 s | Brake 0.12, Plant 0.32, Turn 0.47, Show 0.67 | Curl | 112 | live |
| `WRBreakComebackRight` ± | 0.93 s | Brake 0.10, Plant 0.30, Turn 0.43, Drive 0.57 | Comeback | 31 | live |
| `WRBreakStop` ± | 0.73 s | Brake 0.08, Plant 0.20, Show 0.43 | Hitch and stop | 148 | live |
| `WRBreakDoubleMove` ± | 0.90 s | Sell 0.15, Plant 0.30, Go 0.43, Look 0.70 | The fake of a double move | 10 | live |
| `WRBreakPivotRight` ± | 0.83 s | Show 0.12, Plant 0.23, Round 0.38, Out 0.57 | Whip | 78 | live |

### Coverage: going back and turning

- **Role:** Defensive backs, linebackers in coverage.
- **Starts:** Committed movement and the man he covers.
- **Ends:** Running with him, or a break on the ball.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `DBBackpedalControlled` | 0.67 s loop | - | Pedal, a man near | 207 | live |
| `DBBackpedalFast` | 0.53 s loop | - | Pedal at speed | 2168 | live |
| `DBBackpedalRead` | 0.80 s loop | - | Pedal, reading | 453 | live |
| `DBSoftPedal` | 0.87 s loop | - | Slow pedal | 2806 | live |
| `DBWeaveRight` ± | 0.63 s loop | - | Going back and across | 2918 | live |
| `DBWeaveRecover` ± | 0.47 s | Square 0.27 | Square again | 578 | live |
| `DBPressBailRight` ± | 0.73 s | Push 0.08, Open 0.22, Run 0.43 | Out of a press look | 119 | live |
| `DBHipOpenRight` ± | 0.57 s | Sink 0.07, Open 0.20, Run 0.37 | Turning the way he was open | 4270 | live |
| `DBHipFlipRight` ± | 0.63 s | Plant 0.10, Throw 0.22, Through 0.33, Run 0.47 | Turning the other way | 906 | live |
| `DBCrossoverRunRight` ± | 0.67 s | Cross 0.13, Stride 0.33, Run 0.52 | Legs run, shoulders still to the ball | 143 | live |
| `DBSpeedTurnRight` ± | 0.77 s | Throw 0.12, Blind 0.27, Find 0.45, Run 0.60 | All the way round after a man behind him | 626 | live |
| `DBBreakForward` ± | 0.63 s | Plant 0.10, Fire 0.22, Close 0.43 | Up out of the pedal | 4157 | live |
| `DBBreakInside` ± | 0.67 s | Plant 0.12, Fire 0.23, Close 0.45 | Up and in | 1395 | live |
| `DBBreakOutside` ± | 0.67 s | Plant 0.12, Fire 0.23, Close 0.45 | Up and out | 1689 | live |
| `DBBreakDownhill` ± | 0.70 s | Plant 0.08, Fire 0.20, Shoot 0.47 | Through the ball | 1259 | live |
| `DBRecoverySprint` ± | 0.80 s | Drive 0.12, Look 0.47 | Beaten and chasing | 488 | live |
| `DBFalseStepRecover` ± | 0.67 s | Stuck 0.08, Swing 0.22, Run 0.43 | Fooled, then running | 725 | live |
| `DBLostLeverageRecover` ± | 0.70 s | Reach 0.12, Turn 0.27, Run 0.47 | Across his face, then running | 50 | live |

### Coverage: with him and at the ball

- **Role:** Defensive backs, linebackers in coverage.
- **Starts:** Distance, side and speed next to his man; the ball in the air.
- **Ends:** The contest at the catch, or the tackle.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `DBTrailInside` ± | 0.73 s loop | - | On his inside hip | 425 | live |
| `DBTrailOutside` ± | 0.80 s loop | - | On his outside hip | 342 | live |
| `DBTrailBehind` | 0.67 s loop | - | Behind him | 856 | live |
| `DBInPhaseRight` ± | 0.77 s loop | - | Hip to hip | 4218 | live |
| `DBMatchStride` ± | 0.70 s loop | - | Hip to hip at full speed | 4600 | live |
| `DBRecoverTopPosition` ± | 0.73 s | Burst 0.12, Over 0.43 | Getting over the top | 50 | live |
| `DBSqueezeBoundary` ± | 0.83 s | Lean 0.20, Hold 0.50 | Pinning him to the sideline | 47 | live |
| `DBLocateBallRight` ± | 0.77 s | Turn 0.13, Find 0.28, Track 0.50 | Finding the ball | 208 | live |
| `DBPlayThroughHands` ± | 0.73 s | Read 0.13, Contact 0.30, Off 0.45 | Never saw it, plays the hands | 13 | live |

### Losing the ball

- **Role:** The man who had it.
- **Starts:** The committed fumble, its reason, who hit him from where and his balance.
- **Ends:** Going for it, or a fall.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `FumbleHitRelease` ± | 0.77 s | Out 0.02, Empty 0.17, Look 0.33 | Hit from the front or side | 83 | live |
| `FumbleStripRelease` ± | 0.77 s | Out 0.02, Empty 0.13, Look 0.30 | Stripped from behind | 52 | live |
| `FumbleReachRecovery` ± | 0.83 s | Out 0.02, Reach 0.27, Down 0.47 | Falling, reaching after it | 51 | live |
| `FumbleQuarterbackHit` ± | 0.80 s | Out 0.02, Through 0.15, Look 0.33 | Quarterback hit in the pocket | 123 | live |
| `FumbleExchangeMiss` ± | 0.73 s | Out 0.02, Empty 0.13, Look 0.27 | Bad exchange | 14 | live |
| `FumbleDrop` | 0.70 s | Out 0.02, Down 0.17 | Nobody near | 7 | live |
| `FumbleStumbleRelease` ± | 0.90 s | Out 0.02, HandDown 0.30, Gather 0.60 | Stumbling | 40 | live |
| `FumbleRealization` ± | 0.90 s | Out 0.02, Pat 0.17, Look 0.37 | Only then notices it is gone | 2 | live |

### Going for the ball

- **Role:** Up to two men a side.
- **Starts:** `RecoverySnapshot`: technique, aim, when he can touch it and what came of it. The Hands mark falls on the committed tick.
- **Ends:** Up and running, a pile, or on the ground with it.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `RecoverFallForward` | 0.90 s | Sink 0.10, Hands 0.25, Knees 0.22, Tucked 0.45, Settle 0.77 | Falling on it | 28 | live |
| `RecoverFallRight` ± | 0.90 s | Sink 0.10, Hands 0.25, Tucked 0.45, Settle 0.77 | Falling on it to a side | 29 | live |
| `RecoverKneel` ± | 0.80 s | Hands 0.18, Tucked 0.35, Settle 0.67 | Down on a knee | 12 | live |
| `RecoverCollapse` ± | 0.87 s | Buckle 0.10, Hands 0.25, Tucked 0.47, Settle 0.73 | Off balance, folding over it | 2 | live |
| `RecoverDiveForward` | 0.93 s | Push 0.07, Hands 0.25, Drag 0.40, Tucked 0.57, Settle 0.80 | Dive | 183 | live |
| `RecoverDiveLateral` ± | 0.93 s | Push 0.07, Hands 0.25, Tucked 0.57, Settle 0.80 | Dive to the side | 12 | live |
| `RecoverSlide` ± | 0.93 s | Drop 0.10, Hands 0.27, Tucked 0.47, Settle 0.77 | Feet first | 66 | live |
| `RecoverReach` ± | 0.77 s | Hands 0.18, Drag 0.30, Tucked 0.47, Up 0.63 | Reaching from a crouch | 392 | live |
| `RecoverScoopRight` ± | 0.87 s | Low 0.12, Hands 0.22, Up 0.42, Tucked 0.58 | One hand, slow | 5 | live |
| `RecoverScoopTwoHand` | 0.87 s | Low 0.12, Hands 0.22, Up 0.42, Tucked 0.58 | Both hands | 5 | live |
| `RecoverScoopMoving` ± | 0.87 s | Low 0.12, Hands 0.22, Up 0.42, Tucked 0.58 | On the run | 91 | live |
| `RecoverScoopBounce` | 0.87 s | Low 0.12, Hands 0.22, Up 0.42, Tucked 0.58 | Off a bounce | 72 | live |
| `RecoverScoopTurn` ± | 0.87 s | Low 0.12, Hands 0.22, Up 0.42, Tucked 0.58 | Facing the wrong way | 34 | live |
| `RecoverScoopAccelerate` ± | 0.67 s | Punch 0.12, Drive 0.30 | Up with it, nobody near | 53 | live |
| `RecoverReachMissRight` ± | 0.73 s | Miss 0.02, Look 0.20, Up 0.57 | Reach that missed | 165 | live |
| `RecoverDiveMiss` ± | 0.97 s | Miss 0.02, Slap 0.12, Look 0.30, Push 0.57 | Dive that missed | 342 | live |
| `RecoverScoopMiss` ± | 0.70 s | Miss 0.02, Through 0.13, Look 0.27 | Scoop that missed | 16 | live |
| `RecoverBobble` ± | 0.83 s | Miss 0.02, Again 0.15, Gone 0.30, Look 0.47 | Through his hands | 17 | live |
| `RecoverBounceAway` ± | 0.83 s | Miss 0.02, Swat 0.13, Look 0.33 | It hopped away | 29 | live |
| `RecoverCollisionMiss` ± | 0.93 s | Miss 0.02, Knocked 0.13, Settle 0.43 | Hit as he got there | 49 | live |
| `RecoverOverrun` ± | 0.73 s | Miss 0.02, Past 0.13, Turn 0.33 | Ran past it | 12 | live |
| `RecoverSecondAttempt` ± | 0.80 s | Hands 0.18, Drag 0.33, Tucked 0.53 | Goes again | 8 | live |

### On top of the ball

- **Role:** Everybody with a hand on it.
- **Starts:** The men committed to the contest, their order and the angle between them.
- **Ends:** Up after the whistle.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `TwoPlayerRecoveryOpposedFirst` ± | 1.00 s | Grip 0.02, Pull 0.33, Turn 0.67 | Two men, from opposite sides | 8 | live |
| `TwoPlayerRecoveryOpposedSecond` ± | 1.00 s | Grip 0.02, Pull 0.33, Turn 0.67 | The second man | 14 | live |
| `TwoPlayerRecoverySideFirst` ± | 1.03 s loop | - | Two men, from the side | 4 | live |
| `TwoPlayerRecoverySideSecond` ± | 1.03 s loop | - | The second man | 11 | live |
| `TwoPlayerRecoveryReachFirst` ± | 0.97 s loop | - | Two men, from the same side | 85 | live |
| `TwoPlayerRecoveryReachSecond` ± | 0.97 s loop | - | The second man | 54 | live |
| `RecoveryDiveContestFirst` ± | 0.67 s | Jolt 0.10, Hold 0.33 | Struck by a man diving in | 47 | live |
| `RecoveryDiveContestSecond` ± | 0.93 s | Push 0.07, Hands 0.25, Settle 0.60 | Diving in | 445 | live |
| `RecoverySecureUnderContact` ± | 1.07 s loop | - | Curled round it | 228 | live |
| `RecoveryThreePlayerPileFirst` ± | 1.17 s loop | - | Bottom of three | 43 | live |
| `RecoveryThreePlayerPileSecond` ± | 1.17 s loop | - | Second of three | 47 | live |
| `RecoveryThreePlayerPileThird` ± | 1.17 s loop | - | Top of three | 38 | live |
| `RecoveryPileArrival` ± | 0.83 s | Slow 0.10, Hands 0.25, Settle 0.57 | Dropping on at a walk | 72 | live |
| `RecoveryPileSettle` ± | 1.00 s | Ease 0.13, Still 0.50 | It is decided; he lies there | 156 | live |
| `RecoveryPileSeparation` ± | 1.03 s | Push 0.20, Off 0.47, Knee 0.80 | Getting off | 156 | live |

### Backs: finding him

- **Role:** Back kept in.
- **Starts:** `BackReadSnapshot`: whom he has seen and since when.
- **Ends:** The block, the chip or the release.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `RBProtectReady` | 1.40 s loop | - | Set and reading | 863 | live |
| `RBProtectScanRight` ± | 1.20 s | Look 0.23, Back 0.87 | Looking the other way | 535 | live |
| `RBProtectStepUp` ± | 0.57 s | Step 0.10, Plant 0.23, Set 0.40 | Up to meet him | 340 | live |
| `RBProtectShuffleRight` ± | 0.50 s loop | Load 0.05, Lead 0.15, Replace 0.25 | Sliding across | 270 | live |
| `RBProtectCrossFace` ± | 0.67 s | Turn 0.12, Cross 0.27, Square 0.50 | Across the quarterback | 14 | live |
| `RBProtectSquareUp` | 0.57 s | See 0.08, Sink 0.20, Set 0.32 | Square, just before | 194 | live |
| `RBProtectAdjust` ± | 0.50 s | Shift 0.13, Set 0.33 | Somebody else comes | 58 | live |
| `RBProtectRecover` ± | 0.63 s | Catch 0.15, Set 0.43 | The rusher has gone; feet back under him | 14 | live |

### Backs: the block

- **Role:** Back and rusher.
- **Starts:** The committed block, its leverage and how it finished. Both halves start together.
- **Ends:** He holds him, loses him, or goes down.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `RBBlockStrike` | 0.60 s | Contact 0.02, Give 0.15, Set 0.43 | The blow | 53 | live |
| `BlitzStruck` | 0.60 s | Contact 0.02, Give 0.15, Set 0.43 | The rusher's half | 51 | live |
| `RBBlockAbsorb` ± | 0.73 s | Contact 0.02, Fold 0.17, Set 0.53 | Taking a bull rush | 261 | live |
| `BlitzAbsorbed` ± | 0.73 s | Contact 0.02, Fold 0.17, Set 0.53 | The rusher's half | 261 | live |
| `RBBlockAnchor` | 0.97 s loop | - | Holding | 22 | live |
| `RBBlockDrive` | 0.80 s loop | - | Winning | 27 | live |
| `RBBlockLoseGround` | 0.67 s loop | - | Giving ground | 33 | live |
| `RBBlockRedirectRight` ± | 0.70 s | Contact 0.02, Turn 0.20, By 0.47 | Turning him | 59 | live |
| `BlitzRedirectedRight` ± | 0.70 s | Contact 0.02, Turn 0.20, By 0.47 | The rusher's half | 59 | live |
| `RBBlockPushPast` ± | 0.67 s | Contact 0.02, Push 0.18, By 0.37 | Steering him past | 76 | live |
| `BlitzPushedPast` ± | 0.67 s | Contact 0.02, Push 0.18, By 0.37 | The rusher's half | 76 | live |
| `RBBlockCollapse` | 1.10 s | Lift 0.13, LoserOff 0.40, Loss 0.43, WinnerOff 0.48, Land 0.67 | Run over | 7 | live |
| `BlitzRunsOver` | 1.10 s | Lift 0.13, LoserOff 0.40, Loss 0.43, WinnerOff 0.48, Land 0.67 | The rusher's half | 7 | live |
| `RBBlockMiss` ± | 0.67 s | Swing 0.10, Past 0.23, Look 0.40 | Missed him | 46 | live |
| `RBBlockRecover` ± | 0.67 s | Catch 0.13, Again 0.40 | Beaten, turning after him | 1 | live |

### Backs: cut and chip

- **Role:** Back and rusher.
- **Starts:** `BackBlockSnapshot`: style, contact tick and outcome.
- **Ends:** Up again, or out on a route.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `RBCutBlockFront` | 0.87 s | Sink 0.08, Contact 0.23, Land 0.37, Settle 0.67 | Cut, straight | 25 | live |
| `RBCutBlockAngleRight` ± | 0.87 s | Sink 0.08, Contact 0.23, Land 0.37, Settle 0.67 | Cut, across | 38 | live |
| `RBCutBlockMiss` ± | 0.83 s | Miss 0.02, Flat 0.13, Look 0.33, Push 0.57 | Nobody there | 7 | live |
| `RBCutBlockAvoided` ± | 0.83 s | Miss 0.02, Turn 0.27, Push 0.53 | The rusher got round or over | 18 | live |
| `RBCutBlockRecover` ± | 0.90 s | Push 0.17, Knee 0.43, Up 0.73 | Getting up | 63 | live |
| `DefenderCutAvoid` ± | 0.63 s | See 0.05, Contact 0.10, By 0.33 | Rusher steps round | 14 | live |
| `DefenderCutHurdle` ± | 0.73 s | Plant 0.03, Contact 0.12, Top 0.22, Land 0.40 | Rusher jumps it | 4 | live |
| `DefenderCutStumble` ± | 0.93 s | Contact 0.02, Trip 0.13, HandDown 0.33, Gather 0.63 | Rusher stumbles | 15 | live |
| `DefenderCutFall` ± | 0.97 s | Contact 0.02, Over 0.15, Land 0.40, Settle 0.73 | Rusher goes down | 18 | live |
| `DefenderCutRecover` ± | 0.80 s | Knee 0.23, Up 0.53 | Rusher getting up | 18 | live |
| `RBChipRight` ± | 0.63 s | Load 0.07, Contact 0.13, Off 0.25, Go 0.40 | Chip in passing | 18 | live |
| `RBChipShoulder` ± | 0.63 s | Load 0.07, Contact 0.13, Off 0.25, Go 0.40 | Chip at a run | 6 | live |
| `RBChipHand` ± | 0.57 s | Load 0.05, Contact 0.12, Off 0.20, Go 0.33 | Chip with a hand | 13 | live |
| `RBChipRedirect` ± | 0.67 s | Load 0.07, Contact 0.13, Off 0.25, Go 0.40 | Chip that turns him | 18 | live |
| `RBChipMiss` ± | 0.63 s | Swing 0.12, Go 0.37 | Chip that misses | 13 | live |
| `RBChipReleaseFlat` ± | 0.67 s | Off 0.08, Turn 0.23, Go 0.43 | From the chip to the flat | 4 | live |
| `RBChipReleaseMiddle` ± | 0.67 s | Off 0.08, Up 0.23, Go 0.43 | From the chip upfield | 23 | live |
| `RBCheckAndRelease` ± | 0.80 s | Look 0.15, Clear 0.30, Go 0.50 | Nobody came | 428 | live |
| `RusherChipped` ± | 0.67 s | Contact 0.02, Knocked 0.12, Again 0.43 | The rusher's half | 55 | live |

### Backs: draw

- **Role:** Back on a draw.
- **Starts:** The called draw, before the exchange. The take itself is `RBTakeDraw`.
- **Ends:** The exchange.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `RBDrawPassSet` ± | 0.57 s | Step 0.12, Set 0.33 | Shows pass | 12 | live |
| `RBDrawScan` ± | 1.00 s | Look 0.20, Back 0.73 | Shows a read | 5 | live |
| `RBDrawDelay` ± | 0.60 s | Shift 0.20, Open 0.47 | Waits | 7 | live |
| `RBDrawAccelerate` ± | 0.70 s | Read 0.10, Punch 0.23, Drive 0.43 | Goes, with the ball | 8 | live |

### After the whistle: stops and first downs

- **Role:** Runner, defenders.
- **Starts:** The story of the play. Which man and which clip come from his temperament and a seeded roll.
- **Ends:** The walk back.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `FirstDownPoint` ± | 1.20 s | Raise 0.27, Point 0.50, Lower 0.83 | First down, a point | 18 | game |
| `FirstDownArmSweep` ± | 1.33 s | Raise 0.23, Point 0.57, Lower 0.93 | First down, whole arm | 17 | game |
| `FirstDownBallPoint` ± | 1.23 s | Raise 0.23, Point 0.47, Lower 0.83 | First down, the ball | 32 | game |
| `FirstDownChestTap` ± | 0.97 s | Tap 0.27, Again 0.45 | First down, chest | 19 | game |
| `FirstDownNod` | 0.67 s | Nod 0.17, Again 0.37 | First down, a nod | 8 | game |
| `FirstDownGetUpSignal` ± | 1.60 s | Point 0.57, Rise 1.10, Stand 1.53 | Signals while getting up | 91 | game |
| `SackChestPound` | 1.40 s | Pound 0.33, Again 0.53, Roar 0.77 | Sack | 24 | game |
| `SackFlex` | 1.53 s | Set 0.37, Hold 0.57, Drop 1.10 | Sack | 10 | game |
| `SackPointDown` ± | 1.10 s | Point 0.33, Hold 0.67 | Sack | 10 | game |
| `SackTeamGesture` ± | 1.23 s | Call 0.30, Pump 0.57, Again 0.77 | Sack, to the others | 46 | game |
| `SackGetUpCelebrate` ± | 1.73 s | Rise 0.57, Pump 0.97, Stand 1.63 | Sack, on the way up | 27 | game |
| `TackleForLossReaction` ± | 0.97 s | Fist 0.27, Down 0.50 | Tackle behind the line | 38 | game |
| `DefensiveStopSignal` | 1.03 s | Out 0.30, Hold 0.57 | Third-down stop | 36 | game |
| `FourthDownStop` ± | 1.80 s | Point 0.40, Fists 0.87, Roar 1.07 | Fourth-down stop | 12 | game |
| `DefensiveHype` | 1.53 s | Lift 0.37, Again 0.67, Third 0.97 | To the crowd | 27 | game |
| `DefensiveHeadNod` ± | 0.77 s | Nod 0.20, Again 0.40 | Small stop | 57 | game |

### After the whistle: a pass that was not caught

- **Role:** Defender, receiver.
- **Starts:** Who broke it up, dropped it, was beaten or had it in his hands.
- **Ends:** The walk back.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `PassBreakupIncompleteSignal` | 1.10 s | Cross 0.17, Out 0.30, Again 0.60 | Incomplete | 2 | game |
| `PassBreakupFingerWag` ± | 1.27 s | Up 0.27, Wag 0.40 | Not here | 3 | game |
| `PassBreakupChestTap` ± | 0.83 s | Tap 0.23, Again 0.40 | Chest | 1 | sheet only |
| `PassBreakupPoint` ± | 0.97 s | Point 0.30, Hold 0.53 | Points | 4 | game |
| `PassBreakupTeammateReaction` ± | 1.00 s | Clap 0.27, Again 0.43, Third 0.60 | A teammate likes it | 9 | game |
| `PassBreakupRecovery` ± | 0.73 s | Gather 0.23, Stand 0.57 | Getting his balance back | 0 | sheet only |
| `MissedInterceptionFrustration` | 1.60 s | Look 0.20, Clasp 0.57, Drop 1.10 | Dropped an interception | 63 | game |
| `CoverageBeatenFrustration` ± | 1.37 s | Look 0.23, Slap 0.63 | Gave up a long one | 20 | game |
| `ReceiverDropFrustration` | 1.53 s | Look 0.23, Down 0.67, Shake 0.97 | Dropped it | 6 | game |
| `ReceiverMissedCatch` | 1.10 s | Reach 0.02, Drop 0.40 | Could not reach it | 29 | game |
| `ReceiverHandsUp` | 1.00 s | Out 0.27, Hold 0.53 | Wanted a flag | 10 | game |
| `ReceiverHeadShake` | 0.90 s | Shake 0.20 | Shakes his head | 32 | game |
| `ReceiverLookBack` ± | 0.97 s | Turn 0.27, Hold 0.57 | Looks back at the passer | 8 | game |
| `ReceiverSelfTap` ± | 0.83 s | Tap 0.25, Again 0.42 | My fault | 4 | game |

### After the whistle: the offense

- **Role:** Quarterback, lineman, runner.
- **Starts:** A sack, a miss, a loss, a fumble or a turnover.
- **Ends:** The walk back.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `QBIncompleteReaction` | 0.90 s | Drop 0.23 | Incomplete | 72 | game |
| `QBMissedThrowReaction` ± | 1.30 s | Show 0.27, Slap 0.73 | Missed him | 27 | game |
| `QBPressureFrustration` ± | 1.40 s | Hands 0.30, Point 0.73 | Pressured or sacked | 29 | game |
| `QBCommunicateReceiver` ± | 1.73 s | Point 0.30, Draw 0.73 | Shows the route | 44 | game |
| `QBEncourageTeammate` ± | 1.07 s | Clap 0.30, Point 0.70 | Claps for him | 9 | game |
| `LinemanMissedBlock` ± | 1.53 s | Look 0.30, Settle 0.87 | His man got the sack | 52 | game |
| `RunnerStoppedShort` ± | 1.67 s | Look 0.27, Shake 0.67, Rise 1.20, Stand 1.60 | Short of the sticks | 23 | game |
| `FumbleFrustration` | 1.63 s | Hands 0.37, Slap 0.87 | Lost the ball | 7 | game |
| `TurnoverDisappointment` ± | 1.73 s | Hips 0.40, Turn 1.00 | They have the ball | 64 | game |

### After the whistle: two men

- **Role:** Teammates.
- **Starts:** Somebody down near a teammate, or something to celebrate, and time for it. The one who goes walks to where the other really is; hands are pulled together at the Clasp or Touch mark.
- **Ends:** The walk back.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `TeammateHelpUpProneHelper` | 1.47 s | Offer 0.27, Contact 0.43, Pull 0.60, Rise 0.97, Release 1.17, Stand 1.40 | Helped up off his front | 57 | game |
| `TeammateHelpUpProneHelped` | 1.47 s | Offer 0.27, Contact 0.43, Pull 0.60, Rise 0.97, Release 1.17, Stand 1.40 | The other man | 57 | game |
| `TeammateHelpUpSeatedHelper` | 1.47 s | Offer 0.27, Contact 0.43, Pull 0.60, Rise 0.97, Release 1.17, Stand 1.40 | Helped up from sitting | 53 | game |
| `TeammateHelpUpSeatedHelped` | 1.47 s | Offer 0.27, Contact 0.43, Pull 0.60, Rise 0.97, Release 1.17, Stand 1.40 | The other man | 53 | game |
| `TeammateHelpUpKneelingHelper` | 1.40 s | Offer 0.27, Contact 0.43, Pull 0.60, Rise 0.97, Release 1.17, Stand 1.40 | Helped up from a knee | 33 | game |
| `TeammateHelpUpKneelingHelped` | 1.40 s | Offer 0.27, Contact 0.43, Pull 0.60, Rise 0.97, Release 1.17, Stand 1.40 | The other man | 33 | game |
| `TeammateHandSlapFirst` | 0.77 s | Contact 0.27 | Hand slap | 10 | game |
| `TeammateHandSlapSecond` | 0.77 s | Contact 0.27 | The other man | 10 | game |
| `TeammateLowFiveFirst` | 0.80 s | Contact 0.30 | Low five | 16 | game |
| `TeammateLowFiveSecond` | 0.80 s | Contact 0.30 | The other man | 16 | game |
| `TeammateHighFiveFirst` | 0.97 s | Contact 0.37 | High five | 0 | sheet only |
| `TeammateHighFiveSecond` | 0.97 s | Contact 0.37 | The other man | 0 | sheet only |
| `TeammateShoulderBumpFirst` ± | 1.00 s | Contact 0.33, Land 0.50 | Shoulder bump | 6 | game |
| `TeammateShoulderBumpSecond` ± | 1.00 s | Contact 0.33, Land 0.50 | The other man | 6 | game |
| `TeammateHelmetTapFirst` | 0.93 s | Contact 0.30, Again 0.47 | Helmet tap | 1 | game |
| `TeammateHelmetTapSecond` | 0.93 s | Contact 0.30, Again 0.47 | The other man | 1 | game |
| `TeammateBackPatFirst` | 1.00 s | Contact 0.30, Again 0.50 | Pat on the back | 2 | game |
| `TeammateBackPatSecond` | 1.00 s | Contact 0.30, Again 0.50 | The other man | 2 | game |
| `TeammateEncouragementFirst` | 1.73 s | Contact 0.33, Release 1.27 | A word after a mistake | 1 | game |
| `TeammateEncouragementSecond` | 1.73 s | Contact 0.33, Release 1.27 | The other man | 1 | game |
| `TeammateCelebrateTogetherFirst` | 1.60 s | Contact 0.33, Fists 0.77 | Celebrating together | 45 | game |
| `TeammateCelebrateTogetherSecond` | 1.60 s | Contact 0.33, Fists 0.77 | The other man | 45 | game |

### After the whistle: getting back

- **Role:** Everybody.
- **Starts:** How he was left lying, how tired he is, how much time there is.
- **Ends:** The huddle or the line.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `WalkBackToHuddle` | 1.03 s loop | - | Arms of a walk | 6379 | game |
| `JogBackToHuddle` | 0.73 s loop | - | Arms of a jog | 85 | game |
| `WalkToLine` | 0.97 s loop | - | Walking to the ball | 6710 | game |
| `TurnAndReset` ± | 0.80 s | Turn 0.20, Set 0.57 | Turns round | 493 | game |
| `HandsOnHips` | 2.50 s loop | - | Tired | 634 | game |
| `HandsOnKnees` | 2.20 s loop | - | Very tired | 115 | game |
| `CatchBreath` ± | 2.00 s loop | - | Tired, standing | 67 | game |
| `AdjustGloves` | 1.60 s | Pull 0.40, Other 0.97 | Gloves | 441 | game |
| `AdjustShoulderPads` | 1.30 s | Grab 0.30, Hitch 0.53 | Pads | 959 | game |
| `AdjustHelmet` ± | 1.20 s | Grab 0.30, Set 0.57 | Helmet | 687 | game |
| `ShakeOutArms` | 1.17 s | Shake 0.20 | Shakes out his arms | 738 | game |
| `BrushOffJersey` ± | 1.23 s | Brush 0.27, Again 0.53 | Brushes himself off | 68 | game |
| `LookToSideline` ± | 1.27 s | Look 0.27, Back 0.93 | Looks for the call | 328 | game |
| `CommunicateAssignment` ± | 1.53 s | Point 0.30, Other 0.77 | Talks it over | 502 | game |
| `PointToTeammate` ± | 0.87 s | Point 0.27, Nod 0.50 | Points at somebody | 693 | game |
| `StandFromKneel` ± | 0.97 s | Push 0.23, Rise 0.57, Stand 0.90 | Up from a knee | 4 | sheet only |
| `RollToKneel` ± | 1.10 s | Roll 0.23, Knee 0.80 | Rolls to a knee | 24 | game |
| `SlowGetUp` ± | 2.20 s | Push 0.50, Knee 1.10, Rise 1.67, Stand 2.13 | Takes his time | 46 | game |
| `QuickGetUp` ± | 0.83 s | Push 0.10, Knee 0.33, Rise 0.57, Stand 0.80 | Pops up | 379 | game |

## Ball handling, special teams and two-man plays

All new in this pass unless a row says otherwise, and all wired into practice and exhibition.

- **Marks** are the release, contact, catch and exchange times the client plans with (`player-contact.markers.json`).
- **Starts** is how often the clip was started, either side, in 1,429 scrimmage plays, 255 plays with a left-handed quarterback and 865 live kicks, run by the computer. Many were chosen to bring up rare cases, so the counts show reach and not how common something is. `--tackle-lab --coverage` produces them.
- Zero starts means the clip was not reached in that sample. The lab has no pre-snap clock and no human, so signals and called throwaways cannot come up there.

### Quarterback: at the line

- **Role:** Quarterback.
- **Starts:** Before the snap, in an exhibition. Stances by formation; signals on a clock (0.8 s, then every 1.6 s, shotgun only) or because something was called.
- **Ends:** The snap takes over from any frame.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `QBShotgun` | 2.20 s loop | - | Waiting in the shotgun | 1167 | live |
| `QBUnderCenter` | 2.20 s loop | - | Waiting under center | 517 | live |
| `QBSurvey` | 2.50 s | One 0.40, Two 1.20, Deep 1.87 | First look across the defense | 0 | game |
| `QBCadence` | 1.60 s | One 0.17, Two 0.57, Three 0.97 | Calling the count | 0 | sheet only |
| `QBPoint` ± | 1.30 s | Out 0.23, Jab 0.63 | Pointing out a defender; a hot route to that side | 0 | live |
| `QBClap` | 0.57 s | Apart 0.13, Clap 0.22 | Clap for the ball | 0 | sheet only |
| `QBLegLift` | 0.77 s | Up 0.23, Down 0.43 | Foot raised for the snap or motion | 0 | sheet only |
| `QBAudible` | 2.10 s | Right 0.50, Left 1.27 | The play has been changed | 0 | sheet only |
| `QBProtection` ± | 1.40 s | Tap 0.23, Wave 0.60 | The protection has been slid | 0 | sheet only |

### Quarterback: snap

- **Role:** Quarterback, center.
- **Starts:** The snap, by formation and the committed `SnapKind`.
- **Ends:** Ball in both hands, then the exchange or the drop.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `CenterStance` | 1.80 s loop | - | Center over the ball | 1684 | live |
| `CenterSnapGun` | 0.57 s | Release 0.08, Up 0.27 | Center, shotgun snap, into his block | 1167 | live |
| `CenterSnapUnder` | 0.57 s | Release 0.13, Up 0.30 | Center, direct snap, into his block | 517 | live |
| `QBSnapUnder` ± | 0.47 s | Secure 0.13, Away 0.23 | Under center, opening to the back's side or his arm side | 517 | live |
| `QBSnapGun` | 0.63 s | Reach 0.18, Secure 0.33 | Clean shotgun snap | 1109 | live |
| `QBSnapHigh` | 0.73 s | Reach 0.18, Secure 0.33 | Snap over his face | 19 | live |
| `QBSnapLow` | 0.80 s | Reach 0.18, Secure 0.33 | Snap at his shins | 14 | live |
| `QBSnapWide` ± | 0.73 s | Reach 0.18, Secure 0.33 | Snap outside his frame | 13 | live |
| `QBSnapBobble` | 0.93 s | Reach 0.18, Secure 0.33, Pop 0.37, Caught 0.67 | Clean snap that he juggles | 12 | live |

### Quarterback: pocket

- **Role:** Quarterback.
- **Starts:** Committed movement: a drop above 1.9 m/s, set below 1.1 m/s, a roll when most of his speed is sideways. Pressure is the nearest free man.
- **Ends:** Throw, tuck, exchange or tackle.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `QBDropCross` ± | 0.73 s loop | Cross 0.38 | Crossover drop, with the feet planted to the turf | 90 | live |
| `QBSet` ± | 0.40 s | Sit 0.13, Ready 0.30 | Last step of the drop | 135 | live |
| `QBPocketIdle` ± | 1.73 s loop | - | Set and reading | 1262 | live |
| `QBPocketAlert` ± | 1.10 s loop | - | A rusher within 2.3 m | 43 | live |
| `QBPocketClimb` ± | 0.80 s loop | - | Moving up at 0.35 m/s or more | 311 | live |
| `QBHitch` ± | 0.40 s | Gather 0.10, Up 0.22 | Up into the throw after waiting | 490 | live |
| `QBRollLook` ± | 0.67 s loop | - | Rolling out, eyes downfield | 261 | live |
| `QBDuck` ± | 0.57 s | Under 0.17, Up 0.40 | A committed miss: he goes under the arm | 1 | live |
| `QBSlip` ± | 0.50 s | Away 0.15 | A committed miss: he pulls his shoulder away | 0 | live |
| `QBBrace` ± | 0.43 s | Cover 0.10 | A rusher closing within 1.7 m | 4 | live |
| `QBTuck` ± | 0.43 s | Down 0.13, Tucked 0.27 | Becoming a runner | 211 | live |
| `QBPumpShort` ± | 0.67 s | Separate 0.07, Stop 0.22, Regrip 0.33 | Pump fake at a man within 17 m | 21 | sheet only |
| `QBPumpDeep` ± | 0.97 s | Separate 0.07, Stop 0.35, Regrip 0.47 | Pump fake beyond 17 m | 62 | live |

### Quarterback: throws

- **Role:** Quarterback.
- **Starts:** A committed `PassPreparing`. The clip is started so its Release mark falls on the committed release tick.
- **Ends:** Follow-through, or into a run when he has somewhere to be.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `QBThrowQuick` ± | 0.60 s | Separate 0.05, Plant 0.13, Release 0.22, Follow 0.32 | Under 13 m | 30 | live |
| `QBThrowShort` ± | 0.90 s | Separate 0.07, Plant 0.13, Release 0.27, Follow 0.37 | 13 to 18 m | 14 | live |
| `QBThrowIntermediate` ± | 0.97 s | Separate 0.10, Plant 0.20, Release 0.33, Follow 0.43 | 18 m and more | 258 | live |
| `QBThrowDeep` ± | 1.05 s | Separate 0.10, Plant 0.28, Release 0.42, Follow 0.52 | Beyond 34 m, or a lob beyond 27 m | 41 | live |
| `QBThrowTouch` ± | 0.95 s | Separate 0.08, Plant 0.18, Release 0.32, Follow 0.42 | 18 to 24 m with touch | 11 | live |
| `QBThrowBullet` ± | 0.92 s | Separate 0.07, Plant 0.15, Release 0.28, Follow 0.38 | Bullet pass up to 27 m | 97 | live |
| `QBThrowLob` ± | 1.00 s | Separate 0.10, Plant 0.23, Release 0.37, Follow 0.47 | Lob up to 27 m | 0 | sheet only |
| `QBThrowScreen` ± | 0.67 s | Separate 0.07, Plant 0.15, Release 0.23, Follow 0.33 | Behind the line, 4.5 m and more | 33 | live |
| `QBThrowShovel` ± | 0.60 s | Separate 0.13, Release 0.22, Follow 0.32 | Behind the line within 4.5 m, or under pressure within 6 m | 2 | live |
| `QBThrowHitch` ± | 0.97 s | Separate 0.10, Plant 0.20, Release 0.33, Follow 0.43 | After 0.7 s set, up to 24 m | 8 | live |
| `QBThrowStepUp` ± | 0.92 s | Separate 0.07, Plant 0.15, Release 0.28, Follow 0.38 | Climbing the pocket | 19 | live |
| `QBThrowPull` ± | 0.63 s | Separate 0.08, Plant 0.17, Release 0.23, Follow 0.33 | Run-pass option: out of the back's belly | 76 | live |
| `QBThrowPressure` ± | 0.67 s | Separate 0.05, Plant 0.12, Release 0.20, Follow 0.30 | A man within 2.9 m | 47 | live |
| `QBThrowBackFoot` ± | 0.77 s | Separate 0.07, Plant 0.15, Release 0.28, Follow 0.38 | A man in the way within 2.9 m, over 9 m | 20 | live |
| `QBThrowFallAway` ± | 0.80 s | Separate 0.07, Plant 0.15, Release 0.28, Follow 0.38 | Giving ground with a man within 2.9 m | 3 | live |
| `QBThrowLowSlot` ± | 0.90 s | Separate 0.07, Plant 0.13, Release 0.27, Follow 0.37 | Under 13 m around a man in the lane | 1 | sheet only |
| `QBThrowSidearm` ± | 0.92 s | Separate 0.07, Plant 0.15, Release 0.28, Follow 0.38 | Bullet around a man in the lane | 5 | sheet only |
| `QBThrowOnTheRun` ± | 0.57 s | Separate 0.05, Release 0.22, Follow 0.32 | Above 1.6 m/s, throwing the way he runs | 43 | live |
| `QBThrowRollout` ± | 0.70 s | Separate 0.07, Release 0.28, Follow 0.38 | Above 1.6 m/s, throwing to his arm side | 46 | live |
| `QBThrowAcrossBody` ± | 0.70 s | Separate 0.07, Release 0.28, Follow 0.38 | Above 1.6 m/s, back across himself | 5 | live |
| `QBThrowAway` ± | 0.70 s | Separate 0.07, Plant 0.12, Release 0.25, Follow 0.35 | No target, standing | 0 | sheet only |

### Exchanges: quarterback

- **Role:** Quarterback.
- **Starts:** The back is as far away in time as the clip is from its exchange. Both men run on one clock; the committed `HandoffCompleted` is the exchange frame.
- **Ends:** Fake carried out, drop or run. A pull and a give are the same clip until the ball does or does not leave.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `QBMeshReady` ± | 1.00 s loop | - | Carrying the ball to the mesh | 1644 | live |
| `QBGiveInside` ± | 0.80 s | Show 0.20, Separate 0.32, Exchange 0.40, Released 0.45, Tucked 0.42 | Inside run, under center | 128 | live |
| `QBGiveOutside` ± | 0.80 s | Show 0.20, Separate 0.32, Exchange 0.40, Released 0.45, Tucked 0.42 | Outside run, under center | 27 | live |
| `QBGivePistol` ± | 0.80 s | Show 0.22, Separate 0.32, Exchange 0.40, Released 0.45, Tucked 0.42 | Pistol | 55 | live |
| `QBGiveShotgun` ± | 0.80 s | Show 0.18, Separate 0.32, Exchange 0.40, Released 0.45, Tucked 0.42 | Shotgun, back crossing | 134 | live |
| `QBGiveCounter` ± | 0.80 s | Show 0.25, Separate 0.32, Exchange 0.40, Released 0.45, Tucked 0.42 | Counter | 66 | live |
| `QBGiveDraw` ± | 0.80 s | Show 0.27, Separate 0.32, Exchange 0.40, Released 0.45, Tucked 0.42 | Draw, after showing pass | 46 | live |
| `QBGiveStretch` ± | 0.80 s | Show 0.17, Separate 0.32, Exchange 0.40, Released 0.45, Tucked 0.42 | Stretch from the gun | 42 | live |
| `QBGiveJet` ± | 0.80 s | Show 0.15, Separate 0.32, Exchange 0.40, Released 0.45, Tucked 0.42 | Jet motion | 75 | live |
| `QBGiveRead` ± | 0.80 s | Show 0.23, Separate 0.32, Exchange 0.40, Released 0.45, Tucked 0.42 | Read option, eyes on the end | 65 | live |
| `QBPullShotgun` ± | 0.87 s | Show 0.18, Separate 0.32, Exchange 0.40, Regrip 0.57, Tucked 0.72 | Kept on a draw or run-pass option | 76 | live |
| `QBPullRead` ± | 0.87 s | Show 0.23, Separate 0.32, Exchange 0.40, Regrip 0.57, Tucked 0.72 | Kept on a read option | 22 | live |
| `QBFakeInside` ± | 0.90 s | Show 0.20, Separate 0.32, Exchange 0.40, Regrip 0.72 | Play action off the inside run | 120 | live |
| `QBFakeOutside` ± | 0.90 s | Show 0.20, Separate 0.32, Exchange 0.40, Regrip 0.72 | Play action off the outside run | 56 | live, left side |
| `QBFakePistol` ± | 0.90 s | Show 0.22, Separate 0.32, Exchange 0.40, Regrip 0.72 | Play action, pistol | 32 | live, left side |
| `QBFakeShotgun` ± | 0.90 s | Show 0.18, Separate 0.32, Exchange 0.40, Regrip 0.72 | Play action, shotgun | 25 | live |
| `QBFakeStretch` ± | 0.90 s | Show 0.17, Separate 0.32, Exchange 0.40, Regrip 0.72 | Play action off the stretch | 65 | live |
| `QBFakeJet` ± | 0.90 s | Show 0.15, Separate 0.32, Exchange 0.40, Regrip 0.72 | Play action off jet motion | 45 | live, left side |
| `QBGiveDropped` ± | 0.57 s | Lost 0.05, Look 0.15 | The ball is on the ground | 0 | sheet only |

### Exchanges: ball carrier

- **Role:** Running back, receiver on a jet.
- **Starts:** The same clock as the quarterback's half.
- **Ends:** Ball tucked in the arm the clip put it in, running.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `RBTakeInside` ± | 0.80 s | Open 0.22, Exchange 0.40, Shut 0.45, Tucked 0.70 | Inside pocket | 183 | live |
| `RBTakeOutside` ± | 0.70 s | Open 0.22, Exchange 0.40, Shut 0.45, Tucked 0.60 | Outside pocket | 69 | live |
| `RBTakeShotgun` ± | 0.73 s | Open 0.18, Exchange 0.40, Shut 0.45, Tucked 0.65 | Crossing the quarterback | 199 | live |
| `RBTakeCounter` ± | 0.73 s | Open 0.27, Exchange 0.40, Shut 0.45, Tucked 0.65 | After the counter step | 66 | live |
| `RBTakeDraw` ± | 0.73 s | Open 0.27, Exchange 0.40, Shut 0.45, Tucked 0.67 | Up from his pass set | 46 | live |
| `RBTakeJet` ± | 0.70 s | Open 0.25, Exchange 0.40, Shut 0.45, Tucked 0.60 | At full speed across | 75 | live |
| `RBTakeBobble` ± | 1.17 s | Open 0.22, Exchange 0.40, Pop 0.45, Caught 0.77, Tucked 1.03 | One take in five in traffic, one in fifty in the open, and every drop | 3 | live, left side |
| `RBFakeInside` ± | 1.23 s | Open 0.22, Exchange 0.40, Shut 0.45 | Arms closed on nothing, inside | 152 | live |
| `RBFakeOutside` ± | 1.23 s | Open 0.22, Exchange 0.40, Shut 0.45 | The same, outside | 121 | live |
| `RBFakeShotgun` ± | 1.23 s | Open 0.18, Exchange 0.40, Shut 0.45 | The same, crossing | 123 | live |
| `RBFakeJet` ± | 1.23 s | Open 0.25, Exchange 0.40, Shut 0.45 | The same, jet | 45 | live, left side |

### Pitches

- **Role:** Quarterback, running back.
- **Starts:** A committed `PitchStarted`; the ball leaves at the clip's Release mark.
- **Ends:** The back tucks it on the run.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `QBPitchUnder` ± | 0.50 s | Separate 0.05, Back 0.07, Release 0.17, Follow 0.25 | Toss under 3.4 m | 0 | sheet only |
| `QBPitchToss` ± | 0.57 s | Back 0.08, Release 0.18, Follow 0.27 | Toss sweep | 105 | live |
| `QBPitchOption` ± | 0.53 s | Separate 0.10, Release 0.17, Follow 0.23 | Speed option, on the run | 98 | live, left side |
| `QBPitchEmergency` ± | 0.57 s | Separate 0.05, Release 0.12, Follow 0.18 | Let go with a man on him | 0 | sheet only |
| `RBPitchCatch` ± | 0.87 s | Reach 0.15, Catch 0.33, Tucked 0.62 | At the belt | 104 | live, left side |
| `RBPitchHigh` ± | 0.90 s | Reach 0.15, Catch 0.33, Tucked 0.65 | Above 1.45 m | 0 | sheet only |
| `RBPitchLow` ± | 0.93 s | Reach 0.15, Catch 0.33, Tucked 0.67 | Below 0.92 m | 0 | sheet only |
| `RBPitchBehind` ± | 0.97 s | Reach 0.15, Catch 0.33, Tucked 0.67 | From behind him | 99 | live, left side |
| `RBPitchBobble` ± | 1.17 s | Reach 0.15, Catch 0.33, Pop 0.37, Caught 0.67, Tucked 0.90 | Taken at the second try | 0 | sheet only |
| `RBPitchDrop` ± | 0.73 s | Reach 0.15, Catch 0.33 | Dropped | 3 | live, left side |

### Returner: under the ball

- **Role:** Returner.
- **Starts:** A live kick in the air, by time to the ball, his speed and where it is from him. Legs run on their own; below 1.5 m/s he takes small steps.
- **Ends:** The catch, or the ball is let go.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `ReturnerReady` | 1.30 s loop | - | More than 2.9 s left | 617 | live |
| `ReturnerTrackHigh` | 1.40 s loop | - | Ball ahead of him | 1000 | live |
| `ReturnerTrackLeft` | 1.40 s loop | - | Ball to his left | 257 | live |
| `ReturnerTrackRight` | 1.40 s loop | - | Ball to his right | 222 | live |
| `ReturnerRetreat` ± | 0.73 s loop | - | Going back | 349 | live |
| `ReturnerShuffleLeft` | 0.67 s loop | - | Stepping left | 293 | live |
| `ReturnerShuffleRight` | 0.67 s loop | - | Stepping right | 213 | live |
| `ReturnerSettle` | 0.93 s loop | - | Under it, last 0.75 s | 335 | live |
| `ReturnerCallOff` | 0.83 s | Sweep 0.20, Back 0.63 | A teammate within 16 m: it is his | 23 | live |
| `ReturnFairCatchSignalLeft` | 1.23 s | Up 0.15, Down 1.03 | Fair catch signal, left arm | 91 | live |
| `ReturnFairCatchSignalRight` | 1.23 s | Up 0.15, Down 1.03 | Fair catch signal, right arm | 80 | live |
| `ReturnFairCatchSettle` | 1.00 s loop | - | Waiting after the signal | 182 | live |
| `ReturnLetBallGo` | 1.10 s | Wave 0.17, Done 0.87 | Lets it go into the end zone or out | 89 | live |
| `ReturnAvoidRollingBall` ± | 0.80 s | Pull 0.13 | Hops clear of a rolling ball | 9 | live |
| `ReturnerAvoidBall` | 0.77 s loop | - | Stands clear, waving others off | 9 | live |

### Returner: taking it

- **Role:** Returner.
- **Starts:** The committed catch, muff or pick-up. The catch is where the ball crosses his hands.
- **Ends:** Into the carry. All ball-carrier moves work from here.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `ReturnCatchBasket` | 0.87 s | Show 0.23, Catch 0.37, Tucked 0.70 | Dropping steeply, at the belt | 101 | live |
| `ReturnCatchChest` | 0.87 s | Show 0.23, Catch 0.37, Tucked 0.70 | At the numbers | 2 | not seen |
| `ReturnCatchHigh` | 0.87 s | Show 0.23, Catch 0.37, Tucked 0.70 | Above 1.5 m | 0 | live |
| `ReturnCatchLow` | 0.93 s | Show 0.23, Catch 0.37, Tucked 0.70 | Below 0.78 m | 1 | live |
| `ReturnCatchLateralLeft` | 0.87 s | Show 0.23, Catch 0.37, Tucked 0.70 | 0.34 m or more to his left | 1 | live |
| `ReturnCatchLateralRight` | 0.87 s | Show 0.23, Catch 0.37, Tucked 0.70 | 0.34 m or more to his right | 0 | not seen |
| `ReturnCatchRunning` | 0.83 s | Show 0.23, Catch 0.37, Tucked 0.70 | Above 2.2 m/s | 119 | live |
| `ReturnCatchOverShoulder` ± | 0.87 s | Show 0.23, Catch 0.37, Tucked 0.70 | Over his head, running back | 0 | live |
| `ReturnCatchBounce` | 0.97 s | Show 0.15, Catch 0.37, Tucked 0.77 | Off a bounce | 30 | live |
| `ReturnScoopGround` | 0.97 s | Show 0.17, Catch 0.37, Up 0.60, Tucked 0.77 | Off the turf | 65 | live |
| `ReturnCatchMuff` | 1.03 s | Show 0.23, Catch 0.37, Clap 0.43, Grab 0.57, Look 0.73 | Through his hands | 30 | live |
| `ReturnSecureBall` | 0.67 s | Covered 0.10, Tucked 0.47 | Tucking a ball he picked up | 13 | live |
| `ReturnFairCatchReceive` | 0.97 s | Show 0.23, Catch 0.37, Tucked 0.70 | After a signal | 171 | live |
| `ReturnFairCatchRecovery` | 1.33 s | Stand 0.27, Show 0.57 | Standing up after a fair catch | 160 | live |

### Kicker

- **Role:** Kicker.
- **Starts:** The committed operation. The clip is started so its Contact mark falls on the strike tick; `KickContactModifier` closes the last few centimetres to the ball.
- **Ends:** Balance step, then the simulation's movement.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `KickoffReady` ± | 2.33 s loop | - | Waiting behind the tee | 202 | live |
| `KickoffSignal` ± | 1.40 s | Up 0.30, Down 0.97 | Arm up to the referee | 0 | game |
| `KickerMeasure` ± | 2.00 s | Look 0.40, Swing 1.20 | Stepping off a place kick | 0 | game |
| `KickoffStandard` ± | 1.92 s | Contact 1.37, Go 0.07, Plant 1.27, Follow 1.50, Run 1.80 | Kickoff | 90 | live |
| `KickoffDeep` ± | 1.92 s | Contact 1.37, Go 0.07, Plant 1.27, Follow 1.50, Run 1.80 | Power above 0.92 | 20 | live |
| `KickoffSquib` ± | 1.92 s | Contact 1.37, Go 0.07, Plant 1.27, Follow 1.50, Run 1.80 | Low or soft | 24 | live |
| `KickoffCornerLeft` ± | 1.92 s | Contact 1.37, Go 0.07, Plant 1.27, Follow 1.50, Run 1.80 | Aimed left | 33 | live |
| `KickoffCornerRight` ± | 1.92 s | Contact 1.37, Go 0.07, Plant 1.27, Follow 1.50, Run 1.80 | Aimed right | 35 | live |
| `KickoffOnside` ± | 1.53 s | Contact 1.03, Go 0.07, Plant 0.92, Follow 1.13, Run 1.43 | Onside kick | 28 | live |
| `KickFieldGoalShort` ± | 1.47 s | Contact 0.77, Go 0.13, Plant 0.67, Follow 0.90, Recover 1.12 | Extra point, or under 34 yd | 26 | live |
| `KickFieldGoalStandard` ± | 1.47 s | Contact 0.77, Go 0.13, Plant 0.67, Follow 0.90, Recover 1.12 | 34 to 46 yd | 51 | live |
| `KickFieldGoalLong` ± | 1.50 s | Contact 0.80, Go 0.17, Plant 0.70, Follow 0.93, Recover 1.15 | 46 to 54 yd | 10 | live |
| `KickFieldGoalMax` ± | 1.57 s | Contact 0.80, Go 0.17, Plant 0.70, Follow 0.93, Recover 1.15 | 54 yd and more | 108 | live |
| `KickFieldGoalRushed` ± | 1.33 s | Contact 0.67, Go 0.03, Plant 0.57, Follow 0.80, Recover 1.02 | Bad snap, or a rusher on his way | 84 | live |

### Punter

- **Role:** Punter.
- **Starts:** The committed operation: snap, drop, strike.
- **Ends:** Balance step, then covering.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `PunterReceive` ± | 1.10 s | Catch 0.73 | Clean snap | 328 | live |
| `PunterReceiveHigh` | 1.27 s | Catch 0.73 | High | 6 | live |
| `PunterReceiveLow` | 1.27 s | Catch 0.73 | Low | 9 | live |
| `PunterReceiveRight` | 1.27 s | Catch 0.73 | Wide right | 7 | live |
| `PunterReceiveBobble` | 1.37 s | Catch 0.73, Pop 0.78, Caught 1.03 | Juggled | 6 | live |
| `PuntStandard` ± | 1.53 s | Contact 1.03, Separate 0.63, Release 0.72, Plant 0.80, Follow 1.17, Recover 1.40 | Punt | 205 | live |
| `PuntPooch` ± | 1.53 s | Contact 1.03, Separate 0.63, Release 0.72, Plant 0.80, Follow 1.17, Recover 1.40 | Power below 0.76 | 22 | live |
| `PuntCornerLeft` ± | 1.53 s | Contact 1.03, Separate 0.63, Release 0.72, Plant 0.80, Follow 1.17, Recover 1.40 | Aimed at the left corner | 40 | live |
| `PuntCornerRight` ± | 1.53 s | Contact 1.03, Separate 0.63, Release 0.72, Plant 0.80, Follow 1.17, Recover 1.40 | Aimed at the right corner | 39 | live |
| `PuntPressure` ± | 1.53 s | Contact 1.03, Separate 0.63, Release 0.72, Plant 0.80, Follow 1.17, Recover 1.40 | Bad snap, or a rusher on his way | 50 | live |
| `PuntAborted` ± | 0.67 s | See 0.08, Tucked 0.27 | A rusher gets there before the drop | 25 | live |

### Snapper, holder and rushers

- **Role:** Long snapper, holder, kick rusher.
- **Starts:** The same operation clock; jumps and blocks are committed.
- **Ends:** The snapper blocks, the holder gets up, the rusher lands.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `LongSnapPunt` | 0.73 s | Release 0.08, Up 0.27 | Snap to the punter | 356 | live |
| `HolderReceiveHigh` ± | 1.68 s | Catch 0.38, Down 0.80, Set 0.90 | High snap | 12 | live |
| `HolderReceiveLow` ± | 1.68 s | Catch 0.38, Down 0.80, Set 0.90 | Low snap | 12 | live |
| `HolderReceiveWide` ± | 1.68 s | Catch 0.38, Down 0.80, Set 0.90 | Snap outside him | 12 | not seen |
| `HolderReceiveTight` ± | 1.68 s | Catch 0.38, Down 0.80, Set 0.90 | Snap at his body | 12 | not seen |
| `HolderBobble` ± | 1.80 s | Catch 0.38, Down 0.92, Set 1.02, Fumble 0.43 | Juggled and still placed | 12 | live |
| `HolderRelease` ± | 1.10 s | Clear 0.07, Watch 0.33, Up 0.87 | Off the ball and up | 279 | live |
| `KickBlockJump` | 0.73 s | Off 0.05, Top 0.28, Down 0.57 | Lineman or edge jumps at a place kick | 137 | live |
| `PuntBlockReach` | 0.57 s | Reach 0.10, Block 0.18 | Rusher smothers a punt | 20 | live |

### Contested catches: receiver

- **Role:** Receiver, with a defender.
- **Starts:** Both men within 1.35 m of each other (1.55 m for a jump) as the ball arrives. Chosen as a pair, on one clock; the simulation rules on the ball.
- **Ends:** Won, lost or picked, then the run or the tackle.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `ContestSideReceiver` ± | 0.87 s | Show 0.17, Catch 0.33, Secure 0.52 | Defender alongside | 41 | live |
| `ContestOverReceiver` ± | 0.90 s | Show 0.17, Catch 0.33, Secure 0.52 | Defender deeper than him | 20 | live |
| `ContestRearReceiver` ± | 0.87 s | Show 0.17, Catch 0.33, Secure 0.52 | Defender on his back | 8 | live |
| `ContestFrontReceiver` ± | 0.87 s | Show 0.17, Catch 0.33, Secure 0.52 | Defender driving on the ball | 6 | live |
| `ContestHighReceiver` ± | 1.07 s | Load 0.18, Off 0.28, Catch 0.47, Land 0.73 | Both jump | 6 | live |
| `ContestMidairReceiver` ± | 1.13 s | Load 0.18, Off 0.28, Catch 0.47, Land 0.73, Hit 0.52 | Both jump, into each other | 2 | live |
| `ContestBrace` ± | 0.77 s | Show 0.17, Catch 0.33, Secure 0.52 | Folding over it before a hit | 15 | live |
| `ContestLost` ± | 0.77 s | Catch 0.00, Open 0.12 | It was knocked away or picked | 97 | live |

### Contested catches: defender

- **Role:** Defensive back, linebacker.
- **Starts:** The other half of the pair above.
- **Ends:** Back to pursuit, or running with an interception.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `ContestSideDefender` ± | 0.87 s | Show 0.17, Catch 0.33, Secure 0.52 | Reaching across from alongside | 44 | live |
| `ContestOverDefender` ± | 0.90 s | Show 0.17, Catch 0.33, Secure 0.52 | Turning round for it | 54 | live |
| `ContestRearDefender` ± | 0.87 s | Show 0.17, Catch 0.33, Secure 0.52 | Through the receiver's back shoulder | 15 | live |
| `ContestFrontDefender` ± | 0.87 s | Show 0.17, Catch 0.33, Secure 0.52 | Both hands in from ahead | 42 | live |
| `ContestBackDefender` ± | 0.97 s | Show 0.17, Catch 0.33, Secure 0.52 | Beaten by a back-shoulder throw | 9 | live |
| `ContestSidelineDefender` ± | 1.00 s | Show 0.20, Catch 0.37, Secure 0.53 | Inside a receiver at the boundary | 1 | live, left side |
| `ContestHighDefender` ± | 1.07 s | Load 0.18, Off 0.28, Catch 0.47, Land 0.73 | Both jump | 6 | live |
| `ContestMidairDefender` ± | 1.13 s | Load 0.18, Off 0.28, Catch 0.47, Land 0.73, Hit 0.52 | Both jump, into each other | 2 | live |
| `ContestPick` ± | 0.83 s | Catch 0.00, Secure 0.22 | Comes away with it | 12 | live |
| `ContestBeaten` ± | 0.77 s | Catch 0.00, Grab 0.22 | Grabs for the man who caught it | 52 | live |

### Pancakes and collapses: winner

- **Role:** Blocker, or rusher.
- **Starts:** A committed `BlockFinish`: who has lost, which way and when he goes down. Both halves start on that tick.
- **Ends:** The winner runs on when the loser goes down.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `PancakeDrive` | 1.17 s | Coil 0.13, Extend 0.30, LoserOff 0.42, Loss 0.50, WinnerOff 0.58, Land 0.77 | Driven straight back | 55 | live |
| `PancakeLift` ± | 1.20 s | Sink 0.15, LoserOff 0.28, Lift 0.32, Loss 0.50, WinnerOff 0.55, Land 0.77 | Lifted by a man lower than him | 51 | live |
| `PancakeSide` ± | 1.13 s | Turn 0.17, LoserOff 0.32, Tip 0.33, Loss 0.50, WinnerOff 0.57, Land 0.75 | Turned and put down sideways | 51 | live |
| `PancakeSlip` ± | 1.10 s | Give 0.10, LoserOff 0.17, Snatch 0.22, WinnerOff 0.30, Loss 0.40, Land 0.63 | Defender lunged and missed | 61 | live |
| `PancakeOpen` | 0.77 s | Hit 0.02, LoserOff 0.00, WinnerOff 0.13, Loss 0.18, Land 0.47 | Open-field block at speed | 122 | live |
| `PancakeDouble` ± | 1.17 s | Sink 0.17, Extend 0.33, LoserOff 0.00, Loss 0.50, WinnerOff 0.57, Climb 0.77 | One of two blockers on a man | 52 | live |
| `PancakeBoth` ± | 1.17 s | Coil 0.13, Extend 0.30, LoserOff 0.42, Loss 0.50, WinnerOff 0.58, Land 0.77 | Both go down | 21 | live |
| `BullCollapse` | 1.27 s | Lift 0.20, Walk 0.38, LoserOff 0.53, Loss 0.57, WinnerOff 0.62, Land 0.80 | Rusher walks the blocker down | 99 | live |
| `RushThrow` ± | 1.10 s | Load 0.13, LoserOff 0.22, Throw 0.25, WinnerOff 0.30, Loss 0.33, Down 0.53, Up 0.83 | Rusher throws him aside | 82 | live |

### Pancakes and collapses: loser

- **Role:** Defender, or blocker.
- **Starts:** The other half of the pair above.
- **Ends:** The articulated body takes the fall over from the clip's own pose and speed. `BlockerThrown` stays on his feet.

| Clip | Length | Marks, seconds | Used for | Starts | Seen |
|---|---:|---|---|---:|---|
| `PancakeDriveLoser` | 1.17 s | Coil 0.13, Extend 0.30, LoserOff 0.42, Loss 0.50, WinnerOff 0.58, Land 0.77 | Driven straight back | 55 | live |
| `PancakeLiftLoser` ± | 1.20 s | Sink 0.15, LoserOff 0.28, Lift 0.32, Loss 0.50, WinnerOff 0.55, Land 0.77 | Lifted | 51 | live |
| `PancakeSideLoser` ± | 1.13 s | Turn 0.17, LoserOff 0.32, Tip 0.33, Loss 0.50, WinnerOff 0.57, Land 0.75 | Turned sideways | 53 | live |
| `PancakeSlipLoser` ± | 1.10 s | Give 0.10, LoserOff 0.17, Snatch 0.22, WinnerOff 0.30, Loss 0.40, Land 0.63 | Lunging past | 59 | live |
| `PancakeOpenLoser` | 0.77 s | Hit 0.02, LoserOff 0.00, WinnerOff 0.13, Loss 0.18, Land 0.47 | Hit from in front in space | 0 | sheet only |
| `PancakeBlindLoser` ± | 0.77 s | Hit 0.02, LoserOff 0.00, WinnerOff 0.13, Loss 0.18, Land 0.47 | Hit from the side in space | 122 | live |
| `PancakeDoubleLoser` | 1.17 s | Sink 0.17, Extend 0.33, Loss 0.50, Land 0.77 | Folded by two men | 23 | live |
| `PancakeBothLoser` ± | 1.17 s | Coil 0.13, Extend 0.30, LoserOff 0.42, Loss 0.50, WinnerOff 0.58, Land 0.77 | Both go down | 21 | live |
| `BullCollapseLoser` | 1.27 s | Lift 0.20, Walk 0.38, LoserOff 0.53, Loss 0.57, WinnerOff 0.62, Land 0.80 | Blocker walked back and down | 100 | live |
| `BlockerThrown` ± | 1.10 s | Load 0.13, LoserOff 0.22, Throw 0.25, WinnerOff 0.30, Loss 0.33, Down 0.53, Up 0.83 | Blocker thrown aside | 66 | live |

### Redrawn specialists

| Clip | Length | Used for | Seen |
|---|---:|---|---|
| `KickerReady` ± | 2.50 s loop | Waiting to kick a place kick; the mirror is new | live |
| `PunterReady` | 2.00 s loop | Waiting for the snap | game |
| `SnapperStance` | 2.00 s loop | Over the ball | game |
| `LongSnapFieldGoal`, was `LongSnap` | 0.67 s | Snap to the holder, then into his block | live |
| `HolderKneel` ± | 2.00 s loop | On his knee, target hand up; the mirror is new | game |
| `HolderReceive` ±, was `HolderPlace` | 1.53 s | Clean snap, spotted and held to the kick; the mirror is new | live |

## Player motion pass

**Plays** is how often the game started a clip, either side, in 600 ordinary computer-run plays, then in 300 plays chosen because the runner makes a move. These counts are from that pass. Every clip can be reached in normal play.

### Line stances and first steps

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

### Engaged postures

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

### Hand fighting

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

### Rush moves and block endings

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

### Catching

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

### Pass defense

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

### Running and cutting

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

### Jukes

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

### Spins

New. Chosen in `CarrierMoveSelection`.

- **Starts:** A committed `Spin`.
- **Ends:** One full turn, back in stride. If he is wrapped the tackle takes over where he is.

| Clip | Length | Used for | Plays | Seen |
|---|---:|---|---:|---|
| `SpinTight` ± | 0.52 s | Below 4.2 m/s | 2 / 4 | live |
| `SpinRunning` ± | 0.55 s | Above 4.2 m/s | 6 / 35 | live |
| `SpinContact` ± | 0.67 s | Defender within 1.15 m | 0 / 1 | pressed |
| `SpinFailed` ± | 0.80 s | The move is lost before anyone has hold of him | 2 / 3 | live |

### Stiff arms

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

### Trucks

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

### Hurdles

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

### Dives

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

## Clips from before these passes

### Tackling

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

### Stances and reactions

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

Score and sideline clips show zero because the lab stops at the whistle.
