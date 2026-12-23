"""After the whistle, for the M3 library: what a man does about the play he has just had, and how he gets back to the next.

Most of it is small.  A first down gets an arm, a drop gets a look at the hands, and nearly everybody just walks.  The
gestures are whole bodies standing still that also read from the hips up over a walk; the ``loop`` carriages are only ever
worn that way.  The two-man clips are laid out with ``duet``: both on one clock, ``Contact`` when the hands are together,
and the two stand ``gap`` metres apart facing each other (AfterPlayChoreography.Meetings has the same numbers).

Naming: a base name uses the right hand.  ``Left`` is the mirror image, for a man with the ball or a team-mate on that side.
"""

from coverage import LOOSE
from line import DOWN, OUT, over
from movement import WIDE
from paired import On, duet
from poses import ground_pose, pose
from tackles import FLAT_PALMS, PRONE_ELBOWS, STAND, SUPINE, _half_kneel, _side_left, clip

FEET = {"foot_L": (.175, -.050, 0, 0), "foot_R": (-.185, .070, 0, 4), "foot_yaw": (9, -11)}
# Arms hanging, weight on one leg.
STILL = pose(pelvis=(.014, .0, -.062), pelvis_pitch=1, chest_pitch=11, head_pitch=2, **FEET, hand_L=(.275, -.080, .870), hand_R=(-.275, -.050, .865), elbows=LOOSE, palms=((-.90, -.10, -.35), (.90, -.10, -.35)))
SPENT = over(STILL, pelvis=(.020, .015, -.075), chest_pitch=17, head_pitch=14, hand_L=(.270, -.120, .840), hand_R=(-.270, -.100, .835))
FIST = ((-.80, -.40, .30), (.80, -.40, .30))
OPEN = ((-.20, -.60, .75), (.20, -.60, .75))
TUCKED = {"left_tuck": 1.0, "hand_L": (.170, -.300, 1.120)}


def act(name, frames, marks, keys, start=STILL, end=STILL, left=True):
    clip(name, frames, marks, [(0, start), *keys, (frames, end)], left=left)


# --- A first down ---------------------------------------------------------------------------------------------------

# The ball stays in the other arm.
act("FirstDownPoint", 72, {"Raise": 16, "Point": 30, "Lower": 50}, [
    (12, over(STILL, chest_yaw=-8, head_yaw=-4, hand_R=(-.330, -.120, 1.020), **TUCKED)), (22, over(STILL, chest_pitch=6, chest_yaw=10, head_pitch=-6, hand_R=(-.250, -.330, 1.560), elbows=OUT, **TUCKED)),
    (30, over(STILL, pelvis=(.0, -.040, -.120), chest_pitch=13, chest_yaw=20, head_pitch=-4, hand_R=(-.160, -.730, 1.400), palms=((-.90, -.10, -.35), (.95, .10, -.20)), **TUCKED)),
    (48, over(STILL, pelvis=(.0, -.040, -.118), chest_pitch=12, chest_yaw=19, head_pitch=-6, hand_R=(-.165, -.725, 1.415), palms=((-.90, -.10, -.35), (.95, .10, -.20)), **TUCKED))], over(STILL, **TUCKED), over(STILL, **TUCKED))
# From across his chest and all the way out.
act("FirstDownArmSweep", 80, {"Raise": 14, "Point": 34, "Lower": 56}, [
    (14, over(STILL, chest_yaw=26, chest_pitch=14, head_yaw=10, hand_R=(.200, -.340, 1.400), elbows=OUT, **TUCKED)), (24, over(STILL, chest_yaw=12, hand_R=(-.040, -.620, 1.440), elbows=OUT, **TUCKED)),
    (35, over(STILL, pelvis=(-.010, -.030, -.130), chest_yaw=-16, chest_bank=-4, head_yaw=-14, hand_R=(-.520, -.530, 1.400), elbows=OUT, palms=((-.90, -.10, -.35), (.30, -.60, -.70)), **TUCKED)),
    (54, over(STILL, chest_yaw=-18, head_yaw=-16, hand_R=(-.540, -.500, 1.390), elbows=OUT, palms=((-.90, -.10, -.35), (.30, -.60, -.70)), **TUCKED))], over(STILL, **TUCKED), over(STILL, **TUCKED))
clip("FirstDownBallPoint", 74, {"Raise": 14, "Point": 28, "Lower": 50}, [
    (0, over(STILL, right_tuck=1.0, hand_R=(-.170, -.300, 1.120))), (14, over(STILL, chest_yaw=-14, right_tuck=.5, hand_R=(-.250, -.300, 1.260))), (28, over(STILL, pelvis=(.0, -.040, -.125), chest_pitch=12, chest_yaw=20, head_pitch=-4, right_tuck=0.0, hand_R=(-.140, -.680, 1.420))),
    (48, over(STILL, pelvis=(.0, -.040, -.122), chest_pitch=11, chest_yaw=20, head_pitch=-8, right_tuck=0.0, hand_R=(-.140, -.670, 1.440))), (62, over(STILL, right_tuck=.6, hand_R=(-.210, -.330, 1.200))), (74, over(STILL, right_tuck=1.0, hand_R=(-.170, -.300, 1.120)))])
act("FirstDownChestTap", 58, {"Tap": 16, "Again": 27}, [
    (10, over(STILL, chest_pitch=6, hand_R=(-.240, -.340, 1.250), elbows=OUT, **TUCKED)), (16, over(STILL, chest_pitch=4, head_pitch=-6, hand_R=(-.050, -.235, 1.330), elbows=OUT, palms=((-.90, -.10, -.35), (.10, .95, -.20)), **TUCKED)),
    (22, over(STILL, chest_pitch=6, head_pitch=-4, hand_R=(-.090, -.360, 1.330), elbows=OUT, **TUCKED)), (27, over(STILL, chest_pitch=3, head_pitch=-8, hand_R=(-.050, -.235, 1.330), elbows=OUT, palms=((-.90, -.10, -.35), (.10, .95, -.20)), **TUCKED)),
    (42, over(STILL, chest_pitch=9, hand_R=(-.260, -.240, 1.060), **TUCKED))], over(STILL, **TUCKED), over(STILL, **TUCKED))
act("FirstDownNod", 40, {"Nod": 10, "Again": 22}, [(6, over(STILL, chest_pitch=8, head_pitch=-8)), (11, over(STILL, chest_pitch=13, head_pitch=18)), (17, over(STILL, chest_pitch=9, head_pitch=-6)), (23, over(STILL, chest_pitch=12, head_pitch=14)), (31, over(STILL, head_pitch=0))], left=False)
# He signals before he is all the way up.
clip("FirstDownGetUpSignal", 96, {"Point": 34, "Rise": 66, "Stand": 92}, [
    (0, _half_kneel(pelvis=(.0, -.140, -.460), hand_L=(.170, -.300, .700), hand_R=(-.220, -.420, .600))), (16, _half_kneel(pelvis=(.0, -.130, -.450), chest_pitch=22, head_pitch=-4, hand_L=(.170, -.300, .760), hand_R=(-.260, -.420, 1.080), elbows=OUT)),
    (34, _half_kneel(pelvis=(.0, -.140, -.440), chest_pitch=18, chest_yaw=16, head_pitch=-8, hand_L=(.170, -.280, .780), hand_R=(-.170, -.800, 1.080), elbows=OUT)), (48, _half_kneel(pelvis=(.0, -.150, -.430), chest_pitch=20, chest_yaw=15, head_pitch=-8, hand_L=(.170, -.280, .780), hand_R=(-.170, -.790, 1.090), elbows=OUT)),
    (70, pose(pelvis=(.010, -.090, -.270), pelvis_pitch=14, chest_pitch=26, foot_L=(.195, .120, 0, 20), foot_R=(-.200, -.160, 0, 0), hand_L=(.200, -.340, .860), hand_R=(-.230, -.340, .900))), (96, STILL)])

# --- A stop ---------------------------------------------------------------------------------------------------------

BIG = over(STILL, pelvis=(.0, .020, -.200), chest_pitch=4, head_pitch=-10, foot_L=(.270, -.060, 0, 0), foot_R=(-.270, .080, 0, 0), foot_yaw=(16, -16))
act("SackChestPound", 84, {"Pound": 20, "Again": 32, "Roar": 46}, [
    (12, over(BIG, chest_pitch=16, hand_L=(.360, -.260, 1.150), hand_R=(-.360, -.240, 1.150), elbows=OUT, palms=FIST)), (20, over(BIG, chest_pitch=2, hand_R=(-.050, -.215, 1.260), hand_L=(.330, -.300, 1.120), elbows=OUT, palms=FIST)),
    (26, over(BIG, chest_pitch=6, hand_R=(-.260, -.380, 1.260), hand_L=(.240, -.330, 1.240), elbows=OUT, palms=FIST)), (32, over(BIG, chest_pitch=1, hand_L=(.050, -.215, 1.260), hand_R=(-.330, -.300, 1.120), elbows=OUT, palms=FIST)),
    (46, over(BIG, pelvis=(.0, .030, -.215), chest_pitch=-8, head_pitch=-22, hand_L=(.460, -.140, 1.020), hand_R=(-.460, -.130, 1.010), elbows=WIDE, palms=FIST)), (62, over(BIG, chest_pitch=-6, head_pitch=-18, hand_L=(.450, -.140, 1.030), hand_R=(-.450, -.130, 1.020), elbows=WIDE, palms=FIST))], left=False)
act("SackFlex", 92, {"Set": 22, "Hold": 34, "Drop": 66}, [
    (12, over(BIG, chest_pitch=20, hand_L=(.300, -.300, .980), hand_R=(-.300, -.290, .970), elbows=OUT, palms=FIST)), (24, over(BIG, chest_pitch=-2, head_pitch=-10, hand_L=(.480, -.140, 1.660), hand_R=(-.480, -.130, 1.650), elbows=((.90, -.10, -.35), (-.90, -.10, -.35)), palms=((-.90, .10, .20), (.90, .10, .20)))),
    (40, over(BIG, pelvis=(.0, .020, -.215), chest_pitch=-5, chest_yaw=6, head_yaw=10, head_pitch=-14, hand_L=(.440, -.150, 1.690), hand_R=(-.440, -.140, 1.680), elbows=((.90, -.10, -.35), (-.90, -.10, -.35)), palms=((-.90, .10, .20), (.90, .10, .20)))),
    (64, over(BIG, chest_pitch=-4, chest_yaw=-6, head_yaw=-10, head_pitch=-14, hand_L=(.450, -.150, 1.680), hand_R=(-.450, -.140, 1.670), elbows=((.90, -.10, -.35), (-.90, -.10, -.35)), palms=((-.90, .10, .20), (.90, .10, .20))))], left=False)
act("SackPointDown", 66, {"Point": 20, "Hold": 40}, [
    (10, over(STILL, chest_pitch=8, hand_R=(-.320, -.260, 1.420), elbows=OUT)), (20, over(BIG, chest_pitch=24, chest_yaw=12, head_pitch=22, hand_R=(-.180, -.480, .820), elbows=OUT, palms=((-.90, -.10, -.35), (.70, -.20, -.70)))),
    (28, over(BIG, chest_pitch=18, chest_yaw=8, head_pitch=14, hand_R=(-.200, -.440, .980), elbows=OUT)), (36, over(BIG, chest_pitch=26, chest_yaw=12, head_pitch=22, hand_R=(-.180, -.480, .790), elbows=OUT)), (46, over(BIG, chest_pitch=24, chest_yaw=12, head_pitch=6, hand_R=(-.190, -.470, .820), elbows=OUT))])
act("SackTeamGesture", 74, {"Call": 18, "Pump": 34, "Again": 46}, [
    (18, over(BIG, chest_yaw=-14, head_yaw=-24, hand_L=(.400, -.420, 1.260), hand_R=(-.480, -.360, 1.300), elbows=OUT, palms=OPEN)), (28, over(BIG, chest_pitch=12, chest_yaw=-10, head_yaw=-20, hand_L=(.300, -.320, 1.120), hand_R=(-.340, -.300, 1.140), elbows=OUT, palms=FIST)),
    (36, over(BIG, chest_pitch=2, chest_yaw=8, head_yaw=20, hand_L=(.440, -.400, 1.340), hand_R=(-.400, -.420, 1.320), elbows=OUT, palms=OPEN)), (48, over(BIG, chest_pitch=12, chest_yaw=8, head_yaw=18, hand_L=(.320, -.320, 1.120), hand_R=(-.300, -.320, 1.120), elbows=OUT, palms=FIST)), (58, over(STILL, chest_yaw=4, head_yaw=10))])
clip("SackGetUpCelebrate", 104, {"Rise": 34, "Pump": 58, "Stand": 98}, [
    (0, _half_kneel(pelvis=(.0, -.140, -.460))), (18, _half_kneel(pelvis=(.0, -.130, -.430), chest_pitch=18, head_pitch=-10, hand_L=(.300, -.300, .860), hand_R=(-.320, -.260, .900), elbows=OUT, palms=FIST)),
    (36, pose(pelvis=(.010, -.080, -.260), pelvis_pitch=12, chest_pitch=22, head_pitch=-8, foot_L=(.195, .110, 0, 18), foot_R=(-.200, -.140, 0, 0), hand_L=(.300, -.320, 1.060), hand_R=(-.300, -.300, 1.080), elbows=OUT, palms=FIST)),
    (52, over(BIG, chest_pitch=16, chest_yaw=-14, hand_R=(-.320, .0, 1.000), hand_L=(.260, -.340, 1.180), elbows=OUT, palms=FIST)), (60, over(BIG, chest_pitch=2, chest_yaw=14, head_pitch=-14, hand_R=(-.260, -.360, 1.700), hand_L=(.320, -.180, 1.060), elbows=OUT, palms=FIST)),
    (74, over(BIG, chest_pitch=0, chest_yaw=10, head_pitch=-14, hand_R=(-.260, -.340, 1.660), hand_L=(.320, -.180, 1.040), elbows=OUT, palms=FIST)), (104, STILL)])
act("TackleForLossReaction", 58, {"Fist": 16, "Down": 30}, [
    (9, over(STILL, chest_pitch=18, hand_R=(-.340, -.060, 1.060), elbows=OUT, palms=FIST)), (17, over(BIG, chest_pitch=22, chest_yaw=16, head_pitch=4, hand_R=(-.200, -.420, 1.020), hand_L=(.300, -.200, 1.000), elbows=OUT, palms=FIST)), (30, over(BIG, chest_pitch=18, chest_yaw=12, hand_R=(-.210, -.400, 1.040), elbows=OUT, palms=FIST)), (42, over(STILL, head_pitch=8))])
# Both forearms level: nothing there.
act("DefensiveStopSignal", 62, {"Out": 18, "Hold": 34}, [
    (10, over(STILL, chest_pitch=16, hand_L=(-.060, -.360, 1.180), hand_R=(.060, -.330, 1.120), elbows=OUT, palms=FLAT_PALMS)), (18, over(BIG, chest_pitch=8, hand_L=(.540, -.320, 1.140), hand_R=(-.540, -.310, 1.140), elbows=WIDE, palms=FLAT_PALMS)), (34, over(BIG, chest_pitch=8, head_yaw=12, hand_L=(.550, -.310, 1.130), hand_R=(-.550, -.300, 1.130), elbows=WIDE, palms=FLAT_PALMS)), (46, over(STILL, chest_pitch=10))], left=False)
act("FourthDownStop", 108, {"Point": 24, "Fists": 52, "Roar": 64}, [
    (12, over(STILL, chest_yaw=-10, hand_R=(-.340, -.120, 1.200), elbows=OUT)), (24, over(BIG, chest_pitch=8, chest_yaw=22, head_pitch=-6, hand_R=(-.120, -.700, 1.420), elbows=OUT)), (38, over(BIG, chest_pitch=8, chest_yaw=20, head_pitch=-8, hand_R=(-.130, -.690, 1.430), elbows=OUT)),
    (50, over(BIG, pelvis=(.0, -.010, -.270), chest_pitch=26, head_pitch=-4, hand_L=(.320, -.280, 1.060), hand_R=(-.320, -.270, 1.060), elbows=OUT, palms=FIST)), (64, over(BIG, pelvis=(.0, .040, -.220), chest_pitch=-10, head_pitch=-24, hand_L=(.480, -.160, 1.060), hand_R=(-.480, -.150, 1.050), elbows=WIDE, palms=FIST)),
    (86, over(BIG, chest_pitch=-7, head_pitch=-20, chest_yaw=8, hand_L=(.470, -.160, 1.050), hand_R=(-.470, -.150, 1.040), elbows=WIDE, palms=FIST))])
# Palms up, up, up: make some noise.
act("DefensiveHype", 92, {"Lift": 22, "Again": 40, "Third": 58}, [
    (12, over(BIG, chest_pitch=14, hand_L=(.440, -.300, .960), hand_R=(-.440, -.290, .960), elbows=OUT, palms=OPEN)), (22, over(BIG, chest_pitch=0, head_pitch=-14, hand_L=(.500, -.280, 1.520), hand_R=(-.500, -.270, 1.520), elbows=OUT, palms=OPEN)), (30, over(BIG, chest_pitch=12, chest_yaw=8, head_yaw=14, hand_L=(.440, -.320, 1.080), hand_R=(-.440, -.310, 1.080), elbows=OUT, palms=OPEN)),
    (40, over(BIG, chest_pitch=0, chest_yaw=10, head_yaw=16, head_pitch=-14, hand_L=(.500, -.280, 1.540), hand_R=(-.500, -.270, 1.540), elbows=OUT, palms=OPEN)), (48, over(BIG, chest_pitch=12, chest_yaw=-8, head_yaw=-14, hand_L=(.440, -.320, 1.080), hand_R=(-.440, -.310, 1.080), elbows=OUT, palms=OPEN)),
    (58, over(BIG, chest_pitch=0, chest_yaw=-10, head_yaw=-16, head_pitch=-14, hand_L=(.500, -.280, 1.540), hand_R=(-.500, -.270, 1.540), elbows=OUT, palms=OPEN)), (74, over(STILL, chest_pitch=8))], left=False)
act("DefensiveHeadNod", 46, {"Nod": 12, "Again": 24}, [(8, over(STILL, chest_pitch=6, head_pitch=-10, hand_L=(.300, -.120, .900))), (13, over(STILL, chest_pitch=12, head_pitch=16)), (19, over(STILL, chest_pitch=8, head_pitch=-6)), (25, over(STILL, chest_pitch=12, head_pitch=15)), (35, over(STILL, head_pitch=-2, head_yaw=10))])

# --- A ball that was not caught -------------------------------------------------------------------------------------

# Arms across and out, twice: incomplete.
CROSS = over(STILL, chest_pitch=16, hand_L=(-.120, -.430, 1.080), hand_R=(.120, -.390, 1.020), elbows=OUT, palms=FLAT_PALMS)
APART = over(STILL, pelvis=(.0, .010, -.140), chest_pitch=8, hand_L=(.560, -.340, 1.080), hand_R=(-.560, -.330, 1.080), elbows=WIDE, palms=FLAT_PALMS)
act("PassBreakupIncompleteSignal", 66, {"Cross": 10, "Out": 18, "Again": 36}, [(10, CROSS), (19, APART), (28, over(CROSS, head_pitch=-4)), (37, over(APART, head_pitch=-6, head_yaw=10)), (50, over(STILL, chest_pitch=9, hand_L=(.340, -.180, .940), hand_R=(-.340, -.160, .940)))], left=False)
act("PassBreakupFingerWag", 76, {"Up": 16, "Wag": 24}, [
    (15, over(STILL, chest_pitch=6, head_pitch=-4, hand_R=(-.340, -.360, 1.640), elbows=OUT, palms=((-.90, -.10, -.35), (.10, -.98, .10)))), (24, over(STILL, chest_pitch=6, head_yaw=-6, head_pitch=-4, hand_R=(-.480, -.330, 1.620), elbows=OUT, palms=((-.90, -.10, -.35), (.10, -.98, .10)))),
    (33, over(STILL, chest_pitch=6, head_yaw=6, head_pitch=-4, hand_R=(-.220, -.380, 1.640), elbows=OUT, palms=((-.90, -.10, -.35), (.10, -.98, .10)))), (42, over(STILL, chest_pitch=6, head_yaw=-6, head_pitch=-4, hand_R=(-.480, -.330, 1.620), elbows=OUT, palms=((-.90, -.10, -.35), (.10, -.98, .10)))),
    (52, over(STILL, chest_pitch=7, hand_R=(-.260, -.370, 1.600), elbows=OUT, palms=((-.90, -.10, -.35), (.10, -.98, .10))))])
act("PassBreakupChestTap", 50, {"Tap": 14, "Again": 24}, [(8, over(STILL, chest_pitch=8, hand_R=(-.230, -.340, 1.230), elbows=OUT)), (14, over(STILL, chest_pitch=4, head_pitch=-8, hand_R=(-.040, -.230, 1.320), elbows=OUT, palms=((-.90, -.10, -.35), (.10, .95, -.20)))), (19, over(STILL, chest_pitch=6, hand_R=(-.100, -.360, 1.320), elbows=OUT)),
                                                        (24, over(STILL, chest_pitch=4, head_pitch=-6, hand_R=(-.040, -.230, 1.320), elbows=OUT, palms=((-.90, -.10, -.35), (.10, .95, -.20)))), (36, over(STILL, hand_R=(-.280, -.220, 1.000)))])
act("PassBreakupPoint", 58, {"Point": 18, "Hold": 32}, [(9, over(STILL, chest_yaw=-10, hand_R=(-.320, -.160, 1.180), elbows=OUT)), (18, over(STILL, chest_yaw=14, head_yaw=-8, head_pitch=-4, hand_R=(-.260, -.690, 1.330), elbows=OUT)), (32, over(STILL, chest_yaw=13, head_yaw=-8, head_pitch=6, hand_R=(-.265, -.680, 1.320), elbows=OUT)), (44, over(STILL, hand_R=(-.300, -.260, 1.000)))])
act("PassBreakupTeammateReaction", 60, {"Clap": 16, "Again": 26, "Third": 36}, [(9, over(STILL, chest_pitch=10, head_yaw=-16, hand_L=(.240, -.400, 1.240), hand_R=(-.240, -.390, 1.240), elbows=OUT, palms=FIST))] +
    [(at, over(STILL, chest_pitch=12, head_yaw=-16, hand_L=(gap, -.420, 1.260), hand_R=(-gap, -.420, 1.260), elbows=OUT, palms=((-.98, -.10, .10), (.98, -.10, .10)))) for at, gap in ((16, .035), (21, .17), (26, .035), (31, .17), (36, .035))] + [(48, over(STILL, head_yaw=-8))])
# Off the turf or out of the reach, and the shoulders come back under his head.
act("PassBreakupRecovery", 44, {"Gather": 14, "Stand": 34}, [(14, over(SPENT, pelvis=(.0, .010, -.220), chest_pitch=26, head_pitch=-2, hand_L=(.310, -.300, .860), hand_R=(-.310, -.290, .850), elbows=OUT)), (30, over(STILL, chest_pitch=14, head_yaw=-14))],
    start=over(STILL, pelvis=(.0, -.060, -.280), pelvis_pitch=14, chest_pitch=38, head_pitch=-6, foot_L=(.230, -.160, 0, 0), foot_R=(-.230, .180, 0, 16), hand_L=(.460, -.420, 1.020), hand_R=(-.440, -.400, 1.000), elbows=WIDE))
# It was in his hands.
act("MissedInterceptionFrustration", 96, {"Look": 12, "Clasp": 34, "Drop": 66}, [
    (12, over(SPENT, chest_pitch=22, head_pitch=26, hand_L=(.140, -.400, 1.080), hand_R=(-.140, -.390, 1.070), palms=OPEN)), (24, over(STILL, chest_pitch=2, head_pitch=-16, hand_L=(.300, -.200, 1.620), hand_R=(-.300, -.190, 1.620), elbows=OUT)),
    (36, over(STILL, pelvis=(.0, .020, -.150), chest_pitch=6, head_pitch=10, hand_L=(.130, -.050, 1.820), hand_R=(-.130, -.040, 1.820), elbows=((.90, -.30, .10), (-.90, -.30, .10)), palms=((-.80, .30, -.45), (.80, .30, -.45)))),
    (58, over(STILL, pelvis=(.0, .030, -.160), chest_pitch=12, head_pitch=22, hand_L=(.130, -.080, 1.790), hand_R=(-.130, -.070, 1.790), elbows=((.90, -.30, .10), (-.90, -.30, .10)), palms=((-.80, .30, -.45), (.80, .30, -.45)))), (78, over(SPENT, head_pitch=20))], end=SPENT, left=False)
act("CoverageBeatenFrustration", 82, {"Look": 14, "Slap": 38}, [
    (14, over(SPENT, chest_yaw=-18, head_yaw=-30, head_pitch=4)), (28, over(STILL, chest_pitch=8, head_pitch=6, hand_R=(-.360, -.240, 1.260), elbows=OUT)), (37, over(SPENT, chest_pitch=22, head_pitch=20, hand_R=(-.200, -.180, .800), palms=((-.90, -.10, -.35), (.20, .90, -.30)))), (56, over(SPENT, pelvis=(.0, .030, -.130), hand_L=(.245, .030, 1.060), hand_R=(-.245, .030, 1.060), elbows=WIDE, head_pitch=22))], end=SPENT)

# --- What the offense makes of it -----------------------------------------------------------------------------------

act("ReceiverDropFrustration", 92, {"Look": 14, "Down": 40, "Shake": 58}, [
    (14, over(SPENT, chest_pitch=20, head_pitch=30, hand_L=(.110, -.330, 1.120), hand_R=(-.110, -.320, 1.110), palms=OPEN)), (30, over(SPENT, chest_pitch=20, head_pitch=32, hand_L=(.120, -.330, 1.110), hand_R=(-.120, -.320, 1.100), palms=OPEN)),
    (44, over(SPENT, chest_pitch=18, head_pitch=26, head_yaw=-14)), (54, over(SPENT, chest_pitch=16, head_pitch=22, head_yaw=14)), (64, over(SPENT, chest_pitch=16, head_pitch=20, head_yaw=-10)), (76, over(SPENT, head_yaw=4))], end=SPENT, left=False)
act("ReceiverMissedCatch", 66, {"Reach": 1, "Drop": 24}, [(12, over(STILL, chest_pitch=4, head_pitch=-10, hand_L=(.260, -.420, 1.460), hand_R=(-.260, -.410, 1.460), elbows=OUT, palms=OPEN)), (26, over(SPENT, chest_pitch=12, head_pitch=6, hand_L=(.300, -.140, .900), hand_R=(-.300, -.130, .900))), (44, over(SPENT, head_yaw=-18, head_pitch=4))], end=SPENT, left=False)
act("ReceiverHandsUp", 60, {"Out": 16, "Hold": 32}, [(16, over(STILL, chest_pitch=4, head_pitch=-6, hand_L=(.500, -.360, 1.160), hand_R=(-.500, -.350, 1.160), elbows=OUT, palms=OPEN)), (32, over(STILL, chest_pitch=5, head_pitch=-4, head_yaw=8, hand_L=(.510, -.350, 1.140), hand_R=(-.510, -.340, 1.140), elbows=OUT, palms=OPEN)), (46, over(SPENT, head_pitch=8))], end=SPENT, left=False)
act("ReceiverHeadShake", 54, {"Shake": 12}, [(10, over(SPENT, head_yaw=-16, head_pitch=14)), (20, over(SPENT, head_yaw=16, head_pitch=14)), (30, over(SPENT, head_yaw=-12, head_pitch=12)), (40, over(SPENT, head_yaw=6))], start=SPENT, end=SPENT, left=False)
act("ReceiverLookBack", 58, {"Turn": 16, "Hold": 34}, [(16, over(STILL, pelvis_yaw=-14, chest_yaw=-32, head_yaw=-52, head_pitch=0)), (34, over(STILL, pelvis_yaw=-14, chest_yaw=-30, head_yaw=-54, hand_L=(.200, -.240, .900)))])
act("ReceiverSelfTap", 50, {"Tap": 15, "Again": 25}, [(9, over(SPENT, hand_R=(-.230, -.340, 1.220), elbows=OUT)), (15, over(SPENT, head_pitch=16, hand_R=(-.050, -.250, 1.290), elbows=OUT, palms=((-.90, -.10, -.35), (.10, .95, -.20)))), (20, over(SPENT, hand_R=(-.100, -.360, 1.280), elbows=OUT)),
                                                      (25, over(SPENT, head_pitch=16, hand_R=(-.050, -.250, 1.290), elbows=OUT, palms=((-.90, -.10, -.35), (.10, .95, -.20)))), (37, SPENT)], start=SPENT, end=SPENT)
act("QBIncompleteReaction", 54, {"Drop": 14}, [(14, over(STILL, chest_pitch=6, head_pitch=-8, hand_L=(.320, -.200, .980), hand_R=(-.320, -.190, .980))), (26, over(SPENT, chest_pitch=16, head_pitch=20)), (40, over(SPENT, head_pitch=6))], left=False)
act("QBMissedThrowReaction", 78, {"Show": 16, "Slap": 44}, [
    (16, over(STILL, chest_pitch=8, head_pitch=-4, hand_R=(-.330, -.460, 1.360), elbows=OUT, palms=((-.90, -.10, -.35), (.20, -.60, -.75)))), (30, over(STILL, chest_pitch=8, hand_R=(-.340, -.440, 1.180), elbows=OUT, palms=((-.90, -.10, -.35), (.20, -.60, -.75)))),
    (42, over(SPENT, chest_pitch=18, head_pitch=22, hand_L=(.100, -.300, 1.080), hand_R=(-.040, -.320, 1.080), elbows=OUT, palms=((-.98, -.10, .10), (.98, -.10, .10)))), (58, over(SPENT, head_pitch=16))], end=SPENT)
act("QBPressureFrustration", 84, {"Hands": 18, "Point": 44}, [
    (18, over(STILL, chest_pitch=6, chest_yaw=-10, head_yaw=-18, hand_L=(.480, -.320, 1.120), hand_R=(-.500, -.320, 1.120), elbows=OUT, palms=OPEN)), (34, over(STILL, chest_yaw=-8, head_yaw=-16, hand_R=(-.300, -.260, 1.240), elbows=OUT)), (44, over(STILL, chest_pitch=12, chest_yaw=6, head_yaw=-14, hand_R=(-.330, -.620, 1.160), elbows=OUT)),
    (58, over(STILL, chest_yaw=4, head_yaw=-12, hand_R=(-.330, -.600, 1.140), elbows=OUT))], end=SPENT)
# Drawing the route in the air for him.
act("QBCommunicateReceiver", 104, {"Point": 18, "Draw": 44}, [
    (18, over(STILL, chest_yaw=10, head_yaw=-6, hand_R=(-.260, -.640, 1.320), elbows=OUT)), (32, over(STILL, chest_yaw=4, head_yaw=-6, hand_R=(-.180, -.420, 1.300), elbows=OUT)), (46, over(STILL, chest_yaw=8, head_yaw=-8, hand_R=(-.180, -.560, 1.480), elbows=OUT)),
    (60, over(STILL, chest_yaw=-6, head_yaw=-10, hand_R=(-.480, -.500, 1.460), elbows=OUT)), (78, over(STILL, head_pitch=10, hand_R=(-.330, -.300, 1.060), elbows=OUT)), (88, over(STILL, head_pitch=-4))])
act("QBEncourageTeammate", 64, {"Clap": 18, "Point": 42}, [(10, over(STILL, chest_pitch=10, hand_L=(.200, -.400, 1.200), hand_R=(-.200, -.390, 1.200), elbows=OUT))] +
    [(at, over(STILL, chest_pitch=12, hand_L=(gap, -.410, 1.220), hand_R=(-gap, -.410, 1.220), elbows=OUT, palms=((-.98, -.10, .10), (.98, -.10, .10)))) for at, gap in ((18, .035), (23, .16), (28, .035))] + [(42, over(STILL, chest_yaw=12, head_pitch=-4, hand_R=(-.230, -.660, 1.340), elbows=OUT)), (52, over(STILL, chest_yaw=8, head_pitch=8, hand_R=(-.250, -.600, 1.300), elbows=OUT))])
act("LinemanMissedBlock", 92, {"Look": 18, "Settle": 52}, [
    (18, over(SPENT, pelvis_yaw=-18, chest_yaw=-34, head_yaw=-46, head_pitch=2)), (36, over(SPENT, chest_yaw=-28, head_yaw=-40, head_pitch=10)), (54, over(SPENT, pelvis=(.0, .030, -.130), chest_pitch=16, head_pitch=26, hand_L=(.245, .030, 1.060), hand_R=(-.245, .030, 1.060), elbows=WIDE)),
    (74, over(SPENT, pelvis=(.020, .030, -.125), chest_pitch=18, head_pitch=24, head_yaw=8, hand_L=(.245, .030, 1.060), hand_R=(-.245, .030, 1.060), elbows=WIDE))], end=SPENT)
# On one knee, looking at the stick.
clip("RunnerStoppedShort", 100, {"Look": 16, "Shake": 40, "Rise": 72, "Stand": 96}, [
    (0, _half_kneel(pelvis=(.0, -.120, -.470))), (18, _half_kneel(pelvis=(.0, -.100, -.480), chest_pitch=24, head_yaw=-44, head_pitch=0, hand_L=(.180, -.320, .680), hand_R=(-.210, -.420, .610))), (38, _half_kneel(pelvis=(.0, -.100, -.480), chest_pitch=30, head_yaw=-36, head_pitch=14, hand_L=(.180, -.320, .680), hand_R=(-.210, -.420, .610))),
    (52, _half_kneel(pelvis=(.0, -.120, -.470), chest_pitch=38, head_pitch=26, hand_L=(.200, -.360, .620), hand_R=(-.210, -.420, .600))), (76, pose(pelvis=(.010, -.090, -.270), pelvis_pitch=14, chest_pitch=28, head_pitch=10, foot_L=(.195, .120, 0, 20), foot_R=(-.200, -.160, 0, 0), hand_L=(.200, -.340, .840), hand_R=(-.200, -.340, .840))), (100, SPENT)])
act("FumbleFrustration", 98, {"Hands": 22, "Slap": 52}, [
    (22, over(SPENT, chest_pitch=8, head_pitch=14, hand_L=(.130, -.060, 1.800), hand_R=(-.130, -.050, 1.800), elbows=((.90, -.30, .10), (-.90, -.30, .10)), palms=((-.80, .30, -.45), (.80, .30, -.45)))), (40, over(SPENT, chest_pitch=16, head_pitch=26, hand_L=(.130, -.100, 1.760), hand_R=(-.130, -.090, 1.760), elbows=((.90, -.30, .10), (-.90, -.30, .10)), palms=((-.80, .30, -.45), (.80, .30, -.45)))),
    (52, over(SPENT, pelvis=(.0, .040, -.210), chest_pitch=34, head_pitch=20, hand_L=(.190, -.240, .740), hand_R=(-.190, -.230, .740))), (72, over(SPENT, chest_pitch=22, head_pitch=26))], end=SPENT, left=False)
act("TurnoverDisappointment", 104, {"Hips": 24, "Turn": 60}, [
    (24, over(SPENT, pelvis=(.0, .030, -.125), chest_pitch=12, head_pitch=4, hand_L=(.245, .035, 1.060), hand_R=(-.245, .035, 1.060), elbows=WIDE)), (42, over(SPENT, pelvis=(.0, .030, -.130), chest_pitch=16, head_pitch=24, head_yaw=-12, hand_L=(.245, .035, 1.060), hand_R=(-.245, .035, 1.060), elbows=WIDE)),
    (64, over(SPENT, pelvis=(.020, .030, -.125), chest_pitch=15, chest_yaw=-12, head_pitch=14, head_yaw=-26, hand_L=(.245, .035, 1.060), hand_R=(-.245, .035, 1.060), elbows=WIDE)), (84, over(SPENT, head_pitch=18))], end=SPENT)

# --- Two of them ----------------------------------------------------------------------------------------------------

GRIP = ((-.90, -.10, -.35), (.75, -.55, -.30))


def reach(gap, forward, height, aside=0.0):
    """One point between two men, as each of them sees it: both offer the right hand."""
    return (aside, -forward, height), (-aside, -(gap - forward), height)


def help_up(name, gap, start, grips, rises, frames=88):
    """He sets his feet and bends; they take each other's wrists; he sits back and the other man does the work with his legs."""
    marks = {"Offer": 16, "Contact": 26, "Pull": 36, "Rise": 58, "Release": 70, "Stand": 84}
    leans = over(STILL, pelvis=(.0, .050, -.300), pelvis_pitch=18, chest_pitch=44, head_pitch=10, foot_L=(.250, -.170, 0, 0), foot_R=(-.230, .200, 0, 10), hand_L=(.300, -.240, .660), elbows=OUT, palms=GRIP)
    beats = [(0, STILL, start, gap, 0)]
    for at, forward, height, lean, man in grips:
        ours, his = reach(gap, forward, height)
        beats.append((at, over(leans, **lean, hand_R=ours), over(man, hand_R=his, palms=(man["palms"][0], GRIP[1])), gap, 0))
    beats += [(at, over(STILL, **one), over(STILL, **two), gap, 0) for at, one, two in rises] + [(frames, STILL, STILL, gap, 0)]
    duet(name + "Helper", name + "Helped", frames, marks, beats, left=False)


LET_GO = [(70, dict(pelvis=(.0, .0, -.130), chest_pitch=15, hand_R=(-.120, -.400, 1.080), elbows=OUT), dict(pelvis=(.0, .0, -.140), chest_pitch=15, hand_R=(-.120, -.380, 1.080), elbows=OUT))]
KNEELS = _half_kneel(pelvis=(.0, -.080, -.480), chest_pitch=22, head_pitch=-14, hand_L=(.220, -.300, .540))
HALFWAY = pose(pelvis=(.010, -.040, -.330), pelvis_pitch=16, chest_pitch=30, head_pitch=-8, foot_L=(.200, .180, 0, 30), foot_R=(-.205, -.180, 0, 0), hand_L=(.260, -.300, .800), elbows=OUT)
help_up("TeammateHelpUpProne", 1.25, over(ground_pose(), pelvis=(.0, -.120, -.780), chest_pitch=70, head_pitch=20, hand_L=(.300, -.560, .170), hand_R=(-.300, -.560, .170)), [
    (18, .66, .640, dict(pelvis=(.0, .040, -.380), chest_pitch=56), pose(pelvis=(.060, .0, -.640), pelvis_pitch=38, pelvis_bank=10, chest_pitch=46, head_pitch=-6, foot_L=(.190, .420, .010, 100), foot_R=(-.200, .260, .010, 74), hand_L=(.320, -.420, .170), elbows=OUT, palms=FLAT_PALMS)),
    (30, .66, .700, dict(pelvis=(.0, .060, -.350), chest_pitch=50), KNEELS), (44, .58, .860, dict(pelvis=(.0, .160, -.260), pelvis_pitch=8, chest_pitch=28), over(KNEELS, pelvis=(.0, -.140, -.430))),
    (58, .56, 1.020, dict(pelvis=(.0, .120, -.180), pelvis_pitch=4, chest_pitch=20, hand_L=(.280, -.200, .860)), HALFWAY)], LET_GO)
help_up("TeammateHelpUpSeated", 1.30, pose(pelvis=(.0, .300, -.850), pelvis_pitch=-26, chest_pitch=8, head_pitch=-6, foot_L=(.200, -.420, 0, -10), foot_R=(-.200, -.340, 0, -6), hand_L=(.300, .420, .150), hand_R=(-.180, .0, .560), knee_pole=SUPINE, elbows=((.70, .30, -.40), (-.60, .10, -.60)),
                                            palms=((-.18, .06, -.98), (.85, -.29, -.43))), [
    (18, .78, .660, dict(pelvis=(.0, .020, -.380), chest_pitch=56), pose(pelvis=(.0, .260, -.820), pelvis_pitch=-14, chest_pitch=22, head_pitch=-14, foot_L=(.200, -.300, 0, 0), foot_R=(-.200, -.250, 0, 0), hand_L=(.320, .340, .160), knee_pole=SUPINE, elbows=((.70, .30, -.40), (-.60, .10, -.60)), palms=FLAT_PALMS)),
    (30, .78, .700, dict(pelvis=(.0, .050, -.340), chest_pitch=50), pose(pelvis=(.0, .180, -.800), pelvis_pitch=2, chest_pitch=34, head_pitch=-14, foot_L=(.200, -.200, 0, 4), foot_R=(-.200, -.180, 0, 4), hand_L=(.320, .260, .180), knee_pole=(0, -.80, .55), elbows=((.70, .30, -.40), (-.60, .10, -.60)), palms=FLAT_PALMS)),
    # Backside off the ground, all of it over his feet.
    (44, .66, .860, dict(pelvis=(.0, .190, -.270), pelvis_pitch=4, chest_pitch=24), pose(pelvis=(.0, .060, -.560), pelvis_pitch=26, chest_pitch=46, head_pitch=-16, foot_L=(.200, -.160, 0, 10), foot_R=(-.200, -.140, 0, 10), hand_L=(.330, -.060, .600), knee_pole=(0, -.95, .20), elbows=OUT, palms=FLAT_PALMS)),
    (58, .62, 1.020, dict(pelvis=(.0, .130, -.180), pelvis_pitch=2, chest_pitch=18, hand_L=(.280, -.200, .860)), pose(pelvis=(.0, -.040, -.280), pelvis_pitch=18, chest_pitch=30, head_pitch=-8, foot_L=(.200, -.130, 0, 0), foot_R=(-.200, -.060, 0, 0), hand_L=(.280, -.260, .860), elbows=OUT))], LET_GO)
help_up("TeammateHelpUpKneeling", 1.15, over(_half_kneel(), pelvis=(.0, -.120, -.480)), [
    (18, .62, .760, dict(pelvis=(.0, .030, -.260), chest_pitch=42), KNEELS), (30, .62, .820, dict(pelvis=(.0, .050, -.250), chest_pitch=38), over(KNEELS, chest_pitch=26)), (44, .56, .940, dict(pelvis=(.0, .110, -.210), pelvis_pitch=6, chest_pitch=24), over(HALFWAY, pelvis=(.010, -.080, -.380))),
    (58, .54, 1.040, dict(pelvis=(.0, .080, -.160), pelvis_pitch=4, chest_pitch=18, hand_L=(.280, -.200, .860)), over(HALFWAY, pelvis=(.010, -.030, -.240), chest_pitch=22))], LET_GO, frames=84)


def meet(name, gap, frames, marks, ours, his=None, left=False):
    """Two men facing each other; ``ours``/``his`` are (frame, pose) lists.  Left out, the second does what the first does."""
    his = his or ours
    duet(name + "First", name + "Second", frames, marks, [(0, STILL, STILL, gap, 0)] + [(at, a, b, gap, 0) for (at, a), (_, b) in zip(ours, his)] + [(frames, STILL, STILL, gap, 0)], left=left)


def both(gap, height, aside=.0, **body):
    return over(STILL, **{"elbows": OUT, **body, "hand_R": (aside, -gap / 2 + .012, height)})


SLAP = ((-.90, -.10, -.35), (.10, -.97, .20))
meet("TeammateHandSlap", 1.04, 46, {"Contact": 16}, [(9, over(STILL, chest_yaw=-12, hand_R=(-.360, -.180, 1.180), elbows=OUT)), (16, both(1.04, 1.180, chest_yaw=12, chest_pitch=14, palms=SLAP)), (24, over(STILL, chest_yaw=8, hand_R=(-.120, -.420, 1.120), elbows=OUT)), (34, over(STILL, hand_R=(-.270, -.180, .950)))])
meet("TeammateLowFive", 1.04, 48, {"Contact": 18}, [(10, over(STILL, chest_yaw=-14, hand_R=(-.380, .080, .960))), (18, both(1.04, .880, chest_yaw=12, chest_pitch=19, head_pitch=6, palms=((-.90, -.10, -.35), (.10, -.80, .58)))), (27, over(STILL, chest_yaw=10, hand_R=(-.040, -.380, 1.060))), (37, STILL)])
meet("TeammateHighFive", 1.00, 58, {"Contact": 22}, [
    (10, over(STILL, pelvis=(.0, .010, -.180), chest_yaw=-16, chest_pitch=8, hand_R=(-.400, .020, 1.500), elbows=OUT)), (22, both(1.00, 1.900, -.060, pelvis=(.0, -.030, -.070), chest_yaw=12, chest_pitch=6, head_pitch=-16, foot_L=(.175, -.050, 0, 6), foot_R=(-.185, .070, 0, 22), palms=SLAP)),
    (31, over(STILL, chest_yaw=8, hand_R=(-.200, -.440, 1.640), elbows=OUT)), (44, over(STILL, hand_R=(-.290, -.240, 1.040)))])
# Off the ground a little, near shoulders together.
BUMP = over(STILL, pelvis=(-.020, -.130, .060), chest_yaw=40, chest_pitch=6, chest_bank=-6, head_yaw=-24, foot_L=(.170, .020, .120, 20), foot_R=(-.170, .060, .090, 26), hand_L=(.380, .060, 1.160), hand_R=(-.260, -.120, 1.040), elbows=WIDE, palms=FIST)
meet("TeammateShoulderBump", .86, 60, {"Contact": 20, "Land": 30}, [(11, over(STILL, pelvis=(.0, .040, -.260), pelvis_pitch=10, chest_pitch=24, chest_yaw=-14, hand_L=(.320, .060, .960), hand_R=(-.320, .060, .960))), (20, BUMP), (31, over(BIG, pelvis=(.0, .040, -.220), chest_pitch=16, chest_yaw=10, hand_L=(.380, -.160, 1.020), hand_R=(-.360, -.140, 1.010))), (45, over(STILL, chest_yaw=4))], left=True)
HAND_UP = over(STILL, chest_pitch=10, chest_yaw=8, hand_R=(-.240, -.360, 1.600), elbows=OUT)
TAPS = over(STILL, pelvis=(.0, -.060, -.120), chest_pitch=16, chest_yaw=16, hand_R=(-.040, -.560, 1.800), elbows=OUT, palms=((-.90, -.10, -.35), (.10, -.50, -.85)))
meet("TeammateHelmetTap", .74, 56, {"Contact": 18, "Again": 28}, [(10, HAND_UP), (18, TAPS), (23, over(TAPS, hand_R=(-.050, -.520, 1.880))), (28, TAPS), (40, over(STILL, hand_R=(-.270, -.300, 1.060)))],
     [(10, over(STILL, head_pitch=6)), (18, over(STILL, chest_pitch=13, head_pitch=14)), (23, over(STILL, head_pitch=8)), (28, over(STILL, chest_pitch=13, head_pitch=14)), (40, over(STILL, head_pitch=-2))])
PATS = over(STILL, pelvis=(.0, -.060, -.120), chest_pitch=15, chest_yaw=20, hand_R=On("Shoulder", 1, .01), elbows=OUT)
meet("TeammateBackPat", .72, 60, {"Contact": 18, "Again": 30}, [(10, over(STILL, chest_yaw=8, hand_R=(-.250, -.380, 1.420), elbows=OUT)), (18, PATS), (24, over(PATS, hand_R=On("Shoulder", 1, .12))), (30, PATS), (44, over(STILL, hand_R=(-.290, -.260, 1.060)))],
     [(10, STILL), (18, over(STILL, chest_yaw=-6, chest_bank=3, head_pitch=6)), (24, STILL), (30, over(STILL, chest_yaw=-6, chest_bank=3, head_pitch=8)), (44, over(STILL, head_pitch=-4))])
TALKS = over(STILL, pelvis=(.0, -.050, -.130), chest_pitch=17, chest_yaw=12, head_pitch=4, hand_R=On("Shoulder", 1, .01), hand_L=(.260, -.330, 1.060), elbows=OUT)
meet("TeammateEncouragement", .76, 104, {"Contact": 20, "Release": 76}, [(11, over(STILL, chest_yaw=6, hand_R=(-.250, -.380, 1.360), elbows=OUT)), (20, TALKS), (40, over(TALKS, head_pitch=10, hand_L=(.240, -.400, 1.140))), (58, over(TALKS, head_pitch=2, hand_L=(.280, -.360, 1.060))), (76, over(TALKS, head_pitch=8)), (90, over(STILL, hand_R=(-.290, -.280, 1.060)))],
     [(11, over(SPENT, head_pitch=16)), (20, over(SPENT, head_pitch=14)), (40, over(SPENT, head_pitch=4)), (58, over(SPENT, head_pitch=12)), (76, over(STILL, head_pitch=0)), (90, STILL)])
PALMS = over(STILL, pelvis=(.0, -.020, -.080), chest_pitch=5, head_pitch=-16, elbows=OUT, palms=((-.10, -.97, .20), (.10, -.97, .20)), hand_L=(.230, -.480, 1.860), hand_R=(-.230, -.480, 1.860))
meet("TeammateCelebrateTogether", .98, 96, {"Contact": 20, "Fists": 46}, [(10, over(STILL, pelvis=(.0, .020, -.210), chest_pitch=18, hand_L=(.320, -.160, 1.120), hand_R=(-.320, -.150, 1.120), elbows=OUT)), (20, PALMS), (32, over(STILL, chest_pitch=10, hand_L=(.300, -.340, 1.300), hand_R=(-.300, -.330, 1.300), elbows=OUT)),
                                                                         (46, over(BIG, chest_pitch=14, head_pitch=-12, hand_L=(.260, -.330, 1.150), hand_R=(-.260, -.320, 1.150), elbows=OUT, palms=FIST)), (60, over(BIG, chest_pitch=-2, head_pitch=-20, hand_L=(.360, -.260, 1.200), hand_R=(-.360, -.250, 1.200), elbows=OUT, palms=FIST)), (80, over(STILL, chest_pitch=8))])

# --- Getting back ---------------------------------------------------------------------------------------------------


def swings(base, frames, sweep, bob=.008, roll=2.5):
    """The trunk of a man walking: one arm through with the other leg, and no hurry about any of it.  Worn over the gait."""
    keys = []
    for beat, side in ((0, 0), (.25, 1), (.5, 0), (.75, -1), (1, 0)):
        x, y, z = base["pelvis"]
        (lx, ly, lz), (rx, ry, rz) = base["hand_L"], base["hand_R"]
        keys.append((round(frames * beat), over(base, pelvis=(x + .010 * side, y, z + bob * abs(side)), chest_yaw=base["chest_yaw"] + roll * side, chest_bank=base["chest_bank"] + side,
                                                hand_L=(lx, ly - sweep * side, lz + .35 * sweep * max(side, 0)), hand_R=(rx, ry + sweep * side, rz + .35 * sweep * max(-side, 0)))))
    return keys


for name, base, frames, sweep, roll in (
        ("WalkBackToHuddle", STILL, 62, .110, 3), ("JogBackToHuddle", over(STILL, chest_pitch=15, hand_L=(.285, -.200, 1.060), hand_R=(-.285, -.180, 1.055), elbows=OUT), 44, .150, 6),
        ("WalkToLine", over(STILL, chest_pitch=8, head_pitch=-4, hand_L=(.290, -.090, .880), hand_R=(-.290, -.070, .875)), 58, .070, 2)):
    clip(name, frames, {"Set": 1}, swings(base, frames, sweep, roll=roll), loop=True, left=False)
act("TurnAndReset", 48, {"Turn": 12, "Set": 34}, [(12, over(STILL, pelvis_yaw=-12, chest_yaw=-28, head_yaw=-40)), (26, over(STILL, chest_yaw=-10, head_yaw=-12, head_pitch=4))])


def rests(name, base, frames, breath=2.6, look=6, left=False):
    """Standing and getting his wind back."""
    x, y, z = base["pelvis"]
    clip(name, frames, {"Set": 1}, [(round(frames * at / 8), over(base, pelvis=(x + .014 * s, y, z + .004 * b), pelvis_bank=base["pelvis_bank"] + 1.6 * s, chest_pitch=base["chest_pitch"] - breath * b, head_pitch=base["head_pitch"] + breath * .7 * b, head_yaw=base["head_yaw"] + look * s))
                                    for at, b, s in ((0, 0, 0), (1, 1, .5), (2, 0, .9), (3, 1, 1), (4, 0, .5), (5, 1, -.2), (6, 0, -.7), (7, 1, -.6), (8, 0, 0))], loop=True, left=left)


HIPS = {"hand_L": (.245, .035, 1.060), "hand_R": (-.245, .035, 1.060), "elbows": WIDE}
rests("HandsOnHips", over(STILL, chest_pitch=9, head_pitch=4, **HIPS), 150)
rests("HandsOnKnees", over(STILL, pelvis=(.0, .110, -.250), pelvis_pitch=30, chest_pitch=54, head_pitch=6, foot_L=(.250, -.040, 0, 0), foot_R=(-.250, .040, 0, 0), hand_L=(.225, -.260, .570), hand_R=(-.225, -.250, .570), elbows=OUT, palms=((-.30, .55, -.75), (.30, .55, -.75))), 132, breath=4.0, look=8)
rests("CatchBreath", over(SPENT, chest_pitch=20, head_pitch=18, hand_L=(.250, -.020, 1.040), elbows=(WIDE[0], LOOSE[1])), 120, breath=4.4, look=3, left=True)
act("AdjustGloves", 96, {"Pull": 24, "Other": 58}, [
    (18, over(STILL, chest_pitch=15, head_pitch=22, hand_L=(.070, -.340, 1.130), hand_R=(-.040, -.350, 1.120), elbows=OUT)), (30, over(STILL, chest_pitch=15, head_pitch=24, hand_L=(.060, -.370, 1.150), hand_R=(-.090, -.270, 1.080), elbows=OUT)), (44, over(STILL, chest_pitch=15, head_pitch=22, hand_L=(.050, -.340, 1.120), hand_R=(-.050, -.340, 1.130), elbows=OUT)),
    (58, over(STILL, chest_pitch=15, head_pitch=24, hand_L=(.090, -.270, 1.080), hand_R=(-.060, -.370, 1.150), elbows=OUT)), (76, over(STILL, chest_pitch=12, head_pitch=10, hand_L=(.200, -.260, 1.000), hand_R=(-.200, -.250, 1.000)))], left=False)
act("AdjustShoulderPads", 78, {"Grab": 18, "Hitch": 32}, [
    (18, over(STILL, chest_pitch=8, head_pitch=6, hand_L=(.130, -.230, 1.350), hand_R=(-.130, -.220, 1.350), elbows=OUT, palms=((-.10, .95, -.20), (.10, .95, -.20)))), (30, over(STILL, pelvis=(.0, .0, -.125), chest_pitch=3, chest_bank=4, head_pitch=0, hand_L=(.135, -.240, 1.400), hand_R=(-.135, -.230, 1.390), elbows=OUT, palms=((-.10, .95, -.20), (.10, .95, -.20)))),
    (42, over(STILL, chest_pitch=9, chest_bank=-4, hand_L=(.130, -.230, 1.330), hand_R=(-.130, -.220, 1.340), elbows=OUT, palms=((-.10, .95, -.20), (.10, .95, -.20)))), (60, over(STILL, hand_L=(.260, -.200, 1.000), hand_R=(-.260, -.190, 1.000)))], left=False)
act("AdjustHelmet", 72, {"Grab": 18, "Set": 34}, [(18, over(STILL, chest_pitch=7, head_pitch=10, hand_R=(-.120, -.290, 1.560), elbows=OUT, palms=((-.90, -.10, -.35), (.50, .80, .10)))), (28, over(STILL, chest_pitch=6, head_pitch=-4, head_bank=-4, hand_R=(-.120, -.285, 1.575), elbows=OUT, palms=((-.90, -.10, -.35), (.50, .80, .10)))),
                                                (38, over(STILL, chest_pitch=7, head_pitch=4, head_bank=3, hand_R=(-.120, -.290, 1.555), elbows=OUT, palms=((-.90, -.10, -.35), (.50, .80, .10)))), (54, over(STILL, hand_R=(-.270, -.260, 1.060)))])
act("ShakeOutArms", 70, {"Shake": 12}, [(at, over(STILL, chest_pitch=9, chest_bank=2 * s, hand_L=(.330 + .030 * s, -.140, .850 + .050 * abs(s)), hand_R=(-.330 + .030 * s, -.120, .850 + .040 * (1 - abs(s))))) for at, s in ((10, 1), (17, -1), (24, 1), (31, -1), (38, .6), (46, -.5), (56, 0))], left=False)
act("BrushOffJersey", 74, {"Brush": 16, "Again": 32}, [
    (12, over(STILL, chest_pitch=16, head_pitch=24, hand_R=(-.070, -.260, 1.260), elbows=OUT, palms=((-.90, -.10, -.35), (.10, .95, -.20)))), (20, over(STILL, chest_pitch=16, head_pitch=26, hand_R=(-.140, -.280, 1.040), elbows=OUT, palms=((-.90, -.10, -.35), (.10, .95, -.20)))), (29, over(STILL, chest_pitch=15, head_pitch=24, hand_R=(-.080, -.260, 1.240), elbows=OUT, palms=((-.90, -.10, -.35), (.10, .95, -.20)))),
    (37, over(STILL, chest_pitch=16, head_pitch=26, hand_R=(-.150, -.270, 1.020), elbows=OUT, palms=((-.90, -.10, -.35), (.10, .95, -.20)))), (54, over(STILL, head_pitch=6))])
act("LookToSideline", 76, {"Look": 16, "Back": 56}, [(16, over(STILL, pelvis_yaw=-8, chest_yaw=-24, head_yaw=-46, head_pitch=-2)), (38, over(STILL, pelvis_yaw=-8, chest_yaw=-22, head_yaw=-50, head_pitch=-4, hand_R=(-.250, -.180, .960))), (54, over(STILL, chest_yaw=-18, head_yaw=-40, head_pitch=8))])
act("CommunicateAssignment", 92, {"Point": 18, "Other": 46}, [
    (18, over(STILL, chest_yaw=10, head_yaw=-14, hand_R=(-.360, -.600, 1.260), elbows=OUT)), (32, over(STILL, head_yaw=-6, hand_R=(-.220, -.420, 1.260), hand_L=(.250, -.380, 1.200), elbows=OUT)), (46, over(STILL, chest_yaw=-10, head_yaw=16, hand_L=(.380, -.590, 1.260), hand_R=(-.230, -.400, 1.180), elbows=OUT)), (64, over(STILL, head_yaw=6, hand_L=(.250, -.380, 1.120), hand_R=(-.250, -.370, 1.110), elbows=OUT)), (78, STILL)])
act("PointToTeammate", 52, {"Point": 16, "Nod": 30}, [(16, over(STILL, chest_yaw=8, head_yaw=-18, hand_R=(-.400, -.560, 1.300), elbows=OUT)), (30, over(STILL, chest_yaw=7, head_yaw=-18, head_pitch=12, hand_R=(-.400, -.550, 1.290), elbows=OUT)), (40, over(STILL, head_yaw=-10, hand_R=(-.310, -.240, 1.000)))])
# Rises that do not all take the same second and a third.
clip("StandFromKneel", 58, {"Push": 14, "Rise": 34, "Stand": 54}, [
    (0, _half_kneel(pelvis=(.0, -.120, -.480), chest_pitch=30, hand_L=(.180, -.360, .640), hand_R=(-.210, -.420, .600))), (16, _half_kneel(pelvis=(.0, -.200, -.430), chest_pitch=40, hand_L=(.190, -.420, .640), hand_R=(-.210, -.440, .640))),
    (34, pose(pelvis=(.010, -.110, -.270), pelvis_pitch=14, chest_pitch=30, foot_L=(.195, .150, 0, 24), foot_R=(-.200, -.180, 0, 0), hand_L=(.220, -.340, .820), hand_R=(-.200, -.380, .800))), (58, STILL)])
clip("RollToKneel", 66, {"Roll": 14, "Knee": 48}, [
    (0, _side_left()), (15, pose(pelvis=(.210, -.020, -.720), pelvis_bank=58, pelvis_yaw=-10, chest_pitch=24, chest_bank=40, head_bank=16, foot_L=(.060, -.120, .010, 58), foot_R=(-.200, -.060, .040, 46), hand_L=(.610, -.240, .150), hand_R=(.220, -.400, .300), knee_pole=(.20, -.60, .60), palms=FLAT_PALMS)),
    (32, pose(pelvis=(.110, -.080, -.610), pelvis_pitch=24, pelvis_bank=24, chest_pitch=42, chest_bank=16, foot_L=(.130, .260, .010, 74), foot_R=(-.200, -.120, .030, 18), hand_L=(.440, -.480, .180), hand_R=(.040, -.560, .260), knee_pole=((.20, -.90, 0), (0, -.80, .50)), palms=FLAT_PALMS)),
    (66, _half_kneel(pelvis=(.0, -.120, -.480), chest_pitch=30, head_pitch=14, hand_L=(.180, -.360, .640), hand_R=(-.210, -.420, .600)))])
RISES = (("SlowGetUp", 132, {"Push": 30, "Knee": 66, "Rise": 100, "Stand": 128}, (0, 22, 40, 60, 82, 106, 132)), ("QuickGetUp", 50, {"Push": 6, "Knee": 20, "Rise": 34, "Stand": 48}, (0, 6, 11, 18, 25, 35, 50)))
for name, frames, marks, at in RISES:
    tired = name[0] == "S"
    clip(name, frames, marks, list(zip(at, (
        ground_pose(), over(ground_pose(), pelvis=(.0, -.320, -.780), chest_pitch=74, head_pitch=40, hand_L=(.300, -.700, .170), hand_R=(-.290, -.680, .170)),
        pose(pelvis=(.0, -.140, -.600), pelvis_pitch=54, chest_pitch=60, head_pitch=20, foot_L=(.190, .420, .010, 92), foot_R=(-.200, .400, .010, 88), hand_L=(.280, -.660, .170), hand_R=(-.270, -.640, .170), elbows=PRONE_ELBOWS, palms=FLAT_PALMS),
        _half_kneel(pelvis=(.0, -.200, -.480), chest_pitch=48 if tired else 40, head_pitch=22 if tired else 0), _half_kneel(pelvis=(.0, -.160, -.450), chest_pitch=40 if tired else 34, head_pitch=26 if tired else 0, hand_L=(.200, -.400, .640), hand_R=(-.210, -.440, .640)),
        pose(pelvis=(.010, -.080, -.280), pelvis_pitch=16, chest_pitch=36 if tired else 26, head_pitch=14 if tired else -4, foot_L=(.200, .130, 0, 22), foot_R=(-.205, -.170, 0, 0), hand_L=(.210, -.340, .740), hand_R=(-.205, -.360, .740)),
        SPENT if tired else STILL))))
