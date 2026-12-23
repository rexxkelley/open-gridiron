# M7 animation inventory

Every action in `player-contact`: 663 clips. A clip that is still used is either new in one of the two passes below or was there before them.

| Pass | Motions | Clips with mirror images |
|---|---:|---:|
| [Ball handling, special teams and two-man plays](M7-ball-handling.md) | 192 new, 6 redrawn | 333 new |
| [Player motion](M7-player-motion.md) | 116 new | 202 new |
| Earlier, still used or kept as a fallback | | 128 |

- **±** marks a motion with a mirror image, named with `Left` at the end. Mirrors are not counted as motions. A right-handed or right-footed man uses the base clip, a left-handed or left-footed man the mirror; for other motions the side comes from the situation.
- **Seen** is what was looked at in Godot. *live*: drawn on a real play or kick in the lab. *game*: seen from the broadcast camera in an exhibition. *pressed*: the move was called for with the player's button. *sheet only*: looked at on the authoring sheet, and wired up, but not seen on a real play. *not seen*: wired up and counted, but not looked at.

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
| `QBPoint` ± | 1.30 s | Out 0.23, Jab 0.63 | Pointing out a defender; a hot route to that side | 0 | sheet only |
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

## Clips from before both passes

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
