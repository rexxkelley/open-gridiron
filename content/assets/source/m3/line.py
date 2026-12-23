"""Line play for the M3 library: held postures, hand fighting, pass rush moves, sheds and the blocker's answers.

Two layers of the client finish what is drawn here.  FootworkModifier steps the feet under a body the simulation is
moving, so feet are only posed for the start of a clip and as a fallback.  PlayerHands puts the palms on the man in
front, so hands are authored to about where he is and matter most when they are not on him.  What only a clip can give is
the shape of the back, which shoulder leads, how the hips load, and the order things happen in.

Naming: a rusher's base name goes to his right, past the blocker's left shoulder; a blocker's base name works to his own
right.  ``Left`` is the mirror image.  A move starts and ends in the posture it is used from, so moves chain.
"""

from math import cos, pi, sin

from poses import pose
from tackles import clip

DOWN = ((.44, .06, -.90), (-.44, .06, -.90))
OUT = ((.66, -.06, -.70), (-.66, -.06, -.70))
PUSH = ((-.22, -.95, .20), (.22, -.95, .20))
BASE = {"foot_L": (.240, -.060, 0, 2), "foot_R": (-.240, .110, 0, 12), "foot_yaw": (13, -13)}


def over(base, **changes):
    return dict(base, **changes)


def churn(base, frames, hips=.014, twist=4.0, nod=3.0, dip=.018, hands=.022, beats=2, count=8):
    """A man working in place: nothing repeats on the same beat, so a row of them never moves as one."""
    keys = []
    for i in range(count + 1):
        t = 2 * pi * i / count
        slow, fast, late = sin(t), sin(beats * t + .8), cos(t)
        x, y, z = base["pelvis"]
        left, right = base["hand_L"], base["hand_R"]
        keys.append((round(frames * i / count), over(
            base, pelvis=(x + hips * slow, y + .4 * hips * fast, z + dip * .5 * fast),
            pelvis_yaw=base["pelvis_yaw"] - .5 * twist * slow, pelvis_bank=base["pelvis_bank"] + .35 * twist * late,
            chest_yaw=base["chest_yaw"] + twist * slow, chest_pitch=base["chest_pitch"] + nod * fast,
            chest_bank=base["chest_bank"] + .5 * twist * late, head_yaw=base["head_yaw"] - .5 * twist * slow,
            head_pitch=base["head_pitch"] - .4 * nod * fast,
            hand_L=(left[0], left[1] - hands * fast, left[2] + hands * slow),
            hand_R=(right[0], right[1] + hands * fast, right[2] - hands * late))))
    keys[-1] = (frames, keys[0][1])
    return keys


# --- Postures -----------------------------------------------------------------------------------------------------

# Waiting for a rusher: sat back, chest up, hands cocked in front of the numbers.
SET = pose(pelvis=(.0, .085, -.265), pelvis_pitch=2, chest_pitch=13, head_pitch=-2,
           foot_L=(.300, -.080, 0, 0), foot_R=(-.300, .100, 0, 6), foot_yaw=(15, -15),
           hand_L=(.180, -.390, 1.180), hand_R=(-.190, -.350, 1.150), elbows=DOWN, palms=PUSH)
# On him in pass protection: arms long, weight still inside his feet.
PROTECT = pose(pelvis=(.0, .055, -.245), pelvis_pitch=7, chest_pitch=16, head_pitch=-2,
               foot_L=(.290, -.080, 0, 0), foot_R=(-.290, .130, 0, 8), foot_yaw=(15, -15),
               hand_L=(.140, -.570, 1.260), hand_R=(-.145, -.560, 1.240), elbows=DOWN, palms=PUSH)
# Taking a bull rush: hips under it, back arched, elbows inside.
ANCHOR = pose(pelvis=(.0, .030, -.360), pelvis_pitch=17, chest_pitch=20, head_pitch=-8,
              foot_L=(.320, .020, 0, 12), foot_R=(-.320, .240, 0, 24), foot_yaw=(18, -18),
              hand_L=(.150, -.470, 1.190), hand_R=(-.150, -.460, 1.170), elbows=DOWN, palms=PUSH)
# Run block after the strike: hips low and closing, pads under his.
FIT = pose(pelvis=(.0, -.030, -.250), pelvis_pitch=17, chest_pitch=30, head_pitch=-6, **BASE,
           hand_L=(.130, -.590, 1.180), hand_R=(-.130, -.600, 1.170), elbows=DOWN, palms=PUSH)
# Turning a man away from the ball: hips between him and the lane, near shoulder in him.
SEAL = over(FIT, pelvis=(-.030, .000, -.270), pelvis_yaw=10, chest_yaw=24, chest_bank=-5, head_yaw=-14,
            hand_L=(.060, -.600, 1.200), hand_R=(-.250, -.560, 1.150))
# The defender holding his ground: hands inside, eyes past the blocker.
FIGHT = pose(pelvis=(.0, -.030, -.205), pelvis_pitch=13, chest_pitch=23, head_pitch=-6, head_yaw=6, **BASE,
             hand_L=(.180, -.540, 1.270), hand_R=(-.165, -.560, 1.230), elbows=OUT, palms=PUSH)
# Bending the corner to his right: inside shoulder dipped under the hands, leaning into the turn.
EDGE = pose(pelvis=(.045, -.070, -.290), pelvis_pitch=18, pelvis_bank=9, pelvis_yaw=-8,
            chest_pitch=35, chest_bank=21, chest_yaw=-20, head_pitch=2, head_bank=-6, head_yaw=14,
            foot_L=(.130, -.160, 0, 0), foot_R=(-.250, .240, .02, 34), foot_yaw=(4, -10),
            hand_L=(.120, -.420, .990), hand_R=(-.330, -.330, 1.130), elbows=OUT)
# One arm locked in his chest, everything else out of his reach.
LONG_ARM = pose(pelvis=(-.010, -.040, -.235), pelvis_pitch=12, pelvis_yaw=14, chest_pitch=24, chest_yaw=34, chest_bank=-3,
                head_pitch=-4, head_yaw=-6, **BASE, hand_L=(.300, -.140, 1.090), hand_R=(-.050, -.780, 1.260),
                elbows=((.60, .30, -.70), (-.60, .10, -.75)), palms=((-.60, -.60, -.30), (.05, -.98, .15)))
# Two on one: hip to hip with the man on his left, outside hand on the ribs.
DOUBLE = over(FIT, pelvis=(.040, -.040, -.270), pelvis_yaw=6, chest_yaw=14, chest_bank=6, chest_pitch=34,
              hand_L=(.090, -.590, 1.110), hand_R=(-.200, -.580, 1.150))
# The man between them: as low as he can get and still stand.
SPLIT = pose(pelvis=(.0, -.050, -.400), pelvis_pitch=30, chest_pitch=46, head_pitch=4,
             foot_L=(.300, .060, 0, 16), foot_R=(-.290, .260, 0, 34), foot_yaw=(14, -14),
             hand_L=(.300, -.470, .960), hand_R=(-.290, -.460, .930), elbows=OUT, palms=PUSH)
# Space: hips down, feet under him, hands ready but quiet.
BREAKDOWN = pose(pelvis=(.0, .020, -.255), pelvis_pitch=11, chest_pitch=27, head_pitch=-6,
                 foot_L=(.270, -.040, 0, 4), foot_R=(-.270, .070, 0, 8), foot_yaw=(10, -10),
                 hand_L=(.290, -.330, 1.060), hand_R=(-.290, -.310, 1.040), elbows=OUT, palms=PUSH)
RUNNING = pose(pelvis=(.0, -.040, -.110), pelvis_pitch=9, chest_pitch=22, hand_L=(.280, -.060, 1.080),
               hand_R=(-.260, -.330, 1.200))

for name, base, frames, options in (
        ("PassSet", SET, 74, {"hands": .012, "twist": 2.5, "nod": 1.5}),
        ("PassProtectFit", PROTECT, 82, {"hands": .030, "twist": 5, "nod": 2.5}),
        ("PassProtectAnchor", ANCHOR, 58, {"hips": .020, "twist": 4, "nod": 4.5, "dip": .030, "beats": 3}),
        ("BlockFit", FIT, 66, {"hips": .018, "twist": 5, "nod": 3.5}),
        ("RushFight", FIGHT, 78, {"hips": .022, "twist": 8, "nod": 3, "hands": .040}),
        ("DoubleTeamHeld", SPLIT, 62, {"hips": .030, "twist": 8, "nod": 4, "beats": 3}),
        ("OpenFieldBreakdown", BREAKDOWN, 48, {"hips": .020, "twist": 3, "nod": 1.5, "hands": .015})):
    clip(name, frames, {"Set": 1}, churn(base, frames, **options), loop=True, left=False)
for name, base, frames, options in (
        ("BlockSeal", SEAL, 70, {"hips": .016, "twist": 5}),
        ("RushEdge", EDGE, 40, {"hips": .012, "twist": 5, "nod": 3, "dip": .026}),
        ("RushLongArm", LONG_ARM, 72, {"hips": .014, "twist": 4, "nod": 2.5, "hands": .014}),
        ("DoubleTeamDrive", DOUBLE, 54, {"hips": .014, "twist": 4, "nod": 4, "beats": 3})):
    clip(name, frames, {"Set": 1}, churn(base, frames, **options), loop=True)

# --- Off the ball -------------------------------------------------------------------------------------------------

STANCE = pose(pelvis=(.008, .035, -.335), pelvis_pitch=16, chest_pitch=37, head_pitch=2,
              foot_L=(.310, -.200, 0, -3), foot_R=(-.310, .200, 0, 9), hand_L=(.245, -.325, .945),
              hand_R=(-.235, -.345, .925))

clip("BlockFireOut", 26, {"Step": 5, "Strike": 13, "Lift": 20}, [
    (0, STANCE),
    (5, over(STANCE, pelvis=(.0, -.080, -.345), pelvis_pitch=26, chest_pitch=46, chest_yaw=-5,
             foot_L=(.250, -.040, .050, 8), hand_L=(.270, -.160, .950), hand_R=(-.270, -.170, .930), elbows=OUT)),
    (12, over(FIT, pelvis=(.0, -.190, -.310), pelvis_pitch=27, chest_pitch=42, head_pitch=0,
              hand_L=(.135, -.680, 1.080), hand_R=(-.135, -.690, 1.070))),
    (19, over(FIT, pelvis=(.0, -.140, -.205), pelvis_pitch=12, chest_pitch=26, head_pitch=-8,
              hand_L=(.130, -.650, 1.250), hand_R=(-.130, -.660, 1.240))),
    (26, FIT),
], left=False)
clip("BlockReach", 28, {"Step": 6, "Reach": 14, "Turn": 22}, [
    (0, STANCE),
    (6, over(STANCE, pelvis=(-.050, -.020, -.330), pelvis_yaw=-10, chest_pitch=38, chest_yaw=-18, head_yaw=6,
             hand_L=(.200, -.300, 1.000), hand_R=(-.360, -.280, 1.000), elbows=OUT)),
    (14, over(FIT, pelvis=(-.090, -.120, -.285), pelvis_yaw=-12, chest_pitch=33, chest_yaw=-24, chest_bank=-7, head_yaw=10,
              hand_L=(-.040, -.620, 1.150), hand_R=(-.430, -.600, 1.180))),
    (21, over(SEAL, pelvis=(-.070, -.080, -.265), chest_yaw=4)),
    (28, SEAL),
])
clip("BlockDown", 26, {"Step": 5, "Shoulder": 12}, [
    (0, STANCE),
    (5, over(STANCE, pelvis=(-.040, -.060, -.350), pelvis_yaw=-14, chest_pitch=46, chest_yaw=-6, chest_bank=-6,
             hand_L=(.220, -.260, .960), hand_R=(-.250, -.200, .940), elbows=OUT)),
    (12, over(FIT, pelvis=(-.080, -.200, -.330), pelvis_pitch=27, chest_pitch=48, chest_yaw=20, chest_bank=-13, head_yaw=-12,
              hand_L=(-.010, -.660, 1.080), hand_R=(-.330, -.600, 1.050))),
    (19, over(FIT, pelvis=(-.050, -.130, -.250), chest_pitch=33, chest_yaw=15, chest_bank=-7)),
    (26, FIT),
])
clip("PassSetKick", 32, {"Rise": 6, "Kick": 14, "Post": 24}, [
    (0, STANCE),
    (6, over(SET, pelvis=(-.020, .060, -.310), chest_pitch=24, hand_L=(.230, -.300, 1.060), hand_R=(-.230, -.280, 1.040))),
    (14, over(SET, pelvis=(-.060, .100, -.285), pelvis_yaw=-7, chest_pitch=12, chest_yaw=-12, head_yaw=-4,
              foot_R=(-.390, .160, .040, 4))),
    (23, over(SET, pelvis=(-.010, .095, -.255), pelvis_yaw=-4, chest_yaw=-7)),
    (32, SET),
])
clip("PassSetQuick", 26, {"Step": 5, "Strike": 12}, [
    (0, STANCE),
    (5, over(SET, pelvis=(.0, .000, -.330), chest_pitch=28, hand_L=(.250, -.230, 1.020), hand_R=(-.250, -.210, 1.000))),
    (12, over(PROTECT, pelvis=(.0, -.060, -.290), chest_pitch=24, hand_L=(.120, -.670, 1.190), hand_R=(-.125, -.660, 1.180))),
    (18, over(PROTECT, pelvis=(.0, .040, -.280), chest_pitch=12)),
    (26, PROTECT),
], left=False)
# These two ride on running legs.
clip("RushGetOff", 34, {"Drive": 8, "Rise": 24}, [
    (0, pose(pelvis=(.0, -.060, -.360), pelvis_pitch=34, chest_pitch=60, head_pitch=12, hand_L=(.300, -.080, .860),
             hand_R=(-.200, -.420, .700))),
    (8, pose(pelvis=(.0, -.130, -.290), pelvis_pitch=30, chest_pitch=52, chest_yaw=10, head_pitch=8,
             hand_L=(.220, -.460, 1.020), hand_R=(-.330, .080, .900))),
    (17, pose(pelvis=(.0, -.110, -.200), pelvis_pitch=22, chest_pitch=40, chest_yaw=-10, head_pitch=3,
              hand_L=(.330, .060, 1.000), hand_R=(-.200, -.470, 1.120))),
    (26, pose(pelvis=(.0, -.070, -.130), pelvis_pitch=14, chest_pitch=29, chest_yaw=5,
              hand_L=(.240, -.420, 1.190), hand_R=(-.300, -.060, 1.050))),
    (34, RUNNING),
], left=False)
clip("BlockPull", 32, {"Open": 7, "Cross": 15, "Run": 26}, [
    (0, STANCE),
    (7, pose(pelvis=(-.060, .060, -.300), pelvis_pitch=14, pelvis_yaw=-34, chest_pitch=38, chest_yaw=-48, chest_bank=-8,
             head_yaw=-50, foot_L=(.200, -.060, 0, 12), foot_R=(-.330, .180, .030, 0), foot_yaw=(0, -60),
             hand_L=(.060, -.330, 1.060), hand_R=(-.420, .180, 1.000), elbows=OUT)),
    (15, pose(pelvis=(-.050, -.020, -.230), pelvis_pitch=18, pelvis_yaw=-22, chest_pitch=36, chest_yaw=-20, head_yaw=-20,
              foot_L=(.060, .200, .060, 20), foot_R=(-.230, -.140, 0, 6), foot_yaw=(-20, -34),
              hand_L=(.330, .080, 1.020), hand_R=(-.180, -.440, 1.150))),
    (24, pose(pelvis=(.0, -.060, -.150), pelvis_pitch=12, chest_pitch=28, chest_yaw=8,
              hand_L=(.240, -.400, 1.180), hand_R=(-.300, -.020, 1.050))),
    (32, RUNNING),
])

# --- The blocker's hands ------------------------------------------------------------------------------------------

clip("BlockPunch", 22, {"Load": 5, "Strike": 9}, [
    (0, PROTECT),
    (5, over(PROTECT, pelvis=(.0, .070, -.290), chest_pitch=20, hand_L=(.230, -.260, 1.060), hand_R=(-.230, -.250, 1.050))),
    (9, over(PROTECT, pelvis=(.0, -.020, -.230), pelvis_pitch=10, chest_pitch=22, hand_L=(.115, -.690, 1.260),
             hand_R=(-.115, -.700, 1.250))),
    (14, over(PROTECT, pelvis=(.0, .050, -.235), chest_pitch=11, hand_L=(.150, -.610, 1.280), hand_R=(-.150, -.600, 1.270))),
    (22, PROTECT),
], left=False)
clip("BlockPunchSide", 20, {"Load": 5, "Strike": 9}, [
    (0, PROTECT),
    (5, over(PROTECT, chest_yaw=-16, hand_R=(-.260, -.200, 1.080))),
    (9, over(PROTECT, pelvis=(.0, .010, -.235), chest_yaw=18, chest_pitch=20, hand_R=(-.080, -.740, 1.280))),
    (20, PROTECT),
])
clip("BlockHandReplace", 24, {"Out": 6, "In": 14}, [
    (0, PROTECT),
    (6, over(PROTECT, chest_yaw=-8, chest_bank=-3, hand_R=(-.380, -.400, 1.080))),
    (13, over(PROTECT, pelvis=(.0, .040, -.275), chest_yaw=6, hand_R=(-.170, -.460, .990))),
    (18, over(PROTECT, chest_yaw=9, hand_R=(-.110, -.640, 1.210))),
    (24, PROTECT),
])
clip("BlockDeflect", 18, {"Meet": 6}, [
    (0, PROTECT),
    (6, over(PROTECT, chest_yaw=-12, chest_bank=-4, hand_R=(-.330, -.480, 1.360), elbows=((.44, .06, -.90), (-.75, -.1, -.4)))),
    (18, PROTECT),
])
clip("BlockAbsorb", 28, {"Hit": 4, "Sink": 12, "Set": 22}, [
    (0, PROTECT),
    (4, over(PROTECT, pelvis=(.0, .110, -.240), pelvis_pitch=0, chest_pitch=3, head_pitch=8,
             hand_L=(.180, -.420, 1.240), hand_R=(-.180, -.410, 1.220), elbows=OUT)),
    (12, over(ANCHOR, pelvis=(.0, .090, -.400), chest_pitch=14)),
    (20, over(ANCHOR, pelvis=(.0, .010, -.345), chest_pitch=25, hand_L=(.140, -.560, 1.220), hand_R=(-.140, -.550, 1.210))),
    (28, ANCHOR),
], left=False)

# --- The blocker beaten -------------------------------------------------------------------------------------------

clip("BlockBeaten", 46, {"Lost": 5, "Reach": 16, "Turn": 30}, [
    # The man went by on his right: the shoulders are pulled round, the trailing arm grabs at air, the hips have to open.
    (0, PROTECT),
    (6, over(PROTECT, pelvis=(-.030, .040, -.260), pelvis_yaw=-12, chest_pitch=16, chest_yaw=-34, chest_bank=-9, head_yaw=-30,
             hand_L=(-.060, -.520, 1.200), hand_R=(-.460, -.250, 1.180), elbows=OUT)),
    (16, over(PROTECT, pelvis=(-.080, .050, -.240), pelvis_yaw=-36, chest_pitch=24, chest_yaw=-72, chest_bank=-12, head_yaw=-66,
              foot_L=(.200, -.120, 0, 10), foot_R=(-.300, .200, .040, 6), foot_yaw=(-10, -60),
              hand_L=(-.320, -.420, 1.160), hand_R=(-.540, .160, 1.160), elbows=OUT)),
    (30, pose(pelvis=(-.040, .000, -.190), pelvis_pitch=10, pelvis_yaw=-30, chest_pitch=27, chest_yaw=-48, head_yaw=-46,
              hand_L=(.040, -.400, 1.120), hand_R=(-.420, .120, 1.050))),
    (46, over(RUNNING, pelvis_yaw=-10, chest_yaw=-14, head_yaw=-10)),
])
clip("BlockOverextend", 46, {"Lunge": 9, "Catch": 22}, [
    # He leaned on a man who was no longer there.
    (0, FIT),
    (9, over(FIT, pelvis=(.010, -.260, -.310), pelvis_pitch=36, chest_pitch=62, chest_yaw=6, head_pitch=20,
             foot_L=(.220, -.120, 0, 10), foot_R=(-.230, .340, .010, 54), hand_L=(.240, -.860, .930), hand_R=(-.200, -.880, .900))),
    (18, over(FIT, pelvis=(.020, -.270, -.400), pelvis_pitch=38, chest_pitch=66, chest_yaw=-8, head_pitch=26,
              foot_L=(.230, -.340, .0, 4), foot_R=(-.230, .260, .030, 50), hand_L=(.330, -.700, .640), hand_R=(-.340, -.620, .700),
              elbows=OUT)),
    (30, pose(pelvis=(.010, -.120, -.270), pelvis_pitch=22, chest_pitch=42, foot_L=(.230, -.200, 0, 2),
              foot_R=(-.220, .180, .040, 20), hand_L=(.350, -.300, .940), hand_R=(-.330, -.260, .960), elbows=OUT)),
    (46, RUNNING),
], left=False)
clip("BlockFinish", 44, {"Drive": 8, "Through": 15, "Over": 26}, [
    # The knockdown: hips through him, both arms finishing down the field, then a stride over the top.
    (0, FIT),
    (4, over(FIT, pelvis=(.0, -.080, -.330), pelvis_pitch=24, chest_pitch=38, hand_L=(.130, -.520, 1.120),
             hand_R=(-.130, -.530, 1.110))),
    (9, over(FIT, pelvis=(.0, -.230, -.175), pelvis_pitch=16, chest_pitch=24, head_pitch=-6,
             foot_L=(.200, -.240, .0, 6), foot_R=(-.230, .330, .010, 52), hand_L=(.150, -.860, 1.330), hand_R=(-.150, -.870, 1.310))),
    (16, over(FIT, pelvis=(.010, -.270, -.190), pelvis_pitch=26, chest_pitch=48, chest_yaw=5, head_pitch=22,
              foot_L=(.210, -.300, .0, 0), foot_R=(-.230, .230, .060, 48), hand_L=(.200, -.860, .960), hand_R=(-.200, -.840, .930))),
    (27, pose(pelvis=(.010, -.150, -.200), pelvis_pitch=15, chest_pitch=36, head_pitch=26, foot_L=(.230, -.090, 0, 8),
              foot_R=(-.230, -.210, .030, 6), hand_L=(.330, -.360, .900), hand_R=(-.330, -.330, .910), elbows=OUT)),
    (44, RUNNING),
], left=False)
clip("BlockClubbed", 30, {"Hit": 4, "Recover": 18}, [
    # Swept toward his right: arms knocked across, weight on the outside foot, then back to square.
    (0, PROTECT),
    (4, over(PROTECT, pelvis=(-.050, .070, -.245), pelvis_bank=-6, chest_pitch=12, chest_yaw=-26, chest_bank=-15, head_bank=8,
             hand_L=(-.120, -.480, 1.220), hand_R=(-.460, -.330, 1.260), elbows=OUT)),
    (12, over(PROTECT, pelvis=(-.070, .070, -.290), pelvis_bank=-5, chest_yaw=-22, chest_bank=-10,
              hand_L=(-.040, -.420, 1.140), hand_R=(-.420, -.300, 1.140), elbows=OUT)),
    (21, over(PROTECT, pelvis=(-.030, .060, -.270), chest_yaw=-6)),
    (30, PROTECT),
])
clip("BlockDrivenBack", 44, {"Heels": 6, "Bent": 13, "Reset": 32}, [
    # The bull rush wins: stood up, bent over his heels, backpedalling to get his hips under him again.
    (0, ANCHOR),
    (6, over(PROTECT, pelvis=(.0, .130, -.170), pelvis_pitch=-6, chest_pitch=-2, head_pitch=6, foot_L=(.270, .000, .030, -10),
             foot_R=(-.280, .270, 0, 14), hand_L=(.210, -.420, 1.330), hand_R=(-.200, -.430, 1.310), elbows=OUT)),
    (13, over(PROTECT, pelvis=(.010, .230, -.220), pelvis_pitch=-10, chest_pitch=-9, chest_yaw=7, head_pitch=12,
              foot_L=(.270, .330, .020, 10), foot_R=(-.290, .180, 0, 0), hand_L=(.420, -.260, 1.270), hand_R=(-.360, -.320, 1.330),
              elbows=OUT)),
    (22, over(PROTECT, pelvis=(.0, .190, -.320), pelvis_pitch=6, chest_pitch=12, chest_yaw=-4, foot_L=(.300, .210, 0, 4),
              foot_R=(-.300, .400, .010, 24), hand_L=(.300, -.330, 1.130), hand_R=(-.280, -.340, 1.150), elbows=OUT)),
    (33, over(ANCHOR, pelvis=(.0, .090, -.340))),
    (44, PROTECT),
], left=False)
clip("BlockGlance", 34, {"Dip": 6, "Hit": 10, "Past": 20}, [
    # Only a piece of him: the left shoulder catches, he is turned by it and keeps running.
    (0, RUNNING),
    (6, over(RUNNING, pelvis=(.020, -.110, -.240), pelvis_pitch=17, chest_pitch=36, chest_yaw=-20, chest_bank=-9,
             hand_L=(.170, -.400, 1.120), hand_R=(-.300, -.260, 1.060))),
    (10, over(RUNNING, pelvis=(.030, -.120, -.230), pelvis_yaw=8, chest_pitch=30, chest_yaw=16, chest_bank=-13, head_yaw=-6,
              hand_L=(.300, -.480, 1.270), hand_R=(-.330, -.160, 1.070))),
    (19, over(RUNNING, pelvis=(-.030, -.070, -.190), pelvis_yaw=16, chest_pitch=24, chest_yaw=40, chest_bank=-6, head_yaw=10,
              hand_L=(.480, -.200, 1.220), hand_R=(-.200, -.300, 1.060), elbows=OUT)),
    (34, RUNNING),
])
clip("OpenFieldMiss", 48, {"Lunge": 9, "Miss": 16, "Gather": 32}, [
    # Reaches to his right for a defender who has already gone.
    (0, BREAKDOWN),
    (9, over(BREAKDOWN, pelvis=(-.110, -.170, -.310), pelvis_pitch=26, pelvis_yaw=-14, chest_pitch=46, chest_yaw=-24,
             chest_bank=-12, foot_L=(.260, .240, 0, 40), foot_R=(-.330, -.160, 0, 0),
             hand_L=(-.080, -.700, 1.060), hand_R=(-.530, -.600, 1.080))),
    (17, over(BREAKDOWN, pelvis=(-.150, -.200, -.340), pelvis_pitch=28, pelvis_yaw=-28, chest_pitch=50, chest_yaw=-48,
              chest_bank=-14, head_yaw=-30, foot_L=(.200, .300, .030, 52), foot_R=(-.350, -.180, 0, 4),
              hand_L=(-.330, -.620, .880), hand_R=(-.640, -.220, .980))),
    (31, over(RUNNING, pelvis=(-.050, -.060, -.230), chest_pitch=34, chest_yaw=-24, pelvis_yaw=-18)),
    (48, RUNNING),
])

# --- The rusher's hands -------------------------------------------------------------------------------------------

clip("RushChop", 20, {"Lift": 5, "Chop": 10}, [
    (0, FIGHT),
    (5, over(FIGHT, chest_yaw=-10, hand_R=(-.250, -.360, 1.520), elbows=((.66, -.06, -.70), (-.72, -.2, .3)))),
    (10, over(FIGHT, pelvis=(.0, -.050, -.235), chest_pitch=29, chest_yaw=12, hand_R=(-.130, -.600, .990))),
    (20, FIGHT),
])
clip("RushSwipe", 20, {"Meet": 6, "Clear": 12}, [
    (0, FIGHT),
    (6, over(FIGHT, chest_yaw=14, hand_R=(.050, -.560, 1.220))),
    (12, over(FIGHT, pelvis=(-.030, -.040, -.215), chest_yaw=-16, chest_bank=-4, hand_R=(-.430, -.440, 1.180))),
    (20, FIGHT),
])
clip("RushClear", 24, {"Under": 6, "Up": 12, "Out": 17}, [
    (0, FIGHT),
    (6, over(FIGHT, pelvis=(.0, -.050, -.255), chest_pitch=30, hand_L=(.080, -.440, .980), hand_R=(-.080, -.440, .960))),
    (12, over(FIGHT, pelvis=(.0, -.050, -.180), chest_pitch=17, hand_L=(.110, -.560, 1.440), hand_R=(-.110, -.560, 1.420))),
    (17, over(FIGHT, chest_pitch=20, hand_L=(.400, -.480, 1.300), hand_R=(-.400, -.480, 1.280))),
    (24, FIGHT),
], left=False)
clip("RushPunch", 22, {"Load": 5, "Strike": 10}, [
    (0, FIGHT),
    (5, over(FIGHT, pelvis=(.0, .010, -.290), pelvis_pitch=22, chest_pitch=34, hand_L=(.240, -.260, 1.050),
             hand_R=(-.240, -.250, 1.030))),
    (10, over(FIGHT, pelvis=(.0, -.150, -.200), pelvis_pitch=16, chest_pitch=30, hand_L=(.120, -.740, 1.240),
              hand_R=(-.120, -.750, 1.230))),
    (22, FIGHT),
], left=False)

# --- Moves to the rusher's right ----------------------------------------------------------------------------------

clip("RushRip", 38, {"Load": 7, "Under": 14, "Through": 23, "Clear": 32}, [
    (0, FIGHT),
    (7, over(FIGHT, pelvis=(-.010, -.040, -.320), pelvis_pitch=20, chest_pitch=36, chest_yaw=16, chest_bank=12,
             hand_L=(.330, -.060, .860), hand_R=(-.060, -.540, 1.180))),
    (14, over(EDGE, pelvis=(.030, -.150, -.310), pelvis_yaw=-16, chest_pitch=37, chest_yaw=-28, chest_bank=19,
              hand_L=(.100, -.560, 1.000), hand_R=(-.360, -.300, 1.090))),
    (22, over(EDGE, pelvis=(.020, -.150, -.210), pelvis_yaw=-30, chest_pitch=22, chest_yaw=-52, chest_bank=6, head_yaw=-20,
              hand_L=(.080, -.540, 1.680), hand_R=(-.420, -.060, 1.060), elbows=((.55, -.40, .40), (-.62, .2, -.7)))),
    (30, over(RUNNING, pelvis=(.0, -.090, -.170), pelvis_yaw=-14, chest_pitch=29, chest_yaw=-24, hand_L=(.300, -.240, 1.330))),
    (38, RUNNING),
])
clip("RushSwim", 38, {"Slap": 7, "Over": 14, "Through": 22, "Clear": 32}, [
    (0, FIGHT),
    (7, over(FIGHT, pelvis=(-.020, -.040, -.215), chest_yaw=20, chest_pitch=24, hand_R=(.080, -.580, 1.260),
             hand_L=(.330, -.180, 1.400), elbows=((.80, .1, .1), (-.62, -.1, -.7)))),
    (14, over(FIGHT, pelvis=(-.040, -.110, -.130), pelvis_yaw=-10, chest_pitch=15, chest_yaw=-10, chest_bank=-11, head_yaw=-14,
              hand_L=(.170, -.360, 1.980), hand_R=(-.080, -.480, 1.170), elbows=((.70, -.20, .60), (-.62, .0, -.7)))),
    (22, over(FIGHT, pelvis=(-.040, -.150, -.170), pelvis_yaw=-32, chest_pitch=26, chest_yaw=-58, chest_bank=-4, head_yaw=-26,
              hand_L=(.080, -.680, 1.340), hand_R=(-.420, .000, 1.070), elbows=((.55, -.50, .20), (-.6, .3, -.7)))),
    (30, over(RUNNING, pelvis=(.0, -.090, -.160), pelvis_yaw=-14, chest_yaw=-26, hand_L=(.300, -.120, 1.060))),
    (38, RUNNING),
])
clip("RushClub", 38, {"Load": 7, "Club": 13, "Step": 22, "Clear": 32}, [
    (0, FIGHT),
    (7, over(FIGHT, pelvis=(.020, -.010, -.240), pelvis_yaw=-10, chest_yaw=-34, chest_pitch=22, hand_R=(-.580, .020, 1.360),
             hand_L=(.130, -.560, 1.240), elbows=((.66, -.06, -.70), (-.90, .1, -.1)))),
    (13, over(FIGHT, pelvis=(-.020, -.110, -.230), pelvis_yaw=10, chest_yaw=32, chest_pitch=28, chest_bank=5,
              hand_R=(.090, -.660, 1.300), hand_L=(.260, -.300, 1.080))),
    (21, over(EDGE, pelvis=(-.020, -.150, -.250), pelvis_yaw=-18, chest_yaw=-20, chest_bank=12, chest_pitch=32,
              hand_R=(-.120, -.460, 1.120), hand_L=(.260, -.260, .960))),
    (30, over(RUNNING, pelvis_yaw=-10, chest_yaw=-18)),
    (38, RUNNING),
])
# The turn itself is made by the client, so the feet can step it out; this is the shape he holds in it.
clip("RushSpin", 36, {"Plant": 7, "Back": 16, "Clear": 28}, [
    (0, over(EDGE, chest_bank=8, chest_yaw=-12)),
    (7, over(FIGHT, pelvis=(.0, .000, -.320), pelvis_pitch=10, chest_pitch=24, chest_yaw=22, hand_L=(.200, -.300, 1.100),
             hand_R=(-.180, -.300, 1.080))),
    (17, over(FIGHT, pelvis=(.0, .040, -.300), pelvis_pitch=6, chest_pitch=22, chest_yaw=34, head_yaw=52,
              hand_L=(.480, .080, 1.120), hand_R=(-.120, -.330, 1.120), elbows=((.85, .4, -.2), (-.66, .0, -.7)))),
    (27, over(FIGHT, pelvis=(.0, -.060, -.240), chest_pitch=28, chest_yaw=12, hand_L=(.330, -.330, 1.100),
              hand_R=(-.330, .000, 1.050))),
    (36, RUNNING),
])
clip("ShedPush", 36, {"Lock": 8, "Throw": 16, "Clear": 28}, [
    (0, FIGHT),
    (8, over(FIGHT, pelvis=(.0, -.110, -.230), pelvis_pitch=17, chest_pitch=22, hand_L=(.140, -.760, 1.290),
             hand_R=(-.140, -.770, 1.270))),
    (16, over(FIGHT, pelvis=(-.050, -.070, -.250), pelvis_yaw=12, chest_pitch=26, chest_yaw=40, chest_bank=6, head_yaw=-10,
              hand_L=(.480, -.560, 1.130), hand_R=(.180, -.680, 1.160))),
    (26, over(RUNNING, pelvis=(-.040, -.060, -.190), chest_yaw=10, chest_pitch=28)),
    (36, RUNNING),
])
clip("ShedPull", 38, {"Grab": 7, "Pull": 17, "Clear": 30}, [
    (0, FIGHT),
    (7, over(FIGHT, pelvis=(.0, -.080, -.250), chest_pitch=30, hand_L=(.150, -.640, 1.300), hand_R=(-.120, -.660, 1.290))),
    (17, over(FIGHT, pelvis=(-.080, .050, -.300), pelvis_yaw=18, pelvis_pitch=6, chest_pitch=22, chest_yaw=46, chest_bank=8,
              head_yaw=-12, hand_L=(.460, -.120, .900), hand_R=(.200, -.300, .940))),
    (28, over(RUNNING, pelvis=(-.050, -.080, -.200), pelvis_yaw=-8, chest_yaw=-14, chest_pitch=30)),
    (38, RUNNING),
])
clip("RushSplit", 40, {"Turn": 8, "Knife": 16, "Clear": 32}, [
    # Between two blockers: turned sideways to be thin, right shoulder first, knees driving.
    (0, SPLIT),
    (8, over(SPLIT, pelvis=(.0, -.080, -.380), pelvis_yaw=34, pelvis_pitch=22, chest_pitch=36, chest_yaw=62, chest_bank=8, head_yaw=-34,
             hand_L=(.360, -.050, 1.020), hand_R=(.060, -.560, 1.130))),
    (16, over(SPLIT, pelvis=(.0, -.200, -.310), pelvis_yaw=40, pelvis_pitch=24, chest_pitch=38, chest_yaw=72, chest_bank=6, head_yaw=-40,
              foot_L=(.150, .240, .020, 36), foot_R=(-.120, -.200, .060, 8), hand_L=(.330, .120, 1.050), hand_R=(.050, -.640, 1.260))),
    (27, over(RUNNING, pelvis=(.0, -.110, -.210), pelvis_yaw=10, chest_yaw=20, chest_pitch=32)),
    (40, RUNNING),
])
clip("ShedFailed", 34, {"Try": 8, "Stuffed": 15}, [
    # Drives an arm under, gets nothing, and has his chest stood up for it.
    (0, FIGHT),
    (8, over(FIGHT, pelvis=(.020, -.090, -.300), pelvis_yaw=-10, chest_pitch=34, chest_yaw=-20, chest_bank=12,
             hand_L=(.160, -.480, 1.020), hand_R=(-.330, -.330, 1.080))),
    (15, over(FIGHT, pelvis=(.010, .050, -.210), pelvis_pitch=2, chest_pitch=5, chest_yaw=4, head_pitch=10,
              hand_L=(.340, -.360, 1.260), hand_R=(-.330, -.360, 1.200))),
    (24, over(FIGHT, pelvis=(.0, -.010, -.265), chest_pitch=28)),
    (34, FIGHT),
])

# --- Stances ------------------------------------------------------------------------------------------------------

TALL = pose(pelvis=(.0, .060, -.235), pelvis_pitch=8, chest_pitch=25, head_pitch=0, foot_L=(.290, -.120, 0, -2),
            foot_R=(-.300, .230, 0, 16), foot_yaw=(10, -14), hand_L=(.230, -.280, .960), hand_R=(-.230, -.200, .930))
FOUR = pose(pelvis=(.0, .030, -.440), pelvis_pitch=42, chest_pitch=72, head_pitch=22, foot_L=(.230, .170, 0, 30),
            foot_R=(-.230, .330, 0, 44), hand_L=(.200, -.520, .190), hand_R=(-.200, -.520, .190),
            elbows=((.40, .20, .30), (-.40, .20, .30)), palms=((-.2, -.2, -.95), (.2, -.2, -.95)))
SPRINTER = pose(pelvis=(.0, -.020, -.420), pelvis_pitch=34, chest_pitch=62, head_pitch=10, foot_L=(.150, -.080, 0, 6),
                foot_R=(-.150, .420, 0, 50), foot_yaw=(4, -6), hand_L=(.250, -.260, .720), hand_R=(-.080, -.470, .200),
                elbows=((.60, .1, -.7), (-.40, .20, .30)), palms=((-.6, -.3, -.6), (.2, -.2, -.95)))
for name, base, frames, both in (("OLStanceTall", TALL, 96, True), ("DLStanceFour", FOUR, 84, False),
                                 ("EdgeStance", SPRINTER, 90, True)):
    clip(name, frames, {"Set": 1}, churn(base, frames, hips=.006, twist=1.2, nod=1.2, dip=.008, hands=.0, beats=1),
         loop=True, left=both)
