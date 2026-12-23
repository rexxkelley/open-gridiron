"""A ball on the ground, for the M3 library: losing it, going for it, missing it, and two or three men on it at once.

A recovery starts on the tick the simulation commits a man to it, and ``Hands`` is the frame his hands arrive, so at full
speed the clip and the ruling agree.  At ``Hands`` the ball is ahead of his root by the reach of that technique
(ContactRuntime.LooseBall): .45 falling on it, .35 on a knee, .55 sliding, .95 diving, .70 reaching, .35 scooping it, and
1.10 for a man who comes to a ball somebody is already on.  What follows a miss is a clip of its own that starts there.

The men in a pile are written round one ball: each in his own space, with his hands where it is.

Naming: a base name uses the right hand or falls to the left.  ``Left`` is the mirror image; a clip the football world
calls by its side says so.
"""

from coverage import sided
from line import DOWN, OUT, churn, over
from movement import RUN_L, RUN_R, WIDE, run
from paired import On, duet
from poses import ground_pose, pose
from tackles import FLAT_PALMS, PRONE_ELBOWS, _half_kneel, _side_left, clip

SCOOP = ((-.45, -.55, .70), (.45, -.55, .70))
HUG = ((-.80, .45, -.30), (.80, .45, -.30))
IN = ((.45, .30, -.84), (-.45, .30, -.84))
FALLING = ((.60, -.45, -.55), (-.60, -.45, -.55))

# Low over his feet, eyes on it, hands on the way.
GATHERS = pose(pelvis=(.0, .010, -.330), pelvis_pitch=22, chest_pitch=46, head_pitch=22, foot_L=(.200, -.200, 0, 2), foot_R=(-.200, .210, 0, 30), foot_yaw=(6, -8),
               hand_L=(.230, -.480, .680), hand_R=(-.220, -.480, .660), elbows=OUT, palms=SCOOP)
# Chest on the ball, elbows shut, knees coming up under him.
CURLED = pose(pelvis=(.010, .090, -.770), pelvis_pitch=66, chest_pitch=88, chest_bank=6, head_pitch=66, head_yaw=20, foot_L=(.170, .560, .010, 140), foot_R=(-.190, .470, .010, 128),
              hand_L=(.085, -.430, .165), hand_R=(-.090, -.400, .150), elbows=IN, palms=HUG, knee_pole=(0, -.55, -.80))
# The same on his left side: back to whoever is coming.
ROUND_IT = _side_left(pelvis=(.140, .080, -.740), pelvis_bank=62, pelvis_pitch=24, chest_pitch=40, chest_bank=60, head_pitch=28, head_bank=34, foot_L=(.040, -.120, .010, 62),
                      foot_R=(-.120, .100, .060, 70), hand_L=(.300, -.440, .170), hand_R=(.160, -.480, .260), elbows=IN, palms=HUG)

# --- Losing it ------------------------------------------------------------------------------------------------------

HELD = over(RUN_R, right_tuck=1.0, hand_R=(-.170, -.300, 1.120))
# The blow comes from in front: the arm is knocked open and closes again on nothing.
clip("FumbleHitRelease", 46, {"Out": 1, "Empty": 10, "Look": 20}, [
    (0, over(HELD, pelvis=(.0, .040, -.190), chest_pitch=14)),
    (6, over(RUN_L, pelvis=(.0, .080, -.220), pelvis_pitch=-2, chest_pitch=4, chest_yaw=16, chest_bank=-6, head_pitch=14, hand_R=(-.420, -.460, 1.160), hand_L=(.440, -.240, 1.180), elbows=WIDE)),
    (13, over(RUN_R, pelvis=(.0, .030, -.230), chest_pitch=26, chest_yaw=8, head_pitch=30, hand_R=(-.120, -.330, 1.080), hand_L=(.110, -.370, 1.060), elbows=IN, palms=HUG)),
    (24, over(RUN_L, pelvis=(.0, .0, -.250), chest_pitch=38, chest_yaw=-18, head_pitch=30, head_yaw=-26, hand_R=(-.330, -.460, .820), hand_L=(.260, -.330, .950), elbows=OUT)),
    (46, over(GATHERS, chest_yaw=-10, head_yaw=-14)),
])
# Raked from behind: the shoulder is pulled back with the ball and the trunk goes after it.
clip("FumbleStripRelease", 46, {"Out": 1, "Empty": 8, "Look": 18}, [
    (0, HELD),
    (5, over(RUN_L, chest_yaw=-26, chest_bank=8, head_yaw=-20, hand_R=(-.420, .100, .960), elbows=((.58, .10, -.81), (-.70, .50, -.40)))),
    (12, over(RUN_R, pelvis=(.0, -.010, -.200), chest_pitch=28, chest_yaw=-34, chest_bank=10, head_pitch=24, head_yaw=-42, hand_R=(-.500, -.020, .740), hand_L=(.280, -.300, 1.060), elbows=WIDE)),
    (24, over(RUN_L, pelvis=(.0, .020, -.270), pelvis_yaw=-14, chest_pitch=40, chest_yaw=-38, head_pitch=26, head_yaw=-36, hand_R=(-.440, -.260, .620), hand_L=(.180, -.420, .840), elbows=OUT)),
    (46, over(GATHERS, chest_yaw=-20, head_yaw=-24)),
])
# He is going down without it and the arm still goes out.
clip("FumbleReachRecovery", 50, {"Out": 1, "Reach": 16, "Down": 28}, [
    (0, over(HELD, pelvis=(.0, .0, -.280), chest_pitch=30)),
    (9, over(GATHERS, pelvis=(.020, -.060, -.460), pelvis_pitch=34, chest_pitch=60, chest_yaw=12, head_pitch=26, foot_R=(-.200, .320, .010, 52), hand_R=(-.230, -.820, .660), hand_L=(.320, -.420, .620), elbows=FALLING)),
    (18, pose(pelvis=(.020, -.180, -.660), pelvis_pitch=58, chest_pitch=76, chest_yaw=16, head_pitch=40, foot_L=(.180, .420, .030, 94), foot_R=(-.190, .440, .060, 100), hand_R=(-.160, -1.120, .300),
              hand_L=(.380, -.640, .170), elbows=PRONE_ELBOWS, palms=((-.18, -.06, -.98), (.40, -.30, -.86)), knee_pole=(0, -.55, -.80))),
    (30, over(ground_pose(), chest_yaw=10, hand_R=(-.120, -1.180, .170), hand_L=(.390, -.800, .200))),
    (50, over(ground_pose(), hand_R=(-.200, -1.080, .190))),
])
# The arm was cocked: it comes through with nothing in it.
clip("FumbleQuarterbackHit", 48, {"Out": 1, "Through": 9, "Look": 20}, [
    (0, pose(pelvis=(.0, .010, -.160), chest_pitch=8, chest_yaw=-28, foot_L=(.200, -.210, 0, 0), foot_R=(-.200, .200, 0, 16), hand_R=(-.420, .080, 1.640), hand_L=(.320, -.300, 1.280), elbows=WIDE)),
    (7, pose(pelvis=(.020, -.070, -.210), pelvis_pitch=10, chest_pitch=28, chest_yaw=24, chest_bank=-8, head_yaw=-6, foot_L=(.200, -.230, 0, 0), foot_R=(-.190, .260, .020, 34), hand_R=(-.120, -.560, 1.200),
             hand_L=(.420, .020, 1.100), elbows=WIDE)),
    (16, pose(pelvis=(.030, .0, -.250), pelvis_pitch=6, chest_pitch=30, chest_yaw=-20, head_yaw=-52, head_pitch=18, foot_L=(.210, -.140, 0, 0), foot_R=(-.210, .160, 0, 14), hand_R=(-.380, -.360, .860),
              hand_L=(.330, -.260, .980), elbows=OUT)),
    (30, over(GATHERS, chest_yaw=-26, head_yaw=-40)),
    (48, over(GATHERS, chest_yaw=-10, head_yaw=-14)),
])
# Two men each thought the other had it.
clip("FumbleExchangeMiss", 44, {"Out": 1, "Empty": 8, "Look": 16}, [
    (0, over(RUN_R, chest_pitch=22, hand_L=(.120, -.330, 1.200), hand_R=(-.100, -.330, .980), elbows=OUT)),
    (7, over(RUN_L, chest_pitch=28, head_pitch=20, hand_L=(.090, -.260, 1.080), hand_R=(-.080, -.250, 1.020), elbows=OUT, palms=HUG)),
    (15, over(RUN_R, pelvis=(.0, .030, -.230), chest_pitch=30, head_pitch=38, head_yaw=-10, hand_L=(.280, -.380, .900), hand_R=(-.280, -.390, .880), elbows=OUT, palms=SCOOP)),
    (28, over(GATHERS, head_yaw=-18)), (44, GATHERS),
])
# Straight through his hands.
clip("FumbleDrop", 42, {"Out": 1, "Down": 10}, [
    (0, pose(pelvis=(.0, .0, -.160), chest_pitch=18, hand_L=(.100, -.420, 1.180), hand_R=(-.100, -.420, 1.160), palms=SCOOP)),
    (6, pose(pelvis=(.0, .010, -.200), chest_pitch=24, head_pitch=24, hand_L=(.190, -.440, 1.030), hand_R=(-.200, -.430, 1.000), elbows=OUT, palms=SCOOP)),
    (14, over(GATHERS, pelvis=(.0, .010, -.260), chest_pitch=38, head_pitch=34, hand_L=(.240, -.460, .780), hand_R=(-.230, -.480, .700))),
    (42, GATHERS),
], left=False)
clip("FumbleStumbleRelease", 54, {"Out": 1, "HandDown": 18, "Gather": 36}, [
    (0, over(HELD, pelvis=(.020, -.080, -.280), pelvis_pitch=18, chest_pitch=42)),
    (9, pose(pelvis=(.040, -.130, -.400), pelvis_pitch=30, chest_pitch=60, chest_bank=10, head_pitch=6, foot_L=(.230, -.280, .040, 0), foot_R=(-.200, .340, .030, 54), hand_L=(.420, -.560, .520),
             hand_R=(-.360, -.300, .880), elbows=WIDE)),
    (18, pose(pelvis=(.060, -.160, -.520), pelvis_pitch=38, chest_pitch=70, chest_bank=14, head_pitch=16, foot_L=(.230, .080, 0, 28), foot_R=(-.210, .400, .010, 66), hand_L=(.440, -.660, .140),
              hand_R=(-.340, -.420, .640), elbows=OUT, palms=FLAT_PALMS)),
    (34, over(GATHERS, pelvis=(.020, -.080, -.400), chest_bank=6, hand_L=(.360, -.520, .440))),
    (54, over(GATHERS, head_yaw=-16)),
])
# It takes him a moment: hands to his chest, then his head goes round.
clip("FumbleRealization", 54, {"Out": 1, "Pat": 10, "Look": 22}, [
    (0, over(RUN_R, chest_pitch=16)),
    (10, over(RUN_L, chest_pitch=20, head_pitch=30, hand_L=(.080, -.250, 1.130), hand_R=(-.100, -.240, 1.100), elbows=IN, palms=HUG)),
    (22, over(RUN_R, pelvis=(.0, .030, -.190), chest_pitch=14, chest_yaw=-24, head_yaw=-46, head_pitch=14, hand_L=(.300, -.300, 1.050), hand_R=(-.400, -.200, 1.000), elbows=WIDE)),
    (36, over(RUN_L, pelvis=(.0, .020, -.250), pelvis_yaw=-12, chest_pitch=28, chest_yaw=-30, head_yaw=-34, head_pitch=22, hand_L=(.240, -.400, .860), hand_R=(-.340, -.280, .860), elbows=OUT)),
    (54, over(GATHERS, chest_yaw=-12, head_yaw=-16)),
])

# --- Down on it -----------------------------------------------------------------------------------------------------

H = 15
clip("RecoverFallForward", 54, {"Sink": 6, "Hands": H, "Knees": 13, "Tucked": 27, "Settle": 46}, [
    (0, over(RUN_R, pelvis=(.0, .0, -.200), chest_pitch=26, head_pitch=16)),
    (6, over(GATHERS, pelvis=(.0, -.010, -.420), pelvis_pitch=30, chest_pitch=58, head_pitch=26, hand_L=(.190, -.560, .500), hand_R=(-.180, -.560, .480))),
    (H, pose(pelvis=(.0, .100, -.640), pelvis_pitch=50, chest_pitch=80, head_pitch=48, foot_L=(.170, .400, .020, 92), foot_R=(-.180, .470, .020, 104), hand_L=(.130, -.490, .150), hand_R=(-.130, -.480, .140),
             elbows=OUT, palms=((-.75, -.10, -.60), (.75, -.10, -.60)), knee_pole=(0, -.70, -.65))),
    (22, over(CURLED, pelvis=(.0, .090, -.740), chest_bank=0, hand_L=(.105, -.460, .150), hand_R=(-.105, -.440, .140), elbows=OUT)),
    (32, CURLED), (54, over(CURLED, chest_pitch=90, head_yaw=26)),
], left=False)
# Shoulder first: he is already turning his back on somebody.
sided("RecoverFallRight", 54, {"Sink": 6, "Hands": H, "Tucked": 27, "Settle": 46}, [
    (0, over(RUN_R, pelvis=(.0, .0, -.200), chest_pitch=26, head_pitch=16)),
    (6, over(GATHERS, pelvis=(-.040, -.010, -.420), pelvis_pitch=26, chest_pitch=54, chest_bank=-14, chest_yaw=14, head_pitch=22, hand_L=(.110, -.580, .500), hand_R=(-.220, -.540, .440))),
    (H, pose(pelvis=(-.120, .090, -.650), pelvis_pitch=36, pelvis_bank=-32, chest_pitch=62, chest_bank=-38, chest_yaw=16, head_pitch=36, head_bank=-16, foot_L=(.150, .280, .060, 78), foot_R=(-.120, .260, .010, 78),
             hand_L=(.080, -.500, .180), hand_R=(-.140, -.480, .130), elbows=OUT, palms=HUG, knee_pole=(-.20, -.80, -.30))),
    (26, pose(pelvis=(-.140, .080, -.730), pelvis_pitch=24, pelvis_bank=-58, chest_pitch=42, chest_bank=-58, head_pitch=28, head_bank=-32, foot_L=(.100, .100, .070, 70), foot_R=(-.050, -.100, .010, 62),
              hand_L=(-.150, -.480, .260), hand_R=(-.290, -.440, .170), elbows=IN, palms=HUG, knee_pole=(-.15, -.40, .80))),
    (54, pose(pelvis=(-.140, .080, -.740), pelvis_pitch=26, pelvis_bank=-62, chest_pitch=46, chest_bank=-62, head_pitch=36, head_bank=-34, foot_L=(.110, .040, .060, 70), foot_R=(-.040, -.140, .010, 62),
              hand_L=(-.160, -.460, .260), hand_R=(-.300, -.430, .170), elbows=IN, palms=HUG, knee_pole=(-.15, -.35, .85))),
])
K = 11
ON_A_KNEE = pose(pelvis=(.0, .120, -.560), pelvis_pitch=30, chest_pitch=62, head_pitch=30, foot_L=(.180, .460, .010, 82), foot_R=(-.190, -.100, 0, 4), hand_L=(.090, -.330, .420), hand_R=(-.100, -.320, .390),
                 elbows=IN, palms=HUG, knee_pole=((0, -1, -.2), (-.25, -.9, .35)))
clip("RecoverKneel", 48, {"Hands": K, "Tucked": 21, "Settle": 40}, [
    (0, over(GATHERS, pelvis=(.0, .010, -.260), chest_pitch=36)),
    (K, over(ON_A_KNEE, pelvis=(.0, .110, -.560), chest_pitch=74, head_pitch=40, hand_L=(.120, -.390, .150), hand_R=(-.120, -.380, .140), elbows=OUT, palms=((-.75, -.10, -.60), (.75, -.10, -.60)))),
    (22, ON_A_KNEE),
    (34, over(ON_A_KNEE, pelvis=(.0, .140, -.600), chest_pitch=70, head_pitch=40, hand_L=(.080, -.300, .400), hand_R=(-.090, -.290, .370))),
    (48, over(ON_A_KNEE, pelvis=(.0, .140, -.600), chest_pitch=72, head_pitch=42, hand_L=(.080, -.300, .400), hand_R=(-.090, -.290, .370))),
])
# His legs go before he has decided anything.
clip("RecoverCollapse", 52, {"Buckle": 6, "Hands": H, "Tucked": 28, "Settle": 44}, [
    (0, over(GATHERS, pelvis=(.030, -.030, -.300), chest_bank=8, hand_L=(.420, -.360, .820), elbows=WIDE)),
    (7, pose(pelvis=(.070, .020, -.560), pelvis_pitch=26, pelvis_bank=12, chest_pitch=56, chest_bank=18, head_pitch=20, foot_L=(.230, .120, 0, 40), foot_R=(-.200, .380, .010, 78), hand_L=(.460, -.460, .240),
             hand_R=(-.160, -.520, .420), elbows=OUT, knee_pole=(0, -.90, -.10))),
    (H, over(ROUND_IT, pelvis=(.110, .080, -.700), pelvis_bank=36, chest_bank=36, chest_pitch=62, hand_L=(.150, -.500, .140), hand_R=(-.080, -.460, .170), elbows=OUT)),
    (30, ROUND_IT), (52, over(ROUND_IT, chest_pitch=46, head_pitch=36)),
])
LAID_OUT = pose(pelvis=(.0, -.260, -.700), pelvis_pitch=68, chest_pitch=82, head_pitch=48, foot_L=(.160, .470, .160, 136), foot_R=(-.160, .480, .190, 132), hand_L=(.130, -1.000, .170), hand_R=(-.130, -1.000, .160),
                elbows=PRONE_ELBOWS, palms=((-.75, -.10, -.60), (.75, -.10, -.60)), knee_pole=(0, -.40, -.92))
clip("RecoverDiveForward", 56, {"Push": 4, "Hands": H, "Drag": 24, "Tucked": 34, "Settle": 48}, [
    (0, over(RUN_R, pelvis=(.0, -.040, -.240), pelvis_pitch=16, chest_pitch=36, head_pitch=4)),
    (6, pose(pelvis=(.0, -.140, -.340), pelvis_pitch=42, chest_pitch=56, head_pitch=20, foot_L=(.180, .340, .040, 64), foot_R=(-.180, .160, .260, 50), hand_L=(.200, -.760, .700), hand_R=(-.200, -.780, .680),
             elbows=FALLING, knee_pole=((0, -.9, -.35), (0, -1, 0)))),
    (H, LAID_OUT),
    # It comes to him before he goes to it.
    (25, over(ground_pose(), pelvis=(.0, -.300, -.800), chest_pitch=87, head_pitch=56, head_yaw=10, foot_L=(.160, .540, .060, 158), foot_R=(-.170, .550, .040, 160), hand_L=(.100, -.860, .160), hand_R=(-.100, -.840, .150),
              palms=HUG)),
    (38, over(ground_pose(), pelvis=(.0, -.230, -.810), chest_pitch=88, chest_bank=6, head_pitch=64, foot_L=(.190, .520, .010, 150), foot_R=(-.200, .420, .010, 132), hand_L=(.090, -.720, .160), hand_R=(-.090, -.690, .150),
              elbows=IN, palms=HUG)),
    (56, over(ground_pose(), pelvis=(.0, -.210, -.800), chest_pitch=89, chest_bank=8, head_pitch=68, foot_L=(.190, .500, .010, 148), foot_R=(-.200, .360, .010, 124), hand_L=(.090, -.690, .160), hand_R=(-.090, -.660, .150),
              elbows=IN, palms=HUG)),
], left=False)
# Across his own line: off the wrong foot, along the ribs.
clip("RecoverDiveLateral", 56, {"Push": 4, "Hands": H, "Tucked": 34, "Settle": 48}, [
    (0, over(RUN_L, pelvis=(.0, -.020, -.250), pelvis_pitch=12, chest_pitch=32, chest_bank=8, head_pitch=6)),
    (6, pose(pelvis=(.060, -.100, -.400), pelvis_pitch=32, pelvis_bank=20, chest_pitch=46, chest_bank=30, head_pitch=10, head_bank=-8, foot_L=(.220, .160, .010, 44), foot_R=(-.120, .260, .240, 60), hand_L=(.240, -.780, .580),
             hand_R=(-.080, -.780, .720), elbows=FALLING)),
    (H, pose(pelvis=(.110, -.200, -.720), pelvis_pitch=50, pelvis_bank=36, chest_pitch=66, chest_bank=42, head_pitch=34, head_bank=10, foot_L=(.150, .420, .060, 104), foot_R=(-.080, .440, .240, 100),
             hand_L=(.150, -1.000, .140), hand_R=(-.110, -.980, .220), elbows=PRONE_ELBOWS, palms=HUG, knee_pole=(.10, -.60, -.60))),
    (28, _side_left(pelvis=(.160, -.120, -.740), pelvis_bank=60, pelvis_pitch=30, chest_pitch=46, chest_bank=62, head_pitch=26, head_bank=36, hand_L=(.300, -.800, .160), hand_R=(.130, -.780, .270), elbows=IN, palms=HUG)),
    (56, _side_left(pelvis=(.160, -.080, -.740), pelvis_bank=64, pelvis_pitch=26, chest_pitch=46, chest_bank=66, head_pitch=34, head_bank=40, foot_L=(.060, -.240, .010, 62), foot_R=(-.100, -.020, .060, 70),
                    hand_L=(.320, -.640, .170), hand_R=(.170, -.660, .270), elbows=IN, palms=HUG)),
])
S = 16
clip("RecoverSlide", 56, {"Drop": 6, "Hands": S, "Tucked": 28, "Settle": 46}, [
    (0, over(RUN_R, pelvis=(.0, .020, -.220), chest_pitch=14, head_pitch=14)),
    (7, pose(pelvis=(.080, .100, -.560), pelvis_pitch=-14, pelvis_bank=22, chest_pitch=22, chest_bank=14, head_pitch=22, foot_L=(.080, -.080, .010, 50), foot_R=(-.180, -.520, .040, -14), hand_L=(.460, -.120, .420),
             hand_R=(-.180, -.440, .600), elbows=OUT, knee_pole=((.50, -.80, .20), (0, -.60, .80)))),
    (S, pose(pelvis=(.120, .120, -.800), pelvis_pitch=-10, pelvis_bank=28, chest_pitch=52, chest_bank=16, head_pitch=34, foot_L=(.050, -.040, .010, 60), foot_R=(-.220, -.660, .020, -20), hand_L=(.120, -.560, .160),
             hand_R=(-.110, -.550, .180), elbows=OUT, palms=SCOOP, knee_pole=((.60, -.70, .20), (0, -.45, .90)))),
    (28, pose(pelvis=(.140, .120, -.810), pelvis_pitch=-8, pelvis_bank=36, chest_pitch=46, chest_bank=28, head_pitch=34, foot_L=(.050, -.060, .010, 60), foot_R=(-.200, -.480, .010, -6), hand_L=(.150, -.260, .430),
              hand_R=(-.020, -.300, .420), elbows=IN, palms=HUG, knee_pole=((.60, -.70, .20), (0, -.45, .90)))),
    (56, over(ROUND_IT, pelvis=(.160, .100, -.760), pelvis_bank=56, chest_bank=50, hand_L=(.300, -.330, .250), hand_R=(.140, -.380, .340))),
])
R = 11
clip("RecoverReach", 46, {"Hands": R, "Drag": 18, "Tucked": 28, "Up": 38}, [
    (0, over(GATHERS, pelvis=(.0, -.030, -.340))),
    (R, pose(pelvis=(.040, -.060, -.500), pelvis_pitch=36, chest_pitch=72, chest_yaw=22, chest_bank=-6, head_pitch=34, foot_L=(.210, -.240, 0, 0), foot_R=(-.190, .420, .010, 72), hand_L=(.330, -.480, .220),
             hand_R=(-.060, -.780, .150), elbows=OUT, palms=((-.18, -.06, -.98), (.40, -.40, -.80)), knee_pole=((.20, -.90, .20), (0, -.95, -.20)))),
    (19, pose(pelvis=(.020, -.020, -.470), pelvis_pitch=30, chest_pitch=62, chest_yaw=8, head_pitch=34, foot_L=(.200, -.220, 0, 0), foot_R=(-.190, .380, .010, 68), hand_L=(.120, -.480, .380), hand_R=(-.100, -.500, .340),
              elbows=OUT, palms=SCOOP, knee_pole=((.10, -.90, .20), (0, -.95, -.20)))),
    (30, over(GATHERS, pelvis=(.0, -.040, -.340), chest_pitch=44, head_pitch=4, hand_L=(.070, -.350, .820), hand_R=(-.130, -.340, .820), elbows=IN, palms=HUG)),
    (46, over(RUN_L, chest_pitch=26, right_tuck=1.0, hand_R=(-.170, -.300, 1.120))),
])

# --- Up with it and gone --------------------------------------------------------------------------------------------

C = 13
SCOOPED = {"Low": 7, "Hands": C, "Up": C + 12, "Tucked": C + 22}


def scooped(name, low, hands, turn=0, frames=52, sweep=0, left=True, down=-.540, mirror=None, height=.150):
    """Hips down in the last stride, a hand or two behind it and through it, and up into the run."""
    (lx, ly), (rx, ry) = hands
    keys = [
        (0, over(RUN_R, chest_pitch=22, head_pitch=16)),
        (6, over(RUN_L, pelvis=(.0, .0, down * .62), pelvis_pitch=22, chest_pitch=48, chest_yaw=turn, head_pitch=26, hand_L=(lx + .08, ly - .02, .560), hand_R=(rx - .06, ry - .02, .520), elbows=OUT, palms=SCOOP)),
        (C - 1, over(RUN_R, pelvis=(.0, .0, down), pelvis_pitch=low * .48, chest_pitch=low, chest_yaw=turn, head_pitch=42, hand_L=(lx, ly, height + .035), hand_R=(rx, ry, height), elbows=OUT, palms=SCOOP)),
        (C + 3, over(RUN_R, pelvis=(.0, -.010, down + .020), pelvis_pitch=low * .48, chest_pitch=low - 3, chest_yaw=turn, head_pitch=40, hand_L=(lx * .9, ly + .03, height + .110), hand_R=(rx * .9, ry + .04, height + .070),
                     elbows=OUT, palms=SCOOP)),
        (C + 12, over(RUN_L, pelvis=(.0, -.040, -.320), pelvis_pitch=26, chest_pitch=50, chest_yaw=turn * .3 + sweep, head_pitch=8, head_yaw=sweep * 1.5, hand_L=(.080, -.430, .780), hand_R=(-.130, -.410, .740), elbows=IN,
                      palms=((-.50, .30, .80), (.45, -.10, .88)))),
        (C + 23, over(RUN_R, pelvis=(.0, -.050, -.200), pelvis_pitch=14, chest_pitch=32, chest_yaw=9 + sweep, head_pitch=-6, head_yaw=sweep, right_tuck=1.0, hand_R=(-.170, -.300, 1.120), hand_L=(.080, -.310, 1.100))),
        (frames, over(RUN_L, chest_pitch=20, right_tuck=1.0, hand_R=(-.170, -.300, 1.120)))]
    clip(name, frames, SCOOPED, keys, left=left, left_name=mirror)


scooped("RecoverScoopRight", 78, ((.260, -.300), (-.090, -.420)), turn=16, mirror="RecoverScoopLeft")
scooped("RecoverScoopTwoHand", 74, ((.090, -.400), (-.095, -.390)), left=False)
scooped("RecoverScoopMoving", 66, ((.220, -.360), (-.080, -.500)), turn=20, down=-.480)
# It hops into him.
scooped("RecoverScoopBounce", 44, ((.110, -.440), (-.120, -.420)), down=-.330, left=False, height=.560)
# Straight up into a turn to his right.
scooped("RecoverScoopTurn", 76, ((.100, -.390), (-.100, -.400)), turn=8, sweep=-26)
clip("RecoverScoopAccelerate", 40, {"Punch": 7, "Drive": 18}, [
    (0, over(RUN_R, pelvis=(.0, -.050, -.230), pelvis_pitch=16, chest_pitch=40, right_tuck=1.0, hand_R=(-.170, -.300, 1.120))),
    (8, over(run("L", 1.2, pelvis=(.0, -.080, -.220), pelvis_pitch=15, chest_pitch=38, chest_yaw=-14, head_pitch=-12, head_yaw=12), right_tuck=1.0, hand_R=(-.170, -.300, 1.120))),
    (18, over(run("R", 1.2, pelvis=(.0, -.070, -.190), pelvis_pitch=13, chest_pitch=33, chest_yaw=13, head_pitch=-10, head_yaw=-20), right_tuck=1.0, hand_R=(-.170, -.300, 1.120))),
    (28, over(run("L", pelvis=(.0, -.050, -.160), pelvis_pitch=9, chest_pitch=25, chest_yaw=-11, head_pitch=-4, head_yaw=8), right_tuck=1.0, hand_R=(-.170, -.300, 1.120))),
    (40, over(RUN_R, right_tuck=1.0, hand_R=(-.170, -.300, 1.120))),
])

# --- Not getting it -------------------------------------------------------------------------------------------------

sided("RecoverReachMissRight", 44, {"Miss": 1, "Look": 12, "Up": 34}, [
    (0, pose(pelvis=(.040, -.060, -.500), pelvis_pitch=36, chest_pitch=72, chest_yaw=22, chest_bank=-6, head_pitch=34, foot_L=(.210, -.240, 0, 0), foot_R=(-.190, .420, .010, 72), hand_L=(.330, -.480, .220),
             hand_R=(-.060, -.780, .150), elbows=OUT, palms=((-.18, -.06, -.98), (.40, -.40, -.80)), knee_pole=((.20, -.90, .20), (0, -.95, -.20)))),
    (9, pose(pelvis=(.030, -.100, -.520), pelvis_pitch=40, chest_pitch=76, chest_yaw=26, head_pitch=20, head_yaw=-12, foot_L=(.210, -.240, 0, 0), foot_R=(-.190, .440, .010, 76), hand_L=(.340, -.520, .160),
             hand_R=(-.180, -.820, .190), elbows=OUT, palms=FLAT_PALMS, knee_pole=((.20, -.90, .20), (0, -.95, -.20)))),
    (20, over(GATHERS, pelvis=(.020, -.060, -.430), chest_pitch=52, head_pitch=0, head_yaw=-20, hand_L=(.300, -.480, .420), hand_R=(-.330, -.480, .560))),
    (44, over(RUN_L, pelvis=(.0, -.030, -.230), chest_pitch=30, head_yaw=-14)),
])
clip("RecoverDiveMiss", 58, {"Miss": 1, "Slap": 7, "Look": 18, "Push": 34}, [
    (0, LAID_OUT),
    (7, over(ground_pose(), pelvis=(.0, -.330, -.790), head_pitch=46, hand_L=(.080, -1.060, .150), hand_R=(-.080, -1.060, .145), foot_L=(.160, .540, .070, 160), foot_R=(-.170, .550, .050, 162))),
    # Hands on nothing; the head comes up to find out why.
    (18, over(ground_pose(), chest_pitch=80, head_pitch=22, head_yaw=-26, hand_L=(.300, -1.000, .180), hand_R=(-.280, -1.020, .180))),
    (34, over(ground_pose(), pelvis=(.0, -.300, -.760), pelvis_pitch=68, chest_pitch=68, head_pitch=6, head_yaw=-30, hand_L=(.300, -.760, .170), hand_R=(-.290, -.760, .170), foot_L=(.190, .480, .010, 140),
              foot_R=(-.190, .380, .020, 118))),
    (58, _half_kneel(pelvis=(.0, -.200, -.520), chest_pitch=48, head_yaw=-24)),
])
clip("RecoverScoopMiss", 42, {"Miss": 1, "Through": 8, "Look": 16}, [
    (0, over(RUN_R, pelvis=(.0, .0, -.520), pelvis_pitch=36, chest_pitch=74, chest_yaw=16, head_pitch=42, hand_L=(.260, -.300, .240), hand_R=(-.090, -.420, .160), elbows=OUT, palms=SCOOP)),
    (8, over(RUN_L, pelvis=(.0, -.050, -.420), pelvis_pitch=30, chest_pitch=62, chest_yaw=26, head_pitch=26, hand_L=(.360, -.260, .560), hand_R=(-.020, -.640, .520), elbows=OUT, palms=SCOOP)),
    (17, over(RUN_R, pelvis=(.0, -.040, -.310), pelvis_pitch=20, chest_pitch=42, chest_yaw=-24, head_pitch=22, head_yaw=-50, hand_L=(.300, -.380, .820), hand_R=(-.420, -.180, .760), elbows=WIDE)),
    (42, over(RUN_L, chest_yaw=-20, head_yaw=-30)),
])
# In his hands, out of them, in them, and away.
clip("RecoverBobble", 50, {"Miss": 1, "Again": 9, "Gone": 18, "Look": 28}, [
    (0, over(CURLED, pelvis=(.0, .100, -.680), pelvis_pitch=52, chest_pitch=80, head_pitch=48, hand_L=(.120, -.470, .160), hand_R=(-.120, -.460, .150), elbows=OUT)),
    (6, over(CURLED, pelvis=(.0, .060, -.680), pelvis_pitch=54, chest_pitch=78, head_pitch=40, hand_L=(.200, -.600, .300), hand_R=(-.090, -.560, .190), elbows=OUT, palms=SCOOP)),
    (12, over(CURLED, pelvis=(.0, .020, -.700), pelvis_pitch=58, chest_pitch=80, chest_yaw=-8, head_pitch=36, hand_L=(.060, -.740, .240), hand_R=(-.220, -.700, .320), elbows=OUT, palms=SCOOP)),
    (20, over(ground_pose(), pelvis=(.0, -.120, -.760), pelvis_pitch=66, chest_pitch=80, chest_yaw=-14, head_pitch=32, head_yaw=-14, foot_L=(.170, .520, .020, 150), foot_R=(-.190, .500, .020, 146), hand_L=(.180, -.920, .170),
              hand_R=(-.220, -.980, .180))),
    (34, over(ground_pose(), pelvis=(.0, -.180, -.740), pelvis_pitch=62, chest_pitch=66, head_pitch=6, head_yaw=-26, hand_L=(.300, -.700, .170), hand_R=(-.300, -.700, .170), foot_L=(.190, .460, .010, 130), foot_R=(-.190, .380, .020, 116))),
    (50, _half_kneel(pelvis=(.0, -.180, -.520), chest_pitch=46, head_yaw=-24)),
])
# He is down where it was; it is over his shoulder.
clip("RecoverBounceAway", 50, {"Miss": 1, "Swat": 8, "Look": 20}, [
    (0, over(CURLED, pelvis=(.0, .100, -.660), pelvis_pitch=50, chest_pitch=76, head_pitch=40, hand_L=(.150, -.500, .220), hand_R=(-.150, -.490, .210), elbows=OUT)),
    (8, over(CURLED, pelvis=(.030, .060, -.670), pelvis_pitch=46, chest_pitch=62, chest_yaw=-18, chest_bank=-8, head_pitch=4, head_yaw=-30, hand_L=(.280, -.560, .260), hand_R=(-.420, -.520, .820), elbows=OUT)),
    (20, over(CURLED, pelvis=(.040, .040, -.700), pelvis_pitch=48, chest_pitch=58, chest_yaw=-34, head_pitch=0, head_yaw=-52, hand_L=(.300, -.560, .160), hand_R=(-.460, -.240, .480), elbows=OUT, palms=FLAT_PALMS)),
    (50, _half_kneel(pelvis=(.0, -.140, -.510), chest_pitch=42, chest_yaw=-20, head_yaw=-40)),
])
# A body arrives before the ball does: he is knocked along his own shoulder.
clip("RecoverCollisionMiss", 56, {"Miss": 1, "Knocked": 8, "Settle": 26}, [
    (0, over(CURLED, pelvis=(.0, .080, -.660), pelvis_pitch=50, chest_pitch=76, head_pitch=44, hand_L=(.140, -.520, .180), hand_R=(-.140, -.500, .180), elbows=OUT)),
    (8, pose(pelvis=(.160, .040, -.680), pelvis_pitch=30, pelvis_bank=40, chest_pitch=48, chest_bank=52, chest_yaw=-10, head_bank=20, head_pitch=10, foot_L=(.200, .200, .040, 70), foot_R=(-.060, .240, .260, 70), hand_L=(.660, -.360, .200),
             hand_R=(.040, -.620, .520), elbows=WIDE, knee_pole=(.10, -.80, .20))),
    (24, _side_left(pelvis=(.260, .0, -.720), hand_L=(.720, -.340, .140), hand_R=(.240, -.520, .360))),
    (56, _side_left(pelvis=(.240, .0, -.720), pelvis_bank=66, chest_bank=48, head_bank=14, hand_L=(.620, -.260, .150), hand_R=(.260, -.460, .260))),
])
clip("RecoverOverrun", 44, {"Miss": 1, "Past": 8, "Turn": 20}, [
    (0, over(RUN_R, pelvis=(.0, .0, -.380), pelvis_pitch=26, chest_pitch=56, head_pitch=40, hand_L=(.200, -.340, .440), hand_R=(-.190, -.340, .420), elbows=OUT, palms=SCOOP)),
    (8, over(RUN_L, pelvis=(.0, .040, -.340), pelvis_pitch=8, chest_pitch=34, head_pitch=50, chest_yaw=-10, hand_L=(.320, -.180, .600), hand_R=(-.330, -.080, .560), elbows=WIDE)),
    (20, over(RUN_R, pelvis=(.0, .060, -.320), pelvis_yaw=-22, chest_pitch=30, chest_yaw=-46, chest_bank=6, head_pitch=26, head_yaw=-58, hand_L=(.260, -.380, .900), hand_R=(-.460, .060, .800), elbows=WIDE)),
    (44, over(RUN_L, pelvis_yaw=-10, chest_yaw=-28, head_yaw=-34)),
])
# From where he fell, at the same ball again.
clip("RecoverSecondAttempt", 48, {"Hands": R, "Drag": 20, "Tucked": 32}, [
    (0, over(ground_pose(), pelvis=(.0, -.140, -.740), pelvis_pitch=62, chest_pitch=66, head_pitch=20, hand_L=(.300, -.600, .170), hand_R=(-.300, -.600, .170), foot_L=(.190, .460, .010, 130), foot_R=(-.200, .260, .010, 94))),
    (R, over(ground_pose(), pelvis=(.020, -.130, -.750), pelvis_pitch=66, chest_pitch=80, chest_yaw=18, head_pitch=40, hand_L=(.330, -.560, .170), hand_R=(-.050, -.760, .150), foot_L=(.170, .500, .020, 150), foot_R=(-.190, .560, .030, 158))),
    (21, over(CURLED, pelvis=(.0, .0, -.770), hand_L=(.110, -.560, .160), hand_R=(-.100, -.540, .150))),
    (48, over(CURLED, pelvis=(.0, .040, -.770), hand_L=(.085, -.490, .165), hand_R=(-.090, -.460, .150))),
])

# --- More than one man on it ----------------------------------------------------------------------------------------

# The man who was there first has it at .45; anybody else reaches it from 1.10.
AT = 1.10
DIGS = pose(pelvis=(.0, -.200, -.790), pelvis_pitch=72, chest_pitch=84, head_pitch=50, head_yaw=-24, foot_L=(.200, .560, .010, 150), foot_R=(-.230, .420, .010, 128), hand_L=(.120, -1.050, .190), hand_R=(-.120, -1.060, .170),
            elbows=PRONE_ELBOWS, palms=((-.70, -.10, -.60), (.70, -.10, -.60)), knee_pole=(0, -.50, -.85))


def wrestle(base, frames, **amount):
    """Small, hard and never the same twice: the elbows shut, the back heaves, a knee digs."""
    return churn(base, frames, **{"hips": .016, "twist": 5, "nod": 4, "dip": .010, "hands": .022, "beats": 3, **amount})


FOUGHT = over(CURLED, chest_bank=10, chest_yaw=8)
duet("TwoPlayerRecoveryOpposedFirst", "TwoPlayerRecoveryOpposedSecond", 60, {"Grip": 1, "Pull": 20, "Turn": 40}, [
    (0, FOUGHT, over(DIGS, hand_L=On("Shoulder", -1)), .45 + AT, 0),
    # The one on top of it turns a shoulder; the other gets both hands in under it.
    (14, over(FOUGHT, chest_yaw=-12, chest_bank=-6, pelvis_yaw=6, foot_R=(-.190, .380, .010, 112)), over(DIGS, pelvis=(.0, -.170, -.780), chest_yaw=10, hand_L=(.100, -1.070, .160), head_yaw=-34), .45 + AT, 0),
    (28, over(FOUGHT, pelvis=(.0, .120, -.750), chest_yaw=16, chest_bank=16, head_yaw=30), over(DIGS, pelvis=(.0, -.240, -.790), chest_yaw=-14, hand_R=(-.090, -1.090, .150), hand_L=On("Shoulder", -1), foot_L=(.200, .460, .010, 134)),
     .45 + AT, 0),
    (44, over(FOUGHT, pelvis=(.010, .080, -.770), chest_yaw=-4, chest_bank=2, foot_L=(.170, .460, .010, 124)), over(DIGS, chest_yaw=8, head_yaw=-14, hand_L=(.130, -1.040, .180)), .45 + AT, 0),
    (60, FOUGHT, over(DIGS, hand_L=On("Shoulder", -1)), .45 + AT, 0),
])
clip("TwoPlayerRecoverySideFirst", 62, {"Grip": 1}, wrestle(over(CURLED, pelvis=(.030, .100, -.760), pelvis_bank=14, chest_bank=22, chest_yaw=-10, head_yaw=34), 62), loop=True)
clip("TwoPlayerRecoverySideSecond", 62, {"Grip": 1}, wrestle(over(DIGS, pelvis=(.050, -.220, -.770), pelvis_bank=12, chest_bank=14, chest_yaw=16, head_yaw=-38, hand_L=(.240, -.940, .360), hand_R=(-.080, -1.080, .160),
                                                                foot_R=(-.260, .240, .010, 100)), 62, twist=7), loop=True)
clip("TwoPlayerRecoveryReachFirst", 58, {"Grip": 1}, wrestle(over(ROUND_IT, head_bank=22), 58, twist=4, hands=.014), loop=True)
clip("TwoPlayerRecoveryReachSecond", 58, {"Grip": 1}, wrestle(over(DIGS, pelvis=(-.040, -.260, -.800), chest_yaw=26, chest_bank=-10, head_pitch=34, hand_L=(.380, -.720, .170), hand_R=(.030, -1.140, .200)), 58, twist=6, hands=.030),
     loop=True)
# In on top of it at speed: one is jolted, the other's arms go under him.
clip("RecoveryDiveContestFirst", 40, {"Jolt": 6, "Hold": 20}, [
    (0, CURLED), (6, over(CURLED, pelvis=(.040, .150, -.750), pelvis_yaw=10, chest_yaw=20, chest_bank=18, head_pitch=50, hand_L=(.110, -.410, .190))),
    (20, over(CURLED, pelvis=(.020, .100, -.770), chest_yaw=-8, chest_bank=2)), (40, FOUGHT)])
clip("RecoveryDiveContestSecond", 56, {"Push": 4, "Hands": H, "Settle": 36}, [
    (0, over(RUN_R, pelvis=(.0, -.040, -.240), pelvis_pitch=16, chest_pitch=36, head_pitch=4)),
    (6, pose(pelvis=(.0, -.160, -.330), pelvis_pitch=44, chest_pitch=58, head_pitch=20, foot_L=(.180, .340, .040, 64), foot_R=(-.180, .160, .260, 50), hand_L=(.240, -.780, .660), hand_R=(-.230, -.800, .640),
             elbows=FALLING, knee_pole=((0, -.9, -.35), (0, -1, 0)))),
    (H, over(LAID_OUT, pelvis=(.0, -.280, -.690), hand_L=(.180, -1.060, .230), hand_R=(-.130, -1.100, .170))),
    (28, over(DIGS, pelvis=(.0, -.270, -.780), chest_yaw=10)), (56, DIGS)])
clip("RecoverySecureUnderContact", 64, {"Grip": 1}, wrestle(over(CURLED, pelvis=(.020, .120, -.760), pelvis_pitch=60, chest_pitch=92, head_pitch=78, foot_L=(.180, .420, .010, 118), foot_R=(-.190, .320, .010, 104),
                                                                 hand_L=(.075, -.400, .165), hand_R=(-.080, -.380, .155)), 64, twist=3, hips=.012, hands=.008), loop=True)
clip("RecoveryThreePlayerPileFirst", 70, {"Grip": 1}, wrestle(over(CURLED, pelvis=(.0, .110, -.780), pelvis_pitch=70, chest_pitch=92, head_pitch=80, head_yaw=8), 70, twist=3, hips=.010, hands=.010), loop=True)
clip("RecoveryThreePlayerPileSecond", 70, {"Grip": 1}, wrestle(over(DIGS, pelvis=(.030, -.240, -.760), chest_pitch=80, chest_bank=8, chest_yaw=12, hand_L=(.180, -1.010, .320), hand_R=(-.090, -1.080, .180)), 70, twist=5), loop=True)
clip("RecoveryThreePlayerPileThird", 70, {"Grip": 1}, wrestle(pose(pelvis=(.0, -.080, -.560), pelvis_pitch=48, chest_pitch=74, chest_yaw=-14, head_pitch=34, foot_L=(.200, .480, .010, 88), foot_R=(-.260, .160, .0, 40),
                                                                   hand_L=(.200, -.860, .400), hand_R=(-.140, -.980, .300), elbows=OUT, palms=FLAT_PALMS, knee_pole=((0, -1, -.2), (-.30, -.9, .20))), 70, twist=6, hips=.022), loop=True)
clip("RecoveryPileArrival", 50, {"Slow": 6, "Hands": H, "Settle": 34}, [
    (0, over(RUN_L, chest_pitch=24, head_pitch=14)),
    (7, over(GATHERS, pelvis=(.0, .030, -.300), pelvis_pitch=16, chest_pitch=44)),
    (H, pose(pelvis=(.0, -.060, -.420), pelvis_pitch=38, chest_pitch=66, head_pitch=30, foot_L=(.230, -.260, 0, 0), foot_R=(-.240, .260, 0, 34), hand_L=(.200, -.840, .460), hand_R=(-.170, -.900, .420), elbows=OUT, palms=FLAT_PALMS)),
    (30, pose(pelvis=(.0, -.080, -.550), pelvis_pitch=46, chest_pitch=72, chest_yaw=-10, head_pitch=34, foot_L=(.200, .420, .010, 84), foot_R=(-.260, .160, 0, 40), hand_L=(.200, -.860, .400), hand_R=(-.140, -.980, .310), elbows=OUT,
              palms=FLAT_PALMS, knee_pole=((0, -1, -.2), (-.30, -.9, .20)))),
    (50, pose(pelvis=(.0, -.080, -.560), pelvis_pitch=48, chest_pitch=74, chest_yaw=-14, head_pitch=34, foot_L=(.200, .480, .010, 88), foot_R=(-.260, .160, 0, 40), hand_L=(.200, -.860, .400), hand_R=(-.140, -.980, .300), elbows=OUT,
              palms=FLAT_PALMS, knee_pole=((0, -1, -.2), (-.30, -.9, .20)))),
])
# Blown dead: everybody stops pulling.
clip("RecoveryPileSettle", 60, {"Ease": 8, "Still": 30}, [
    (0, DIGS), (10, over(DIGS, pelvis=(.0, -.170, -.800), chest_pitch=86, head_pitch=56, head_yaw=-10, hand_L=(.200, -.980, .200), hand_R=(-.160, -1.000, .190))),
    (34, over(DIGS, pelvis=(.0, -.160, -.800), chest_pitch=84, head_pitch=40, head_yaw=20, hand_L=(.300, -.840, .180), hand_R=(-.270, -.860, .180))),
    (60, over(DIGS, pelvis=(.0, -.160, -.790), chest_pitch=82, head_pitch=34, head_yaw=26, hand_L=(.310, -.800, .170), hand_R=(-.290, -.800, .170)))])
clip("RecoveryPileSeparation", 62, {"Push": 12, "Off": 28, "Knee": 48}, [
    (0, over(DIGS, hand_L=(.300, -.840, .180), hand_R=(-.270, -.860, .180))),
    (14, over(DIGS, pelvis=(.060, -.120, -.720), pelvis_pitch=60, pelvis_bank=12, chest_pitch=62, chest_bank=12, head_pitch=16, hand_L=(.340, -.640, .170), hand_R=(-.180, -.680, .240), foot_R=(-.200, .260, .020, 90))),
    (30, pose(pelvis=(.140, .040, -.640), pelvis_pitch=28, pelvis_bank=26, chest_pitch=38, chest_bank=20, chest_yaw=10, head_pitch=4, foot_L=(.150, .260, .010, 76), foot_R=(-.180, -.060, .010, 14), hand_L=(.480, -.300, .180), hand_R=(-.120, -.440, .480),
              elbows=OUT, palms=FLAT_PALMS, knee_pole=((.20, -.90, 0), (0, -.80, .50)))),
    (48, _half_kneel(pelvis=(.040, -.080, -.480))), (62, _half_kneel(pelvis=(.020, -.100, -.470), chest_pitch=32, hand_L=(.200, -.400, .580), hand_R=(-.210, -.420, .600)))])
