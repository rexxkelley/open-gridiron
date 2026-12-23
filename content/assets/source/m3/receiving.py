"""Receiving and pass defence for the M3 library.

Two kinds of clip.  Layered ones are played by ActionLayerModifier from the hips up over whatever the legs are doing, so a
man who catches in stride never breaks stride; their feet are only a fallback.  Full-body ones leave the ground or fight
for it.  Every catch has the ball in the hands on its ``Catch`` frame: the client starts the clip that much before the ball
arrives and PlayerHands closes the last few centimetres onto the real ball, so hands are authored where the ball usually is.

Naming: the base name works to his right, ``Left`` is the mirror image.
"""

from poses import ground_pose, pose
from tackles import FLAT_PALMS, PRONE_ELBOWS, clip

CATCH = 20
DOWN = ((.44, .06, -.90), (-.44, .06, -.90))
OUT = ((.66, -.06, -.70), (-.66, -.06, -.70))
WIDE = ((.85, -.1, -.4), (-.85, -.1, -.4))
UP = ((.80, -.30, .30), (-.80, -.30, .30))
FACE = ((-.22, -.95, .20), (.22, -.95, .20))
CRADLE = ((-.25, .10, .96), (.25, .10, .96))
SCOOP = ((-.15, -.45, .88), (.15, -.45, .88))

RUN = pose(pelvis=(.0, -.040, -.095), pelvis_pitch=8, chest_pitch=19, hand_L=(.270, -.120, 1.090), hand_R=(-.260, -.300, 1.190),
           foot_L=(.190, -.120, 0, 0), foot_R=(-.190, .180, .040, 24))
# Ball high and tight on his right side, free arm coming back to the run.
TUCK = pose(pelvis=(.0, -.050, -.105), pelvis_pitch=9, chest_pitch=22, hand_L=(.240, -.250, 1.120), hand_R=(-.170, -.310, 1.140),
            foot_L=(.190, -.120, 0, 0), foot_R=(-.190, .180, .040, 24))


def over(base, **changes):
    return dict(base, **changes)


def catch(name, show, hands, secure, frames=50, left=True, turn=None):
    """Run, present late, take the ball at CATCH, give with it, bring it in, run on."""
    turn = turn or {}
    clip(name, frames, {"Show": 10, "Catch": CATCH, "Secure": 31}, [
        (0, RUN),
        (8, over(RUN, **turn)),
        (14, over(RUN, **show)),
        (CATCH, over(RUN, **hands)),
        (25, over(RUN, **secure)),
        (35, over(TUCK, head_pitch=6)),
        (frames, TUCK),
    ], left=left)


# --- In stride ----------------------------------------------------------------------------------------------------

catch("CatchChest", left=False,
      show=dict(chest_pitch=15, head_pitch=4, hand_L=(.170, -.400, 1.240), hand_R=(-.170, -.410, 1.250), elbows=DOWN, palms=FACE),
      hands=dict(chest_pitch=13, head_pitch=10, hand_L=(.085, -.540, 1.350), hand_R=(-.085, -.540, 1.350), elbows=DOWN, palms=FACE),
      secure=dict(chest_pitch=23, head_pitch=18, hand_L=(.075, -.320, 1.200), hand_R=(-.105, -.310, 1.170), elbows=DOWN, palms=FACE))
catch("CatchHighRun", left=False,
      turn=dict(head_pitch=-14),
      show=dict(pelvis=(.0, -.010, -.070), chest_pitch=6, head_pitch=-26, hand_L=(.170, -.360, 1.560), hand_R=(-.170, -.370, 1.570),
                elbows=OUT, palms=FACE),
      hands=dict(pelvis=(.0, .000, -.020), pelvis_pitch=2, chest_pitch=-3, head_pitch=-34, hand_L=(.085, -.330, 2.030),
                 hand_R=(-.085, -.330, 2.030), elbows=UP, palms=FACE),
      secure=dict(chest_pitch=12, head_pitch=4, hand_L=(.080, -.330, 1.520), hand_R=(-.100, -.320, 1.480), elbows=OUT, palms=FACE))
catch("CatchLowRun", left=False,
      turn=dict(pelvis=(.0, -.060, -.180), pelvis_pitch=16, chest_pitch=30, head_pitch=-4),
      show=dict(pelvis=(.0, -.080, -.310), pelvis_pitch=30, chest_pitch=52, head_pitch=-6, hand_L=(.150, -.560, .820),
                hand_R=(-.150, -.570, .820), elbows=OUT, palms=SCOOP),
      hands=dict(pelvis=(.0, -.090, -.380), pelvis_pitch=36, chest_pitch=66, head_pitch=-4, hand_L=(.080, -.680, .560),
                 hand_R=(-.080, -.690, .560), elbows=OUT, palms=SCOOP),
      secure=dict(pelvis=(.0, -.080, -.300), pelvis_pitch=26, chest_pitch=50, hand_L=(.080, -.500, .860),
                  hand_R=(-.110, -.480, .830), elbows=DOWN, palms=SCOOP))
# Looking back over the right shoulder with the hips still running downfield; hands out in front to take it as it drops in.
catch("CatchOverShoulder",
      turn=dict(chest_yaw=-16, head_yaw=-52, head_pitch=-12),
      show=dict(pelvis_yaw=-4, chest_yaw=-24, chest_pitch=13, head_yaw=-52, head_pitch=-18, hand_L=(-.010, -.360, 1.400),
                hand_R=(-.330, -.330, 1.400), elbows=DOWN, palms=CRADLE),
      hands=dict(pelvis_yaw=-5, chest_yaw=-26, chest_pitch=12, chest_bank=-3, head_yaw=-44, head_pitch=-8, hand_L=(-.080, -.470, 1.500),
                 hand_R=(-.250, -.450, 1.490), elbows=DOWN, palms=CRADLE),
      secure=dict(chest_yaw=-12, chest_pitch=20, head_yaw=-14, head_pitch=12, hand_L=(.000, -.330, 1.260), hand_R=(-.190, -.300, 1.210),
                  elbows=DOWN, palms=CRADLE))
catch("CatchOverShoulderDeep", frames=54,
      turn=dict(chest_yaw=-14, head_yaw=-46, head_pitch=-20),
      show=dict(chest_yaw=-18, chest_pitch=18, head_yaw=-36, head_pitch=-30, hand_L=(.010, -.480, 1.560), hand_R=(-.290, -.460, 1.560),
                elbows=OUT, palms=CRADLE),
      hands=dict(pelvis=(.0, -.110, -.080), pelvis_pitch=13, chest_yaw=-14, chest_pitch=26, head_yaw=-22, head_pitch=-34,
                 hand_L=(-.040, -.740, 1.690), hand_R=(-.200, -.740, 1.690), elbows=OUT, palms=CRADLE),
      secure=dict(pelvis=(.0, -.080, -.120), chest_yaw=-8, chest_pitch=27, head_pitch=8, hand_L=(.020, -.450, 1.360),
                  hand_R=(-.160, -.430, 1.320), elbows=DOWN, palms=CRADLE))
# Across his frame from the right.
catch("CatchAcross",
      turn=dict(chest_yaw=-20, head_yaw=-36),
      show=dict(pelvis_yaw=-10, chest_yaw=-38, chest_pitch=14, head_yaw=-26, hand_L=(-.170, -.380, 1.260), hand_R=(-.410, -.210, 1.290),
                elbows=DOWN, palms=((-.75, -.60, .20), (-.55, -.80, .20))),
      hands=dict(pelvis_yaw=-14, chest_yaw=-46, chest_pitch=13, head_yaw=-22, head_pitch=6, hand_L=(-.330, -.420, 1.340),
                 hand_R=(-.450, -.300, 1.340), elbows=DOWN, palms=((-.75, -.60, .20), (-.55, -.80, .20))),
      secure=dict(pelvis_yaw=-6, chest_yaw=-22, chest_pitch=22, head_pitch=14, hand_L=(-.080, -.350, 1.200), hand_R=(-.230, -.270, 1.180),
                  elbows=DOWN, palms=FACE))
# Thrown behind him: the arms go back for it while the legs keep their line.
catch("CatchBehind",
      turn=dict(chest_yaw=-34, head_yaw=-44),
      show=dict(pelvis=(.0, .010, -.110), pelvis_yaw=-22, chest_yaw=-60, chest_pitch=10, head_yaw=-34, hand_L=(-.360, -.200, 1.240),
                hand_R=(-.450, .040, 1.260), elbows=DOWN, palms=((-.95, -.10, .20), (-.90, .20, .30))),
      hands=dict(pelvis=(.0, .030, -.120), pelvis_yaw=-28, chest_yaw=-74, chest_pitch=8, chest_bank=-6, head_yaw=-28, head_pitch=6,
                 hand_L=(-.530, -.120, 1.290), hand_R=(-.560, .070, 1.280), elbows=DOWN, palms=((-.95, -.10, .20), (-.90, .20, .30))),
      secure=dict(pelvis=(.0, -.010, -.110), pelvis_yaw=-14, chest_yaw=-40, chest_pitch=18, head_pitch=12, hand_L=(-.210, -.310, 1.200),
                  hand_R=(-.330, -.180, 1.180), elbows=DOWN, palms=FACE))
# Back shoulder: he throws his hips and shoulders open to the passer and goes up the back side of the route for it.
catch("CatchBackShoulder", frames=58,
      turn=dict(pelvis=(.0, .040, -.150), pelvis_yaw=-24, chest_yaw=-46, chest_pitch=8, head_yaw=-38),
      show=dict(pelvis=(.0, .090, -.160), pelvis_yaw=-50, chest_yaw=-92, chest_pitch=4, head_yaw=-24, head_pitch=-10,
                hand_L=(-.400, -.060, 1.460), hand_R=(-.330, .250, 1.480), elbows=OUT, palms=((-.90, .30, .20), (-.90, .30, .20))),
      hands=dict(pelvis=(.0, .110, -.120), pelvis_yaw=-58, chest_yaw=-104, chest_pitch=3, chest_bank=-5, head_yaw=-16, head_pitch=-14,
                 hand_L=(-.520, .080, 1.600), hand_R=(-.470, .250, 1.600), elbows=OUT, palms=((-.90, .30, .20), (-.90, .30, .20))),
      secure=dict(pelvis=(.0, .060, -.160), pelvis_yaw=-40, chest_yaw=-70, chest_pitch=16, head_pitch=14, hand_L=(-.320, -.100, 1.260),
                  hand_R=(-.330, .060, 1.230), elbows=DOWN, palms=FACE))
# One arm is all he can get there; the other comes to help once it sticks.
catch("CatchOneHand", frames=54,
      turn=dict(chest_yaw=-14, head_yaw=-28, head_pitch=-8),
      show=dict(pelvis=(-.040, -.050, -.100), pelvis_bank=-4, chest_yaw=-20, chest_bank=-12, chest_pitch=16, head_yaw=-20, head_pitch=-12,
                hand_R=(-.540, -.420, 1.480), hand_L=(.250, -.050, 1.200), elbows=OUT, palms=((-.84, -.3, -.45), (.30, -.80, .50))),
      hands=dict(pelvis=(-.070, -.070, -.090), pelvis_bank=-7, chest_yaw=-26, chest_bank=-20, chest_pitch=18, head_yaw=-18, head_pitch=-16,
                 hand_R=(-.740, -.480, 1.640), hand_L=(.330, .080, 1.260), elbows=((.80, .3, -.5), (-.62, -.2, -.6)),
                 palms=((-.84, -.3, -.45), (.30, -.80, .50))),
      secure=dict(pelvis=(-.040, -.060, -.120), chest_yaw=-20, chest_bank=-8, chest_pitch=22, head_pitch=8, hand_R=(-.380, -.420, 1.320),
                  hand_L=(-.100, -.440, 1.260), elbows=DOWN, palms=((-.60, -.50, .60), (.30, -.60, .70))))

# --- Balls that get away ------------------------------------------------------------------------------------------

TOOK = {"Chest": dict(chest_pitch=13, head_pitch=10, hand_L=(.085, -.540, 1.350), hand_R=(-.085, -.540, 1.350), elbows=DOWN, palms=FACE),
        "High": dict(pelvis=(.0, .000, -.020), pelvis_pitch=2, chest_pitch=-3, head_pitch=-34, hand_L=(.085, -.330, 2.030),
                     hand_R=(-.085, -.330, 2.030), elbows=UP, palms=FACE),
        "Low": dict(pelvis=(.0, -.090, -.380), pelvis_pitch=36, chest_pitch=66, head_pitch=-4, hand_L=(.080, -.680, .560),
                    hand_R=(-.080, -.690, .560), elbows=OUT, palms=SCOOP)}
SLUMP = over(RUN, pelvis=(.0, -.020, -.130), chest_pitch=30, head_pitch=26, hand_L=(.250, -.230, .960), hand_R=(-.250, -.220, .950), elbows=OUT)

clip("CatchDropChest", 52, {"Slip": 4, "Grab": 10, "Slump": 32}, [
    (0, over(RUN, **TOOK["Chest"])),
    (4, over(RUN, chest_pitch=20, head_pitch=16, hand_L=(.030, -.420, 1.280), hand_R=(-.030, -.420, 1.260), elbows=OUT, palms=FACE)),
    (10, over(RUN, chest_pitch=32, head_pitch=22, hand_L=(.200, -.560, 1.080), hand_R=(-.180, -.600, 1.030), elbows=OUT, palms=SCOOP)),
    (18, over(RUN, pelvis=(.0, -.070, -.190), chest_pitch=42, head_pitch=22, hand_L=(.120, -.620, .840), hand_R=(-.130, -.640, .820),
              elbows=OUT, palms=SCOOP)),
    (33, SLUMP),
    (52, RUN),
], left=False)
clip("CatchDropHigh", 52, {"Slip": 4, "Grab": 11, "Slump": 34}, [
    (0, over(RUN, **TOOK["High"])),
    (4, over(RUN, pelvis=(.0, .010, -.030), chest_pitch=-5, head_pitch=-38, hand_L=(.030, -.240, 2.060), hand_R=(-.030, -.230, 2.060), elbows=UP)),
    (11, over(RUN, pelvis=(.0, .030, -.060), chest_pitch=-8, chest_yaw=10, head_pitch=-30, hand_L=(.230, -.060, 1.980),
              hand_R=(-.270, -.160, 1.900), elbows=UP, palms=FACE)),
    (22, over(RUN, chest_pitch=8, head_pitch=4, hand_L=(.180, -.200, 1.740), hand_R=(-.180, -.190, 1.740), elbows=WIDE)),
    (36, SLUMP),
    (52, RUN),
], left=False)
clip("CatchDropLow", 52, {"Slip": 4, "Grab": 10, "Slump": 34}, [
    (0, over(RUN, **TOOK["Low"])),
    (4, over(RUN, pelvis=(.0, -.090, -.360), pelvis_pitch=36, chest_pitch=68, hand_L=(.030, -.600, .600), hand_R=(-.030, -.600, .580),
             elbows=OUT, palms=SCOOP)),
    (11, over(RUN, pelvis=(.0, -.110, -.330), pelvis_pitch=36, chest_pitch=70, hand_L=(.180, -.820, .520), hand_R=(-.170, -.840, .500),
              elbows=OUT, palms=SCOOP)),
    (24, over(SLUMP, pelvis=(.0, -.070, -.240), chest_pitch=46)),
    (36, SLUMP),
    (52, RUN),
], left=False)
clip("CatchBobble", 56, {"Pop": 5, "Clutch": 14, "Again": 24, "Secure": 38}, [
    # It never quite leaves him: off the hands, off the chest, and finally pinned.
    (0, over(RUN, **TOOK["Chest"])),
    (5, over(RUN, chest_pitch=16, head_pitch=4, hand_L=(.170, -.440, 1.470), hand_R=(-.140, -.480, 1.420), elbows=OUT, palms=FACE)),
    (10, over(RUN, chest_pitch=19, chest_yaw=8, head_pitch=8, hand_L=(.120, -.400, 1.420), hand_R=(-.060, -.500, 1.330), elbows=OUT, palms=SCOOP)),
    (15, over(RUN, chest_pitch=24, chest_yaw=-6, head_pitch=14, hand_L=(.040, -.420, 1.240), hand_R=(-.160, -.360, 1.300), elbows=DOWN, palms=SCOOP)),
    (24, over(RUN, chest_pitch=27, chest_yaw=5, head_pitch=18, hand_L=(.110, -.340, 1.280), hand_R=(-.050, -.380, 1.150), elbows=DOWN, palms=SCOOP)),
    (39, over(TUCK, chest_pitch=29, head_pitch=14, hand_L=(.030, -.320, 1.190))),
    (56, TUCK),
], left=False)
clip("CatchDislodged", 48, {"Jolt": 4, "Open": 10, "Recover": 32}, [
    # The ball is raked or knocked out as he closes on it; arms and shoulders go with the blow.
    (0, over(RUN, **TOOK["Chest"])),
    (4, over(RUN, chest_pitch=24, chest_yaw=16, chest_bank=5, head_pitch=10, hand_L=(.180, -.420, 1.160), hand_R=(-.060, -.520, 1.120), elbows=OUT)),
    (11, over(RUN, pelvis=(.0, -.020, -.150), chest_pitch=32, chest_yaw=24, chest_bank=8, head_pitch=16, hand_L=(.400, -.260, .960),
              hand_R=(.020, -.560, .900), elbows=OUT)),
    (24, over(RUN, chest_pitch=30, chest_yaw=8, head_pitch=18, hand_L=(.300, -.330, 1.000), hand_R=(-.200, -.400, .960), elbows=OUT)),
    (48, RUN),
], left=False)
clip("CatchReachMiss", 50, {"Reach": 18, "Empty": 25}, [
    # Overthrown: one last stretch off the front foot, and nothing in the hands.
    (0, RUN),
    (9, over(RUN, pelvis=(.0, -.080, -.110), chest_pitch=24, head_pitch=-10, hand_L=(.200, -.430, 1.360), hand_R=(-.200, -.450, 1.380), elbows=OUT)),
    (18, over(RUN, pelvis=(.0, -.160, -.130), pelvis_pitch=20, chest_pitch=43, head_pitch=-14, hand_L=(.080, -.880, 1.480),
              hand_R=(-.090, -.900, 1.500), elbows=OUT, palms=CRADLE)),
    (26, over(RUN, pelvis=(.0, -.150, -.180), pelvis_pitch=22, chest_pitch=48, head_pitch=2, hand_L=(.150, -.840, 1.180),
              hand_R=(-.150, -.860, 1.180), elbows=OUT, palms=CRADLE)),
    (50, RUN),
], left=False)
clip("CatchBehindMiss", 50, {"Reach": 18, "Empty": 25}, [
    (0, RUN),
    (9, over(RUN, pelvis_yaw=-14, chest_yaw=-36, head_yaw=-40, hand_R=(-.420, -.060, 1.260), hand_L=(-.180, -.330, 1.220), elbows=DOWN)),
    (18, over(RUN, pelvis=(.0, .040, -.120), pelvis_yaw=-32, chest_yaw=-84, chest_pitch=6, chest_bank=-10, head_yaw=-22,
              hand_L=(-.540, .040, 1.360), hand_R=(-.430, .480, 1.420), elbows=OUT)),
    (26, over(RUN, pelvis=(.0, .030, -.150), pelvis_yaw=-26, chest_yaw=-66, chest_pitch=14, head_yaw=-24, hand_L=(-.420, -.060, 1.140),
              hand_R=(-.480, .300, 1.120), elbows=OUT)),
    (50, RUN),
])

# --- Off his feet -------------------------------------------------------------------------------------------------

LOAD = pose(pelvis=(.0, .010, -.330), pelvis_pitch=16, chest_pitch=34, head_pitch=-16, foot_L=(.200, -.090, 0, 4), foot_R=(-.200, .090, 0, 14),
            hand_L=(.300, .200, .960), hand_R=(-.300, .220, .960), elbows=((.6, .6, -.4), (-.6, .6, -.4)))
LAND = pose(pelvis=(.0, .010, -.290), pelvis_pitch=16, chest_pitch=32, head_pitch=8, foot_L=(.220, -.080, 0, 2), foot_R=(-.220, .100, 0, 10),
            hand_L=(.090, -.330, 1.160), hand_R=(-.120, -.320, 1.120), elbows=DOWN)
clip("CatchJump", 62, {"Load": 10, "Off": 16, "Catch": 28, "Land": 43}, [
    # Both feet: sinks, swings the arms through, takes it at the top with long arms, and lands soft with it covered.
    (0, RUN),
    (9, LOAD),
    (15, over(LOAD, pelvis=(.0, -.020, -.040), pelvis_pitch=4, chest_pitch=8, head_pitch=-26, foot_L=(.170, .040, .040, 46),
              foot_R=(-.170, .100, .040, 50), hand_L=(.250, -.420, 1.360), hand_R=(-.250, -.430, 1.360), elbows=OUT)),
    (22, over(RUN, pelvis=(.0, -.020, .320), pelvis_pitch=0, chest_pitch=0, head_pitch=-32, foot_L=(.150, .120, .420, 44),
              foot_R=(-.150, .260, .480, 60), hand_L=(.140, -.360, 2.120), hand_R=(-.140, -.370, 2.120), elbows=UP, palms=FACE)),
    (28, over(RUN, pelvis=(.0, -.010, .420), pelvis_pitch=-2, chest_pitch=-5, head_pitch=-34, foot_L=(.150, .160, .490, 46),
              foot_R=(-.150, .340, .600, 66), hand_L=(.085, -.330, 2.460), hand_R=(-.085, -.330, 2.460), elbows=UP, palms=FACE)),
    (35, over(RUN, pelvis=(.0, .000, .300), pelvis_pitch=4, chest_pitch=12, head_pitch=0, foot_L=(.180, .020, .330, 22),
              foot_R=(-.180, .160, .380, 34), hand_L=(.085, -.330, 1.820), hand_R=(-.100, -.320, 1.780), elbows=OUT, palms=FACE)),
    (42, over(LAND, pelvis=(.0, .000, -.120), pelvis_pitch=9, chest_pitch=22, foot_L=(.210, -.060, .010, -4), foot_R=(-.210, .080, .010, 16),
              hand_L=(.085, -.320, 1.330), hand_R=(-.110, -.310, 1.290))),
    (48, LAND),
    (62, TUCK),
], left=False)
clip("CatchJumpRun", 58, {"Plant": 9, "Off": 13, "Catch": 25, "Land": 39}, [
    # Off the left foot at speed: right knee drives up, he hangs and comes down running.
    (0, RUN),
    (8, over(RUN, pelvis=(.0, .000, -.230), pelvis_pitch=12, chest_pitch=22, head_pitch=-18, foot_L=(.130, -.160, 0, -4),
             foot_R=(-.190, .330, .160, 60), hand_L=(.280, .080, 1.000), hand_R=(-.290, .120, 1.000))),
    (13, over(RUN, pelvis=(.0, -.050, .000), pelvis_pitch=4, chest_pitch=10, head_pitch=-26, foot_L=(.120, .120, .030, 50),
              foot_R=(-.170, -.180, .420, 30), hand_L=(.240, -.400, 1.450), hand_R=(-.230, -.420, 1.480), elbows=OUT)),
    (20, over(RUN, pelvis=(.0, -.050, .310), pelvis_pitch=0, chest_pitch=2, chest_yaw=-8, head_pitch=-32, foot_L=(.130, .340, .380, 66),
              foot_R=(-.160, -.220, .640, 34), hand_L=(.110, -.380, 2.160), hand_R=(-.140, -.400, 2.180), elbows=UP, palms=FACE)),
    (25, over(RUN, pelvis=(.0, -.050, .380), pelvis_pitch=0, chest_pitch=0, chest_yaw=-6, head_pitch=-34, foot_L=(.140, .380, .440, 68),
              foot_R=(-.160, -.120, .640, 30), hand_L=(.080, -.360, 2.400), hand_R=(-.090, -.370, 2.400), elbows=UP, palms=FACE)),
    (32, over(RUN, pelvis=(.0, -.050, .230), pelvis_pitch=6, chest_pitch=16, head_pitch=2, foot_L=(.170, .200, .320, 44),
              foot_R=(-.170, -.120, .330, 8), hand_L=(.080, -.340, 1.680), hand_R=(-.110, -.330, 1.640), elbows=OUT, palms=FACE)),
    (39, over(TUCK, pelvis=(.0, -.020, -.170), pelvis_pitch=11, chest_pitch=25, foot_L=(.180, .260, .180, 50), foot_R=(-.170, -.180, 0, -6),
              hand_L=(.080, -.310, 1.210))),
    (46, over(TUCK, pelvis=(.0, -.040, -.200), foot_L=(.180, .000, .160, 24), foot_R=(-.180, .080, 0, 12))),
    (58, TUCK),
])
FLOOR = ground_pose()
clip("CatchDive", 66, {"Drive": 9, "Catch": 22, "Land": 33, "Slide": 48}, [
    # Laid out flat for a ball he could not run under; forearms and chest take the turf with the ball between them.
    (0, RUN),
    (8, over(RUN, pelvis=(.0, -.080, -.280), pelvis_pitch=24, chest_pitch=40, head_pitch=-14, foot_L=(.180, -.100, 0, 4),
             foot_R=(-.180, .320, .120, 54), hand_L=(.270, -.260, 1.000), hand_R=(-.280, -.220, .980))),
    (15, over(RUN, pelvis=(.0, -.280, -.260), pelvis_pitch=48, chest_pitch=60, head_pitch=-22, foot_L=(.170, .360, .060, 70),
              foot_R=(-.170, .240, .330, 60), hand_L=(.170, -.940, 1.080), hand_R=(-.170, -.950, 1.080), elbows=OUT, palms=CRADLE,
              knee_pole=(0, -.80, -.55))),
    (22, over(RUN, pelvis=(.0, -.430, -.420), pelvis_pitch=70, chest_pitch=76, head_pitch=-20, foot_L=(.160, .420, .420, 112),
              foot_R=(-.160, .350, .470, 110), hand_L=(.080, -1.330, .860), hand_R=(-.080, -1.340, .860), elbows=OUT, palms=CRADLE,
              knee_pole=(0, -.45, -.88))),
    (33, over(FLOOR, pelvis=(.0, -.420, -.800), chest_pitch=78, head_pitch=30, head_yaw=0, foot_L=(.160, .500, .160, 150),
              foot_R=(-.170, .480, .110, 146), hand_L=(.090, -1.180, .240), hand_R=(-.100, -1.180, .230), elbows=PRONE_ELBOWS,
              palms=((-.60, -.20, .76), (.60, -.20, .76)))),
    (48, over(FLOOR, hand_L=(.120, -.920, .190), hand_R=(-.140, -.880, .190))),
    (66, FLOOR),
], left=False)
clip("CatchDiveSide", 66, {"Drive": 9, "Catch": 22, "Land": 33, "Slide": 48}, [
    # The same to his right: off the inside foot, long on one side, landing on hip and shoulder and rolling to his front.
    (0, RUN),
    (8, over(RUN, pelvis=(-.080, -.040, -.270), pelvis_pitch=14, pelvis_bank=-10, chest_pitch=30, chest_bank=-16, chest_yaw=-16, head_yaw=-16,
             foot_L=(.250, .060, 0, 24), foot_R=(-.260, -.080, .110, 10), hand_L=(.200, -.280, 1.000), hand_R=(-.380, -.160, 1.000))),
    (15, over(RUN, pelvis=(-.290, -.120, -.280), pelvis_pitch=24, pelvis_bank=-34, chest_pitch=38, chest_bank=-50, chest_yaw=-26,
              foot_L=(.300, .200, .080, 60), foot_R=(-.020, .240, .260, 50), hand_L=(-.560, -.560, 1.100), hand_R=(-.800, -.420, 1.100), elbows=OUT)),
    (22, over(RUN, pelvis=(-.440, -.200, -.480), pelvis_pitch=40, pelvis_bank=-48, chest_pitch=52, chest_bank=-60, chest_yaw=-30,
              foot_L=(.260, .260, .300, 84), foot_R=(.060, .360, .260, 84), hand_L=(-.960, -.700, .860), hand_R=(-1.060, -.560, .860), elbows=OUT,
              knee_pole=(0, -.70, -.60))),
    (33, over(FLOOR, pelvis=(-.260, -.330, -.780), pelvis_pitch=68, pelvis_bank=-20, chest_pitch=74, chest_bank=-22, chest_yaw=-14, head_pitch=34,
              head_yaw=0, foot_L=(.220, .440, .200, 140), foot_R=(-.080, .480, .080, 136), hand_L=(-.180, -1.080, .240), hand_R=(-.380, -.960, .200),
              elbows=PRONE_ELBOWS)),
    (48, over(FLOOR, pelvis=(-.080, -.350, -.836), pelvis_bank=-6, hand_L=(.080, -.930, .190), hand_R=(-.180, -.880, .190))),
    (66, FLOOR),
])
clip("CatchToeTap", 64, {"Gather": 10, "Catch": 22, "Drag": 32, "Out": 46}, [
    # Sideline on his right: the ball is out there, the feet are not.  Hips stay home, the trunk goes over the line, both
    # toes stay on the turf until he has it.
    (0, RUN),
    (10, over(RUN, pelvis=(-.040, .010, -.200), pelvis_pitch=6, chest_pitch=16, chest_yaw=-20, head_yaw=-22, foot_L=(.200, -.060, .040, 10),
              foot_R=(-.120, .060, 0, 24), hand_L=(-.060, -.380, 1.260), hand_R=(-.330, -.260, 1.280), elbows=OUT)),
    (22, over(RUN, pelvis=(-.210, .020, -.190), pelvis_pitch=6, pelvis_bank=-17, chest_pitch=18, chest_bank=-37, chest_yaw=-28, head_yaw=-8,
              foot_L=(.100, .160, .0, 62), foot_R=(-.070, .280, .0, 66), foot_yaw=(4, -4), hand_L=(-.640, -.420, 1.330),
              hand_R=(-.780, -.300, 1.330), elbows=OUT, palms=((-.75, -.60, .20), (-.55, -.80, .20)))),
    (33, over(RUN, pelvis=(-.330, -.010, -.300), pelvis_pitch=12, pelvis_bank=-22, chest_pitch=30, chest_bank=-34, chest_yaw=-18,
              foot_L=(.060, .330, .010, 74), foot_R=(-.100, .420, .010, 76), hand_L=(-.500, -.380, 1.060), hand_R=(-.640, -.280, 1.040), elbows=DOWN)),
    (45, over(TUCK, pelvis=(-.180, -.060, -.330), pelvis_pitch=20, pelvis_bank=-8, chest_pitch=38, chest_bank=-10, foot_L=(.100, .300, .100, 40),
              foot_R=(-.300, -.200, 0, -4), hand_L=(-.080, -.420, .980), hand_R=(-.320, -.380, .940))),
    (64, TUCK),
])

# --- Defenders ----------------------------------------------------------------------------------------------------

SWAT = 16
clip("BreakupSwipe", 44, {"Load": 8, "Swat": SWAT, "Through": 22}, [
    (0, RUN),
    (8, over(RUN, chest_yaw=-18, chest_pitch=15, head_pitch=-6, hand_R=(-.420, -.080, 1.360), hand_L=(.230, -.330, 1.140), elbows=OUT)),
    (SWAT, over(RUN, pelvis=(.0, -.090, -.100), chest_yaw=16, chest_pitch=20, chest_bank=-6, head_pitch=-4, hand_R=(-.270, -.800, 1.500),
                hand_L=(.330, -.080, 1.080), elbows=OUT, palms=((-.84, -.3, -.45), (.70, -.60, -.30)))),
    (22, over(RUN, pelvis=(.0, -.080, -.130), chest_yaw=30, chest_pitch=28, hand_R=(.130, -.640, 1.200), hand_L=(.370, .000, 1.060), elbows=OUT)),
    (32, over(RUN, chest_yaw=12, chest_pitch=24, hand_R=(-.080, -.420, 1.080))),
    (44, RUN),
])
clip("BreakupLow", 44, {"Load": 8, "Swat": SWAT, "Through": 22}, [
    (0, RUN),
    (8, over(RUN, pelvis=(.0, -.060, -.210), pelvis_pitch=18, chest_pitch=36, chest_yaw=-12, hand_R=(-.400, -.160, 1.040), elbows=OUT)),
    (SWAT, over(RUN, pelvis=(.0, -.120, -.330), pelvis_pitch=30, chest_pitch=56, chest_yaw=18, hand_R=(-.200, -.860, .720),
                hand_L=(.380, -.060, .960), elbows=OUT)),
    (23, over(RUN, pelvis=(.0, -.100, -.310), pelvis_pitch=26, chest_pitch=52, chest_yaw=30, hand_R=(.150, -.700, .640), hand_L=(.400, .020, .980), elbows=OUT)),
    (44, RUN),
])
clip("BreakupTrail", 46, {"Load": 7, "Swat": SWAT, "Through": 24}, [
    # From behind the receiver: near hand on his hip, far arm over the top and down through the ball.
    (0, RUN),
    (7, over(RUN, chest_yaw=-6, chest_pitch=18, hand_R=(-.330, -.240, 1.500), hand_L=(.180, -.470, 1.130), elbows=OUT)),
    (SWAT, over(RUN, pelvis=(.0, -.130, -.080), pelvis_pitch=14, chest_yaw=28, chest_pitch=27, chest_bank=-8, head_pitch=-6,
                hand_R=(-.200, -.880, 1.660), hand_L=(.200, -.460, 1.080), elbows=OUT, palms=((-.3, -.9, .1), (.30, -.70, -.60)))),
    (24, over(RUN, pelvis=(.0, -.130, -.150), pelvis_pitch=18, chest_yaw=34, chest_pitch=38, hand_R=(-.060, -.780, 1.130),
              hand_L=(.230, -.420, 1.040), elbows=OUT)),
    (46, RUN),
])
clip("BreakupThrough", 46, {"Load": 8, "Swat": SWAT, "Rip": 24}, [
    # He is there with the ball: both arms go in between the receiver's hands and tear down.
    (0, RUN),
    (8, over(RUN, chest_pitch=12, head_pitch=-4, hand_L=(.250, -.380, 1.500), hand_R=(-.250, -.390, 1.520), elbows=OUT)),
    (SWAT, over(RUN, pelvis=(.0, -.100, -.110), chest_pitch=20, hand_L=(.130, -.740, 1.500), hand_R=(-.060, -.780, 1.540), elbows=OUT)),
    (24, over(RUN, pelvis=(.0, -.110, -.210), pelvis_pitch=16, chest_pitch=40, chest_yaw=10, hand_L=(.250, -.560, 1.020), hand_R=(.000, -.640, 1.000), elbows=OUT)),
    (46, RUN),
], left=False)
clip("BreakupFailed", 50, {"Past": 6, "Turn": 20}, [
    # The arm went through and found nothing; his own swing turns him and he has to gather and give chase.
    (0, over(RUN, pelvis=(.0, -.090, -.100), chest_yaw=16, chest_pitch=20, hand_R=(-.270, -.800, 1.500), hand_L=(.330, -.080, 1.080), elbows=OUT)),
    (7, over(RUN, pelvis=(.0, -.120, -.200), pelvis_yaw=16, chest_yaw=44, chest_pitch=36, chest_bank=6, hand_R=(.220, -.620, 1.040),
             hand_L=(.440, .100, 1.080), elbows=OUT)),
    (20, over(RUN, pelvis=(.020, -.080, -.230), pelvis_yaw=10, chest_yaw=30, chest_pitch=38, head_yaw=-20, hand_R=(.060, -.420, .960),
              hand_L=(.460, .000, 1.120), elbows=OUT)),
    (50, RUN),
])
clip("BreakupDive", 84, {"Launch": 10, "Swat": 20, "Land": 32, "Rise": 60}, [
    (0, RUN),
    (9, over(RUN, pelvis=(.0, -.090, -.260), pelvis_pitch=24, chest_pitch=40, foot_L=(.180, -.080, 0, 4), foot_R=(-.180, .320, .100, 52),
             hand_R=(-.330, -.300, 1.100), hand_L=(.300, -.160, 1.000))),
    (20, over(RUN, pelvis=(.0, -.380, -.380), pelvis_pitch=62, chest_pitch=70, chest_yaw=14, head_pitch=-14, foot_L=(.160, .430, .330, 104),
              foot_R=(-.170, .340, .420, 100), hand_R=(-.130, -1.320, .980), hand_L=(.330, -.760, .620), elbows=OUT, knee_pole=(0, -.55, -.80))),
    (32, over(FLOOR, pelvis=(.0, -.400, -.790), chest_pitch=77, head_pitch=34, foot_L=(.160, .490, .170, 148), foot_R=(-.170, .480, .100, 144),
              hand_L=(.300, -1.000, .180), hand_R=(-.200, -1.200, .190), elbows=PRONE_ELBOWS, palms=FLAT_PALMS)),
    (46, over(FLOOR, head_pitch=40)),
    (60, pose(pelvis=(-.010, -.310, -.540), pelvis_pitch=54, chest_pitch=52, head_pitch=22, foot_L=(.186, .400, 0, 86),
              foot_R=(-.198, -.180, .070, -10), hand_L=(.300, -.780, .230), hand_R=(-.280, -.700, .250),
              elbows=((.73, .17, .65), (-.70, .17, .55)), palms=FLAT_PALMS, knee_pole=(0, -.79, .62))),
    (72, pose(pelvis=(.000, -.140, -.330), pelvis_pitch=20, chest_pitch=30, foot_L=(.198, .160, .040, 34), foot_R=(-.205, -.200, 0, 0),
              foot_yaw=(8, -9), hand_L=(.240, -.420, .860), hand_R=(-.260, -.340, .880))),
    (84, RUN),
])
