"""Cornerbacks and receivers for the M3 library: stances, the fight at the line, route running and coverage footwork.

Three kinds of clip.  Stances are whole bodies standing still.  Postures (``loop``) are held while FootworkModifier steps
the feet or a gait runs under them.  Everything else is an accent from the hips up over legs that are really going where
the simulation sends them, so feet are only a fallback.  The two-man clips are laid out with ``duet`` on one clock:
``Contact`` is the tick the hands land and ``Clear`` is when one of them is through.

Naming: a base name goes to his own right, or has the inside of the field on his right.  ``Left`` is the mirror image; a
clip the football world calls by its side says so (``DBMirrorRight``).  In a duet the receiver goes to his own right, which
is by the defender's left shoulder.
"""

from line import DOWN, OUT, PUSH, churn, over
from movement import RUN_L, RUN_R, WIDE, run
from paired import CLINGS, INSIDE, UNDER, On, duet
from poses import pose
from tackles import clip

LOOSE = ((.58, .10, -.81), (-.58, .10, -.81))
UPRIGHT = ((-.40, -.80, .45), (.40, -.80, .45))


def right(name):
    """The mirror of a ``...Right`` clip is ``...Left``."""
    assert name.endswith("Right"), name
    return name[:-5] + "Left"


def sided(name, frames, marks, keys, **options):
    clip(name, frames, marks, keys, left_name=right(name), **options)


def stand(name, base, frames, left=False, **sway):
    """A man set and waiting: he breathes, looks and shifts his weight, and never bounces."""
    sway = {"hips": .007, "twist": 1.4, "nod": 1.0, "dip": .007, "hands": .006, "beats": 2, **sway}
    clip(name, frames, {"Set": 1}, churn(base, frames, **sway), loop=True, left=left)


# --- The corner before the snap -----------------------------------------------------------------------------------

PRESS = pose(pelvis=(.0, -.035, -.255), pelvis_pitch=17, chest_pitch=29, head_pitch=-6, foot_L=(.235, -.030, 0, 5), foot_R=(-.235, .040, 0, 7),
             foot_yaw=(6, -6), hand_L=(.190, -.350, 1.120), hand_R=(-.190, -.340, 1.100), elbows=DOWN, palms=PUSH)
stand("DBPressStance", PRESS, 118)
# Half a man inside: inside foot up, weight on it, so the outside hip can open.
stand("DBPressStanceInside", over(PRESS, pelvis=(-.030, -.030, -.265), pelvis_yaw=6, chest_yaw=5, chest_bank=2, head_yaw=2, foot_L=(.245, .080, 0, 12),
                                  foot_R=(-.235, -.080, 0, 2), hand_R=(-.170, -.390, 1.130), hand_L=(.230, -.300, 1.060)), 126, left=True)
# Half a man outside: the near hand is already the one that will steer him in.
stand("DBPressStanceOutside", over(PRESS, pelvis=(.030, -.045, -.240), pelvis_yaw=-7, chest_yaw=-9, chest_bank=-2, head_yaw=4, foot_L=(.250, -.090, 0, 2),
                                   foot_R=(-.240, .110, 0, 14), hand_L=(.160, -.400, 1.150), hand_R=(-.240, -.270, 1.030)), 112, left=True)
stand("DBSoftPressStance", over(PRESS, pelvis=(.0, .010, -.215), pelvis_pitch=13, chest_pitch=23, foot_L=(.215, -.090, 0, 2), foot_R=(-.215, .110, 0, 12),
                                hand_L=(.220, -.270, 1.010), hand_R=(-.220, -.230, .990), elbows=LOOSE), 122)
stand("DBCatchStance", over(PRESS, pelvis=(.0, .030, -.195), pelvis_pitch=10, chest_pitch=19, head_pitch=-4, foot_L=(.250, .020, 0, 3), foot_R=(-.250, .040, 0, 3),
                            hand_L=(.240, -.290, .980), hand_R=(-.240, -.290, .960), elbows=LOOSE), 130)
stand("DBOffManStance", pose(pelvis=(.0, .0, -.225), pelvis_pitch=20, pelvis_yaw=-3, chest_pitch=33, chest_yaw=-3, head_pitch=-2, foot_L=(.140, -.140, 0, 6),
                             foot_R=(-.150, .190, 0, 22), foot_yaw=(-2, 5), hand_L=(.170, -.300, .830), hand_R=(-.160, -.270, .860), elbows=LOOSE), 108, left=True)
# Eyes inside on the quarterback, body half open to him.
stand("DBZoneStance", pose(pelvis=(.0, .010, -.180), pelvis_pitch=12, pelvis_yaw=-14, chest_pitch=22, chest_yaw=-20, head_yaw=-22, head_pitch=-2,
                           foot_L=(.200, -.120, 0, 2), foot_R=(-.200, .140, 0, 10), foot_yaw=(-6, -16), hand_L=(.230, -.220, .930), hand_R=(-.250, -.150, .920),
                           elbows=LOOSE), 146, left=True, twist=2.4)
# The same picture as a press, except that his weight is already on the back foot.
stand("DBPressBailReady", over(PRESS, pelvis=(.0, .025, -.250), pelvis_pitch=12, chest_pitch=25, foot_L=(.230, -.070, 0, 0), foot_R=(-.230, .110, 0, 14),
                               hand_L=(.200, -.320, 1.100), hand_R=(-.200, -.300, 1.080)), 118, left=True)

# --- The receiver before the snap ---------------------------------------------------------------------------------

SPLIT_END = pose(pelvis=(.020, -.050, -.230), pelvis_pitch=25, pelvis_yaw=-5, chest_pitch=38, chest_yaw=-4, head_pitch=2, foot_L=(.115, -.200, 0, 0),
                 foot_R=(-.135, .240, 0, 33), foot_yaw=(-3, 5), hand_L=(.240, .050, .960), hand_R=(-.060, -.390, .830), elbows=LOOSE)
stand("WRStanceOutside", SPLIT_END, 124, left=True)
stand("WRStanceSlot", over(SPLIT_END, pelvis=(.010, -.010, -.190), pelvis_pitch=17, chest_pitch=27, head_yaw=-8, foot_L=(.150, -.140, 0, 0), foot_R=(-.160, .160, 0, 20),
                           hand_L=(.215, -.180, .900), hand_R=(-.200, -.230, .880)), 134, left=True, twist=2.0)
# A man in his face: hips under him, hands already up where they will be needed.
stand("WRStancePress", over(SPLIT_END, pelvis=(.010, -.020, -.245), pelvis_pitch=18, chest_pitch=30, head_pitch=-4, foot_L=(.155, -.130, 0, 2), foot_R=(-.165, .150, 0, 20),
                            hand_L=(.170, -.330, 1.040), hand_R=(-.175, -.310, 1.020), elbows=DOWN), 110, left=True)
stand("WRStanceReducedSplit", over(SPLIT_END, pelvis=(.0, .0, -.275), pelvis_pitch=25, chest_pitch=37, foot_L=(.190, -.110, 0, 2), foot_R=(-.200, .140, 0, 16),
                                   hand_L=(.185, -.260, .760), hand_R=(-.185, -.250, .760)), 128, left=True)
# Just set after coming across: taller, square, still looking in at the ball.
stand("WRStanceMotion", over(SPLIT_END, pelvis=(.0, .010, -.155), pelvis_pitch=11, pelvis_yaw=0, chest_pitch=20, chest_yaw=-6, head_yaw=-14, foot_L=(.150, -.070, 0, 2),
                             foot_R=(-.155, .080, 0, 10), hand_L=(.230, -.120, .960), hand_R=(-.230, -.140, .950)), 116, left=True)
stand("WRStanceTwoPoint", over(SPLIT_END, pelvis=(.010, .0, -.165), pelvis_pitch=12, chest_pitch=20, head_pitch=0, foot_L=(.135, -.150, 0, 0), foot_R=(-.150, .190, 0, 24),
                               hand_L=(.250, -.020, .930), hand_R=(-.160, -.280, .980)), 140, left=True)
# The cadence: everything he has is over the front foot.
stand("WRReleaseReady", over(SPLIT_END, pelvis=(.022, -.095, -.255), pelvis_pitch=29, chest_pitch=42, head_pitch=-2, foot_R=(-.130, .250, .005, 40),
                             hand_L=(.245, .090, .990), hand_R=(-.050, -.440, .900)), 90, left=True, twist=.8, hips=.004)

# --- Staying in front of him --------------------------------------------------------------------------------------

MIRROR = pose(pelvis=(.0, -.010, -.250), pelvis_pitch=13, chest_pitch=25, head_pitch=-7, foot_L=(.270, -.030, 0, 3), foot_R=(-.270, .050, 0, 5), foot_yaw=(9, -9),
              hand_L=(.205, -.400, 1.150), hand_R=(-.205, -.390, 1.130), elbows=DOWN, palms=PUSH)
SLIDE = over(MIRROR, pelvis=(-.045, -.010, -.270), pelvis_bank=3, chest_bank=-4, chest_yaw=5, head_yaw=-7, hand_R=(-.265, -.385, 1.150), hand_L=(.170, -.410, 1.120))
RETREAT = over(MIRROR, pelvis=(.0, .045, -.255), pelvis_pitch=9, chest_pitch=24, head_pitch=-8, hand_L=(.230, -.350, 1.100), hand_R=(-.230, -.330, 1.080))
AWAY = over(RETREAT, pelvis=(-.040, .040, -.250), pelvis_yaw=-13, pelvis_bank=3, chest_yaw=-6, chest_bank=-3, head_yaw=7, hand_R=(-.290, -.280, 1.080))
for name, base, frames, options in (
        ("DBMirrorIdle", MIRROR, 62, {"hips": .015, "twist": 2.5, "nod": 1.5, "hands": .012}),
        ("DBMirrorRetreat", RETREAT, 40, {"hips": .012, "twist": 5, "nod": 1.5, "hands": .030})):
    clip(name, frames, {"Set": 1}, churn(base, frames, **options), loop=True, left=False)
# A shuffle is a push and a gather, not a sway: 0-4 load, 5-9 lead foot out and the hips after it, 10-15 bring the other.
for name, base in (("DBMirrorRight", SLIDE), ("DBMirrorDiagonalRight", AWAY)):
    x, y, z = base["pelvis"]
    sided(name, 32, {"Load": 3, "Lead": 9, "Replace": 15}, [
        (0, base),
        (4, over(base, pelvis=(x + .025, y, z - .022), chest_bank=base["chest_bank"] - 2, chest_yaw=base["chest_yaw"] + 3)),
        (9, over(base, pelvis=(x - .035, y - .005, z + .018), pelvis_bank=base["pelvis_bank"] + 3, chest_bank=base["chest_bank"] + 1,
                 foot_R=(-.360, .050, .030, 2), hand_R=(base["hand_R"][0] - .040, *base["hand_R"][1:]))),
        (15, over(base, pelvis=(x - .010, y, z), chest_yaw=base["chest_yaw"] - 3)),
        (20, over(base, pelvis=(x + .020, y + .004, z - .016), chest_bank=base["chest_bank"] - 3, chest_yaw=base["chest_yaw"] + 2)),
        (26, over(base, pelvis=(x - .028, y, z + .014), pelvis_bank=base["pelvis_bank"] + 2)),
        (32, base),
    ], loop=True)
clip("DBMirrorRecover", 30, {"Catch": 8, "Set": 20}, [
    (0, over(MIRROR, pelvis=(-.070, -.060, -.250), chest_pitch=33, chest_bank=8, hand_R=(-.420, -.380, 1.120), elbows=WIDE)),
    (8, over(MIRROR, pelvis=(-.020, .020, -.310), chest_pitch=22, chest_bank=-6, chest_yaw=6, hand_L=(.380, -.250, 1.080), hand_R=(-.330, -.300, 1.090), elbows=WIDE)),
    (19, over(MIRROR, pelvis=(.010, .010, -.275), chest_yaw=-3)),
    (30, MIRROR),
])
# He bought it: a hard step to his right with everything behind it, and then he has to come back.
clip("DBMirrorFalseStep", 38, {"Step": 7, "Stuck": 13, "Back": 25}, [
    (0, MIRROR),
    (7, over(MIRROR, pelvis=(-.110, -.030, -.285), pelvis_bank=7, pelvis_yaw=-9, chest_yaw=-15, chest_bank=9, head_yaw=-10, foot_R=(-.400, .020, .010, 0),
             hand_L=(.120, -.440, 1.140), hand_R=(-.400, -.340, 1.130), elbows=OUT)),
    (13, over(MIRROR, pelvis=(-.120, -.010, -.330), pelvis_bank=6, chest_yaw=-6, chest_bank=3, head_yaw=16, hand_L=(.280, -.360, 1.080), hand_R=(-.430, -.260, 1.070),
              elbows=WIDE)),
    (24, over(MIRROR, pelvis=(.040, .010, -.290), pelvis_bank=-6, pelvis_yaw=12, chest_yaw=18, chest_bank=-8, head_yaw=10, hand_L=(.390, -.260, 1.110),
              hand_R=(-.150, -.400, 1.120), elbows=WIDE)),
    (38, MIRROR),
])

# --- Hands on him -------------------------------------------------------------------------------------------------

LONG = over(MIRROR, pelvis=(.0, -.095, -.230), pelvis_pitch=16, chest_pitch=23, hand_L=(.115, -.720, 1.270), hand_R=(-.115, -.730, 1.260))
clip("DBJamTwoHand", 36, {"Load": 4, "Contact": 12, "Extend": 19, "Off": 25}, [
    (0, MIRROR),
    (5, over(MIRROR, pelvis=(.0, .025, -.295), pelvis_pitch=18, chest_pitch=31, hand_L=(.225, -.260, 1.050), hand_R=(-.225, -.250, 1.030))),
    (12, LONG),
    # He gives at the elbows and knees before he gets anything back.
    (15, over(LONG, pelvis=(.0, -.055, -.270), chest_pitch=20, hand_L=(.130, -.590, 1.240), hand_R=(-.130, -.600, 1.230))),
    (21, over(LONG, pelvis=(.0, -.115, -.215), pelvis_pitch=13, chest_pitch=19, chest_yaw=4, hand_L=(.120, -.750, 1.310), hand_R=(-.120, -.740, 1.300))),
    (28, over(MIRROR, pelvis=(.0, -.030, -.255), hand_L=(.260, -.480, 1.190), hand_R=(-.250, -.470, 1.170))),
    (36, MIRROR),
], left=False)
# With the inside hand, which here is his right; the other stays home for balance.
clip("DBJamInsideHand", 32, {"Load": 4, "Contact": 11, "Off": 20}, [
    (0, MIRROR),
    (4, over(MIRROR, pelvis=(.015, .010, -.275), chest_yaw=-15, hand_R=(-.270, -.200, 1.080))),
    (11, over(MIRROR, pelvis=(-.020, -.070, -.245), pelvis_yaw=9, chest_pitch=24, chest_yaw=26, chest_bank=3, head_yaw=-12, hand_R=(-.050, -.780, 1.290),
              hand_L=(.300, -.200, 1.060), elbows=((.66, .10, -.74), (-.44, .06, -.90)))),
    (17, over(MIRROR, pelvis=(-.030, -.050, -.265), pelvis_yaw=6, chest_yaw=20, head_yaw=-9, hand_R=(-.100, -.700, 1.260), hand_L=(.320, -.210, 1.070), elbows=OUT)),
    (32, MIRROR),
])
# The outside hand, on his shoulder, to shut the edge: longer, flatter, and he slides with it.
clip("DBJamOutsideHand", 34, {"Load": 4, "Contact": 11, "Off": 22}, [
    (0, MIRROR),
    (4, over(MIRROR, pelvis=(-.020, .010, -.280), pelvis_bank=3, chest_yaw=9, hand_L=(.300, -.230, 1.090))),
    (11, over(MIRROR, pelvis=(.060, -.050, -.265), pelvis_bank=-5, pelvis_yaw=-8, chest_pitch=23, chest_yaw=-22, chest_bank=-7, head_yaw=13,
              hand_L=(.190, -.740, 1.340), hand_R=(-.280, -.240, 1.040), elbows=((.55, .0, -.80), (-.66, .10, -.74)))),
    (20, over(MIRROR, pelvis=(.070, -.040, -.285), pelvis_bank=-4, chest_yaw=-14, chest_bank=-5, head_yaw=10, hand_L=(.270, -.660, 1.280), hand_R=(-.290, -.260, 1.050),
              elbows=OUT)),
    (34, MIRROR),
])
sided("DBJamQuickStabRight", 20, {"Contact": 6, "Off": 10}, [
    (0, MIRROR),
    (6, over(MIRROR, pelvis=(.0, -.040, -.250), chest_yaw=16, head_yaw=-7, hand_R=(-.080, -.730, 1.250), hand_L=(.220, -.320, 1.120))),
    (10, over(MIRROR, chest_yaw=10, hand_R=(-.120, -.620, 1.210))),
    (20, MIRROR),
])
# Hands stay home until the receiver has shown him which way.
clip("DBJamPatient", 44, {"Wait": 14, "Contact": 24, "Off": 32}, [
    (0, MIRROR),
    (8, over(MIRROR, pelvis=(.0, .025, -.285), chest_pitch=22, head_pitch=-5, hand_L=(.215, -.310, 1.120), hand_R=(-.215, -.300, 1.110))),
    (17, over(MIRROR, pelvis=(.010, .020, -.300), chest_pitch=25, chest_yaw=3, hand_L=(.220, -.280, 1.090), hand_R=(-.220, -.270, 1.080))),
    (24, over(LONG, pelvis=(.0, -.070, -.245), hand_L=(.120, -.690, 1.260), hand_R=(-.125, -.680, 1.240))),
    (32, over(MIRROR, hand_L=(.210, -.500, 1.180), hand_R=(-.210, -.490, 1.160))),
    (44, MIRROR),
], left=False)
# Contact, then the whole trunk turns and takes him with it.
sided("DBJamRedirectRight", 38, {"Contact": 7, "Turn": 17, "Off": 26}, [
    (0, MIRROR),
    (7, LONG),
    (17, over(LONG, pelvis=(-.070, -.070, -.275), pelvis_bank=5, pelvis_yaw=-8, chest_yaw=-32, chest_pitch=25, chest_bank=6, head_yaw=-4, hand_L=(-.080, -.730, 1.260),
              hand_R=(-.370, -.560, 1.190))),
    (26, over(MIRROR, pelvis=(-.060, -.020, -.270), chest_yaw=-19, hand_L=(.050, -.570, 1.170), hand_R=(-.350, -.400, 1.110))),
    (38, MIRROR),
])
# Reaches to his right and finds nothing; the shoulder goes past, the wrong foot takes the weight, and he has to turn and go.
sided("DBJamMissRight", 48, {"Reach": 8, "Past": 14, "Step": 23, "Run": 36}, [
    (0, MIRROR),
    (8, over(MIRROR, pelvis=(-.060, -.120, -.255), pelvis_pitch=19, chest_pitch=31, chest_yaw=20, chest_bank=7, hand_R=(-.230, -.830, 1.250), hand_L=(.150, -.560, 1.200))),
    (14, over(MIRROR, pelvis=(-.120, -.190, -.295), pelvis_pitch=26, pelvis_yaw=10, chest_pitch=46, chest_yaw=30, chest_bank=13, head_yaw=-34, foot_R=(-.330, -.130, 0, 0),
              foot_L=(.230, .220, .010, 38), hand_R=(-.340, -.860, .990), hand_L=(.320, -.420, 1.060), elbows=OUT)),
    (23, over(MIRROR, pelvis=(-.090, -.080, -.310), pelvis_pitch=16, pelvis_yaw=-24, chest_pitch=32, chest_yaw=-30, chest_bank=8, head_yaw=-42,
              hand_R=(-.480, -.180, 1.060), hand_L=(.120, -.480, 1.080), elbows=WIDE)),
    (35, run("L", 1.1, pelvis=(-.020, -.060, -.200), pelvis_pitch=12, pelvis_yaw=-14, chest_pitch=30, chest_yaw=-20, head_yaw=-26, head_pitch=-6)),
    (48, over(RUN_R, chest_pitch=19, head_yaw=-14)),
])
clip("DBJamOverextend", 44, {"Reach": 8, "Fall": 15, "Catch": 25}, [
    # Both hands and all his weight at a man who gave him nothing to lean on.
    (0, MIRROR),
    (8, over(LONG, pelvis=(.0, -.190, -.265), pelvis_pitch=26, chest_pitch=41, hand_L=(.130, -.880, 1.150), hand_R=(-.130, -.890, 1.130))),
    (15, over(LONG, pelvis=(.010, -.260, -.330), pelvis_pitch=34, chest_pitch=57, head_pitch=6, foot_L=(.230, -.260, 0, 0), foot_R=(-.230, .280, .020, 50),
              hand_L=(.260, -.850, .860), hand_R=(-.240, -.870, .830), elbows=OUT)),
    (25, over(MIRROR, pelvis=(.0, -.130, -.340), pelvis_pitch=22, chest_pitch=39, chest_yaw=9, head_pitch=-8, hand_L=(.390, -.340, .960), hand_R=(-.360, -.330, .980), elbows=WIDE)),
    (44, MIRROR),
], left=False)
clip("DBJamHandReplace", 30, {"Lost": 5, "Contact": 15, "Off": 22}, [
    # His right hand is knocked off, goes round underneath and lands again.
    (0, LONG),
    (5, over(LONG, pelvis=(.0, -.060, -.250), chest_yaw=-10, hand_R=(-.370, -.500, 1.080), elbows=OUT)),
    (10, over(LONG, pelvis=(.0, -.050, -.285), chest_yaw=-4, hand_R=(-.200, -.440, .990))),
    (15, over(LONG, pelvis=(.0, -.100, -.235), chest_yaw=13, hand_R=(-.090, -.750, 1.240), hand_L=(.140, -.650, 1.270))),
    (30, MIRROR),
])
clip("DBJamRecover", 28, {"Off": 5, "Set": 18}, [
    (0, LONG),
    (6, over(MIRROR, pelvis=(.0, .010, -.285), chest_pitch=22, hand_L=(.290, -.420, 1.150), hand_R=(-.290, -.410, 1.130), elbows=OUT)),
    (17, over(RETREAT, pelvis=(.0, .030, -.270))),
    (28, MIRROR),
], left=False)

# --- Getting off the line -----------------------------------------------------------------------------------------

LOW = pose(pelvis=(.0, -.035, -.235), pelvis_pitch=14, chest_pitch=32, head_pitch=-8, hand_L=(.215, -.330, 1.080), hand_R=(-.205, -.350, 1.090), elbows=DOWN, palms=PUSH,
           foot_L=(.200, -.090, 0, 3), foot_R=(-.200, .120, 0, 12))
OFF_R = run("R", 1.1, pelvis=(.0, -.065, -.185), pelvis_pitch=11, chest_pitch=30, chest_yaw=13, head_pitch=-9, head_yaw=-9)
OFF_L = run("L", 1.1, pelvis=(.0, -.065, -.195), pelvis_pitch=11, chest_pitch=31, chest_yaw=-13, head_pitch=-9, head_yaw=9)
clip("WRReleaseSpeed", 40, {"Punch": 6, "Drive": 16, "Clear": 28}, [
    (0, over(LOW, hand_L=(.240, .060, .980), hand_R=(-.060, -.420, .900), chest_pitch=38)),
    (6, run("L", 1.2, pelvis=(.0, -.110, -.245), pelvis_pitch=17, chest_pitch=42, chest_yaw=-16, head_pitch=-14, head_yaw=10)),
    # Shoulder turned so there is less of him to hit.
    (16, run("R", 1.2, pelvis=(.0, -.090, -.215), pelvis_pitch=14, pelvis_yaw=8, chest_pitch=36, chest_yaw=27, chest_bank=-4, head_pitch=-11, head_yaw=-22)),
    (28, OFF_L),
    (40, over(RUN_R, chest_pitch=20)),
])
# Off the line to his right: a jab the other way that is over before it is believed.
for name, jab, lean, drop in (("WRReleaseInside", 12, 9, -.270), ("WRReleaseOutside", 20, 13, -.245)):
    clip(name, 42, {"Jab": 5, "Drive": 13, "Clear": 27}, [
        (0, LOW),
        (5, over(LOW, pelvis=(.045, -.040, drop), pelvis_bank=-4, chest_yaw=jab, chest_bank=-lean * .6, head_yaw=jab * .8, hand_L=(.300, -.280, 1.080),
                 hand_R=(-.120, -.400, 1.110))),
        (13, over(run("L", 1.0, pelvis=(-.045, -.075, drop + .015), pelvis_pitch=14, pelvis_yaw=-14, pelvis_bank=5, chest_pitch=33, chest_yaw=-24, chest_bank=lean,
                      head_yaw=-14 if name.endswith("Inside") else 4, head_pitch=-9), hand_L=(.030, -.560, 1.190))),
        (27, OFF_R),
        (42, over(RUN_L, chest_pitch=20)),
    ])
clip("WRReleaseFootFire", 46, {"Sink": 4, "Chop": 8, "Commit": 18, "Clear": 32}, [
    (0, LOW),
    (4, over(LOW, pelvis=(.0, -.030, -.290), pelvis_pitch=17, chest_pitch=31)),
    (8, over(LOW, pelvis=(.030, -.035, -.270), pelvis_yaw=8, pelvis_bank=-3, chest_yaw=-11, chest_bank=-3, head_yaw=9, hand_L=(.170, -.430, 1.160), hand_R=(-.250, -.230, 1.020))),
    (13, over(LOW, pelvis=(-.030, -.040, -.285), pelvis_yaw=-8, pelvis_bank=3, chest_yaw=11, chest_bank=3, head_yaw=-9, hand_L=(.250, -.230, 1.020), hand_R=(-.170, -.430, 1.160))),
    (18, over(LOW, pelvis=(.040, -.040, -.300), pelvis_yaw=5, pelvis_bank=-5, chest_yaw=14, chest_bank=-7, head_yaw=12, hand_L=(.310, -.270, 1.050), hand_R=(-.120, -.420, 1.150))),
    (24, over(run("L", 1.1, pelvis=(-.050, -.090, -.255), pelvis_pitch=15, pelvis_yaw=-14, pelvis_bank=5, chest_pitch=36, chest_yaw=-26, chest_bank=9, head_yaw=-8, head_pitch=-10),
              hand_L=(.020, -.590, 1.180))),
    (34, OFF_R),
    (46, over(RUN_L, chest_pitch=20)),
])
clip("WRReleaseSplit", 38, {"Split": 6, "Commit": 11, "Clear": 25}, [
    (0, LOW),
    (6, over(LOW, pelvis=(.0, .010, -.315), pelvis_pitch=15, chest_pitch=27, head_pitch=-9, foot_L=(.340, -.030, 0, 0), foot_R=(-.340, .050, 0, 0),
             hand_L=(.330, -.320, 1.050), hand_R=(-.330, -.310, 1.040), elbows=WIDE)),
    (12, over(run("L", 1.0, pelvis=(-.050, -.080, -.275), pelvis_pitch=15, pelvis_yaw=-12, pelvis_bank=5, chest_pitch=35, chest_yaw=-21, chest_bank=8, head_yaw=-9,
                  head_pitch=-10), hand_L=(.040, -.570, 1.170))),
    (25, OFF_R),
    (38, over(RUN_L, chest_pitch=20)),
])
clip("WRReleaseHesitation", 46, {"Start": 5, "Hold": 13, "Commit": 21, "Clear": 34}, [
    (0, run("L", .8, pelvis=(.0, -.070, -.230), pelvis_pitch=15, chest_pitch=36, chest_yaw=-10, head_pitch=-10)),
    # Up tall as if he were done, eyes back to the ball, and then gone.
    (8, over(LOW, pelvis=(.0, .030, -.190), pelvis_pitch=5, chest_pitch=16, chest_yaw=-6, head_yaw=-18, head_pitch=-2, hand_L=(.280, -.300, 1.130), hand_R=(-.280, -.270, 1.110),
             elbows=WIDE)),
    (15, over(LOW, pelvis=(.010, .030, -.215), pelvis_pitch=7, chest_pitch=17, chest_yaw=-3, head_yaw=-14, hand_L=(.260, -.300, 1.090), hand_R=(-.250, -.290, 1.080), elbows=WIDE)),
    (22, run("L", 1.2, pelvis=(.0, -.110, -.255), pelvis_pitch=18, chest_pitch=43, chest_yaw=-17, head_pitch=-14, head_yaw=10)),
    (34, OFF_R),
    (46, over(RUN_L, chest_pitch=19)),
])
clip("WRReleaseDiamond", 52, {"Threaten": 6, "Plant": 17, "Commit": 23, "Clear": 38}, [
    # Two full steps to his left with his eyes there, the corner's hips turn, and he comes back underneath.
    (0, LOW),
    (6, over(run("R", .8, pelvis=(.050, -.070, -.240), pelvis_pitch=13, pelvis_yaw=13, chest_pitch=30, chest_yaw=20, chest_bank=-7, head_yaw=16, head_pitch=-7))),
    (12, over(run("L", .8, pelvis=(.055, -.060, -.245), pelvis_pitch=12, pelvis_yaw=10, chest_pitch=28, chest_yaw=2, chest_bank=-7, head_yaw=18, head_pitch=-7))),
    (17, over(LOW, pelvis=(.075, -.020, -.310), pelvis_yaw=8, pelvis_bank=-8, chest_pitch=28, chest_yaw=17, chest_bank=-9, head_yaw=2, hand_L=(.410, -.230, 1.060),
              hand_R=(-.120, -.410, 1.130), elbows=WIDE)),
    (24, over(run("L", 1.1, pelvis=(-.050, -.080, -.265), pelvis_pitch=15, pelvis_yaw=-20, pelvis_bank=7, chest_pitch=35, chest_yaw=-33, chest_bank=12, head_yaw=-14, head_pitch=-9),
              hand_L=(-.010, -.590, 1.180))),
    (38, OFF_R),
    (52, over(RUN_L, chest_pitch=19)),
])
SWIPED = over(LOW, pelvis=(-.030, -.070, -.235), chest_pitch=30, chest_yaw=-24, chest_bank=6, head_yaw=4, hand_L=(-.080, -.560, 1.080), hand_R=(-.350, -.250, 1.080), elbows=OUT)
sided("WRReleaseSwipeRight", 38, {"Meet": 8, "Clear": 14}, [
    (0, LOW),
    # Near hand across and down on the wrist, and the shoulders go through where the arm was.
    (8, over(LOW, chest_yaw=10, hand_L=(.170, -.520, 1.360), hand_R=(-.200, -.400, 1.200), elbows=OUT)),
    (14, SWIPED),
    (24, over(OFF_R, chest_yaw=2, chest_bank=5)),
    (38, over(RUN_L, chest_pitch=20)),
])
sided("WRReleaseSwimRight", 42, {"Slap": 7, "Over": 14, "Clear": 23}, [
    (0, LOW),
    (7, over(LOW, chest_yaw=18, hand_R=(.040, -.560, 1.230), hand_L=(.320, -.200, 1.330), elbows=((.80, .1, .1), (-.62, -.1, -.7)))),
    (14, over(LOW, pelvis=(-.040, -.090, -.150), pelvis_yaw=-9, pelvis_pitch=8, chest_pitch=16, chest_yaw=-12, chest_bank=-10, head_yaw=-6, hand_L=(.170, -.390, 1.930),
              hand_R=(-.110, -.450, 1.150), elbows=((.70, -.20, .60), (-.62, .0, -.7)))),
    (22, over(LOW, pelvis=(-.040, -.120, -.190), pelvis_yaw=-24, chest_pitch=28, chest_yaw=-46, chest_bank=-3, head_yaw=2, hand_L=(.080, -.650, 1.260), hand_R=(-.400, -.010, 1.070),
              elbows=((.55, -.50, .20), (-.6, .3, -.7)))),
    (31, over(OFF_R, chest_yaw=0)),
    (42, over(RUN_L, chest_pitch=20)),
])
sided("WRReleaseRipRight", 42, {"Dip": 7, "Under": 13, "Clear": 23}, [
    (0, LOW),
    (7, over(LOW, pelvis=(-.010, -.050, -.310), pelvis_pitch=20, chest_pitch=39, chest_yaw=17, chest_bank=10, hand_L=(.320, -.080, .880), hand_R=(-.070, -.500, 1.150), elbows=OUT)),
    (13, over(LOW, pelvis=(-.020, -.110, -.300), pelvis_yaw=-10, pelvis_pitch=19, chest_pitch=39, chest_yaw=-20, chest_bank=14, hand_L=(.110, -.560, 1.030), hand_R=(-.350, -.260, 1.070),
              elbows=OUT)),
    (21, over(LOW, pelvis=(-.010, -.120, -.210), pelvis_yaw=-20, chest_pitch=24, chest_yaw=-42, chest_bank=4, head_yaw=2, hand_L=(.110, -.540, 1.610), hand_R=(-.400, -.060, 1.060),
              elbows=((.55, -.40, .40), (-.62, .2, -.7)))),
    (31, over(OFF_R, chest_yaw=0, hand_L=(.300, -.180, 1.240))),
    (42, over(RUN_L, chest_pitch=20)),
])
clip("WRReleasePower", 44, {"Brace": 7, "Clear": 17, "Through": 28}, [
    (0, LOW),
    (7, over(LOW, pelvis=(.0, -.085, -.300), pelvis_pitch=23, chest_pitch=40, head_pitch=-10, hand_L=(.150, -.440, 1.060), hand_R=(-.150, -.450, 1.050))),
    (13, over(LOW, pelvis=(.0, -.130, -.260), pelvis_pitch=20, chest_pitch=34, hand_L=(.120, -.640, 1.170), hand_R=(-.120, -.650, 1.160))),
    # Both hands up through his arms and out.
    (19, over(LOW, pelvis=(-.010, -.120, -.215), pelvis_pitch=15, chest_pitch=27, chest_yaw=-9, hand_L=(.360, -.540, 1.340), hand_R=(-.370, -.520, 1.320), elbows=WIDE)),
    (30, OFF_R),
    (44, over(RUN_L, chest_pitch=22)),
])
clip("WRReleaseDoubleMove", 56, {"One": 5, "Two": 13, "Commit": 22, "Clear": 38}, [
    (0, LOW),
    (5, over(LOW, pelvis=(-.040, -.050, -.260), pelvis_bank=4, chest_yaw=-16, chest_bank=6, head_yaw=-13, hand_L=(.130, -.430, 1.140), hand_R=(-.290, -.260, 1.050))),
    (13, over(LOW, pelvis=(.065, -.045, -.285), pelvis_bank=-7, pelvis_yaw=9, chest_yaw=21, chest_bank=-9, head_yaw=17, hand_L=(.360, -.240, 1.060), hand_R=(-.100, -.440, 1.140),
              elbows=WIDE)),
    (23, over(run("L", 1.1, pelvis=(-.055, -.085, -.260), pelvis_pitch=15, pelvis_yaw=-17, pelvis_bank=6, chest_pitch=35, chest_yaw=-29, chest_bank=10, head_yaw=-11, head_pitch=-9),
              hand_L=(.010, -.590, 1.190))),
    (39, OFF_R),
    (56, over(RUN_L, chest_pitch=19)),
])
# There was a hand coming and he is not where it is: ribs in, near shoulder back.
clip("WRReleaseAvoid", 36, {"Slip": 8, "Clear": 20}, [
    (0, LOW),
    (8, over(LOW, pelvis=(-.070, -.030, -.250), pelvis_yaw=9, pelvis_bank=6, chest_pitch=25, chest_yaw=36, chest_bank=11, head_yaw=-22, hand_L=(.330, -.060, 1.120),
             hand_R=(-.200, -.420, 1.160), elbows=WIDE)),
    (20, over(OFF_L, chest_yaw=-6, chest_bank=5)),
    (36, over(RUN_R, chest_pitch=20)),
])
clip("WRReleaseRecover", 36, {"Gather": 8, "Go": 18}, [
    (0, over(LOW, pelvis=(.040, .040, -.220), pelvis_pitch=2, chest_pitch=12, chest_yaw=16, chest_bank=-8, hand_L=(.400, -.220, 1.120), hand_R=(-.330, -.260, 1.150), elbows=WIDE)),
    (9, over(LOW, pelvis=(.010, -.030, -.310), pelvis_pitch=18, chest_pitch=33, chest_yaw=6, hand_L=(.300, -.280, 1.030), hand_R=(-.260, -.310, 1.060))),
    (19, OFF_L),
    (36, over(RUN_R, chest_pitch=20)),
])
# Hit and turned: the shoulder that was going first goes back, the arms fly out, and he staggers for his feet.
clip("WRReleaseDisrupted", 46, {"Hit": 4, "Stagger": 13, "Gather": 25}, [
    (0, LOW),
    (4, over(LOW, pelvis=(.030, .060, -.200), pelvis_pitch=0, chest_pitch=9, chest_yaw=24, chest_bank=-9, head_pitch=6, hand_L=(.330, -.390, 1.240), hand_R=(-.380, -.310, 1.230),
             elbows=WIDE)),
    (13, over(LOW, pelvis=(.080, .100, -.270), pelvis_pitch=1, pelvis_yaw=12, pelvis_bank=-6, chest_pitch=14, chest_yaw=30, chest_bank=-13, head_yaw=-20,
              hand_L=(.520, -.150, 1.120), hand_R=(-.330, -.330, 1.180), elbows=WIDE)),
    (25, over(LOW, pelvis=(.020, .0, -.300), pelvis_pitch=15, chest_pitch=30, chest_yaw=8, chest_bank=-3, hand_L=(.330, -.270, 1.040), hand_R=(-.270, -.320, 1.060))),
    (36, over(OFF_L, chest_pitch=33)),
    (46, over(RUN_R, chest_pitch=22)),
])

# --- The two of them ----------------------------------------------------------------------------------------------

GRAB = over(LONG, **INSIDE)
HIT = over(LOW, pelvis=(.0, .010, -.225), pelvis_pitch=6, chest_pitch=19, head_pitch=0)
TURNED = over(MIRROR, pelvis=(.050, -.010, -.285), pelvis_yaw=26, chest_pitch=25, chest_yaw=38, chest_bank=-7, head_yaw=30, hand_L=(.430, -.300, 1.120), hand_R=(.030, -.460, 1.130),
              elbows=WIDE)
CHASE = run("R", 1.1, pelvis=(.0, -.060, -.200), pelvis_pitch=12, pelvis_yaw=10, chest_pitch=29, chest_yaw=16, head_yaw=20, head_pitch=-6)
PRESS_MARKS = {"Contact": 8, "Clear": 24}


def press(name, beats, frames=48, marks=PRESS_MARKS):
    duet(name + "Defender", name + "Receiver", frames, marks, beats)


# He is running by it: the hands land late, on a shoulder that is turning away, and slide off the back.
press("PressJamVsSpeedRelease", [
    (0, MIRROR, OFF_L, 1.20, .10),
    (8, over(GRAB, chest_yaw=12, hand_L=On("Chest", -1), hand_R=On("Chest", 1)), over(OFF_R, chest_yaw=20, chest_pitch=26), .86, .20),
    (15, over(LONG, pelvis=(.040, -.060, -.260), pelvis_yaw=12, chest_yaw=30, head_yaw=14, hand_L=On("Shoulder", -1), hand_R=On("Shoulder", 1), elbows=OUT),
         over(OFF_L, pelvis=(-.020, -.080, -.220), chest_pitch=34, chest_yaw=22, chest_bank=-3, head_yaw=-18, hand_L=(.200, -.420, 1.200), hand_R=(-.330, -.060, 1.040)), .66, .42),
    (24, TURNED, over(OFF_R, chest_pitch=29), .30, .72),
    (36, CHASE, OFF_L, -.30, .80),
    (48, over(RUN_L, chest_pitch=19, head_yaw=16), RUN_R, -.6, .8),
])
# Feet first: he makes the jam wait, takes it square, and leaves on the second beat.
press("PressJamVsFootFire", [
    (0, over(MIRROR, pelvis=(.0, .010, -.280)), over(LOW, pelvis=(.030, -.035, -.285), chest_yaw=-10, head_yaw=8), 1.05, .0),
    (8, GRAB, over(HIT, pelvis=(-.020, -.010, -.270), chest_yaw=9, hand_L=(.230, -.300, 1.140), hand_R=(-.200, -.360, 1.160)), .86, .02),
    (15, over(GRAB, pelvis=(.030, -.080, -.250), chest_yaw=9, elbows=OUT),
         over(LOW, pelvis=(.040, -.040, -.300), pelvis_bank=-5, chest_yaw=16, chest_bank=-8, head_yaw=12, hand_L=(.300, -.330, 1.180), hand_R=(-.170, -.430, 1.200), elbows=OUT), .82, .08),
    (24, over(TURNED, pelvis=(-.020, -.030, -.290), chest_yaw=20, head_yaw=26),
         over(OFF_L, pelvis=(-.050, -.090, -.250), pelvis_yaw=-14, chest_yaw=-26, chest_bank=9, hand_L=(.020, -.570, 1.180)), .60, .50),
    (36, CHASE, OFF_R, -.10, .76),
    (48, over(RUN_L, chest_pitch=19, head_yaw=16), RUN_L, -.5, .8),
])
# Down on the wrist: the defender's near arm is gone and his shoulder follows it.
press("PressJamVsSwipe", [
    (0, MIRROR, LOW, 1.05, .0),
    (8, GRAB, over(HIT, chest_yaw=9, hand_L=(.230, -.400, 1.330), hand_R=(-.230, -.380, 1.260), elbows=OUT), .86, .04),
    (15, over(LONG, pelvis=(.030, -.120, -.265), pelvis_pitch=20, chest_pitch=33, chest_yaw=-10, chest_bank=-9, head_yaw=14, hand_L=(.330, -.560, .960), hand_R=On("Shoulder", 1), elbows=OUT),
         over(SWIPED, hand_L=(-.030, -.520, 1.120)), .76, .24),
    (24, over(TURNED, chest_pitch=30, hand_L=(.460, -.200, 1.000)), over(OFF_R, chest_yaw=-6, chest_bank=6), .46, .60),
    (36, CHASE, OFF_L, -.10, .76),
    (48, over(RUN_L, chest_pitch=19, head_yaw=16), RUN_R, -.5, .8),
])
# Over the top: his arm is pinned under the receiver's, and the receiver is suddenly level with him.
press("PressJamVsSwim", [
    (0, MIRROR, LOW, 1.05, .0),
    (8, GRAB, over(HIT, chest_yaw=17, hand_R=(.040, -.520, 1.240), hand_L=(.320, -.220, 1.380), elbows=((.80, .1, .1), (-.62, -.1, -.7))), .86, .06),
    (15, over(LONG, pelvis=(.020, -.090, -.260), chest_pitch=29, chest_yaw=8, chest_bank=-6, head_yaw=16, head_pitch=-14, hand_L=(.220, -.600, 1.080), hand_R=On("Ribs", 1), elbows=OUT),
         over(LOW, pelvis=(-.040, -.100, -.150), pelvis_yaw=-10, pelvis_pitch=8, chest_pitch=16, chest_yaw=-14, chest_bank=-10, hand_L=(.170, -.400, 1.930), hand_R=(-.160, -.420, 1.140),
              elbows=((.70, -.20, .60), (-.62, .0, -.7))), .70, .30),
    (24, over(TURNED, chest_yaw=30, hand_L=(.380, -.330, 1.020)),
         over(LOW, pelvis=(-.040, -.120, -.190), pelvis_yaw=-24, chest_pitch=28, chest_yaw=-46, hand_L=(.080, -.640, 1.240), hand_R=(-.400, -.010, 1.070), elbows=OUT), .36, .62),
    (36, CHASE, OFF_R, -.14, .76),
    (48, over(RUN_L, chest_pitch=19, head_yaw=16), RUN_L, -.5, .8),
])
# Underneath: the defender's arm rides up off him and his chest is opened with it.
press("PressJamVsRip", [
    (0, MIRROR, LOW, 1.05, .0),
    (8, GRAB, over(LOW, pelvis=(-.010, -.040, -.310), pelvis_pitch=20, chest_pitch=37, chest_yaw=16, chest_bank=10, hand_L=(.310, -.120, .900), hand_R=(-.090, -.480, 1.150), elbows=OUT), .86, .05),
    (15, over(LONG, pelvis=(.020, -.070, -.235), chest_pitch=19, chest_yaw=6, head_yaw=14, hand_L=(.280, -.560, 1.420), hand_R=On("Shoulder", 1), elbows=OUT),
         over(LOW, pelvis=(-.020, -.110, -.290), pelvis_yaw=-12, pelvis_pitch=18, chest_pitch=37, chest_yaw=-22, chest_bank=13, hand_L=(.110, -.560, 1.080), hand_R=(-.350, -.240, 1.070), elbows=OUT),
         .72, .28),
    (24, over(TURNED, pelvis=(.040, .020, -.260), chest_pitch=13, chest_bank=-9, hand_L=(.440, -.360, 1.480)),
         over(LOW, pelvis=(-.010, -.120, -.200), pelvis_yaw=-20, chest_pitch=24, chest_yaw=-42, hand_L=(.120, -.520, 1.600), hand_R=(-.400, -.060, 1.060), elbows=((.55, -.40, .40), (-.62, .2, -.7))),
         .40, .58),
    (36, CHASE, over(OFF_R, hand_L=(.300, -.180, 1.240)), -.12, .76),
    (48, over(RUN_L, chest_pitch=19, head_yaw=16), RUN_L, -.5, .8),
])
# Through him, or trying: pads under pads until the arms give.
press("PressJamVsPowerRelease", [
    (0, MIRROR, over(LOW, pelvis=(.0, -.070, -.290), pelvis_pitch=21, chest_pitch=38), 1.05, .0),
    (8, GRAB, over(LOW, pelvis=(.0, -.080, -.290), pelvis_pitch=21, chest_pitch=36, **UNDER), .84, .0),
    (16, over(GRAB, pelvis=(.0, .010, -.300), pelvis_pitch=6, chest_pitch=15, elbows=OUT), over(LOW, pelvis=(.0, -.140, -.260), pelvis_pitch=20, chest_pitch=33, **INSIDE), .78, .02),
    (26, over(MIRROR, pelvis=(.0, .090, -.270), pelvis_pitch=0, chest_pitch=9, chest_yaw=14, head_pitch=2, hand_L=(.420, -.380, 1.290), hand_R=On("Shoulder", 1), elbows=WIDE),
         over(LOW, pelvis=(-.020, -.120, -.215), pelvis_pitch=15, chest_pitch=27, chest_yaw=-12, hand_L=(.250, -.560, 1.320), hand_R=(-.370, -.480, 1.300), elbows=WIDE), .68, .30),
    (38, over(CHASE, head_yaw=26), OFF_R, .10, .70),
    (48, over(RUN_L, chest_pitch=19, head_yaw=16), RUN_L, -.3, .8),
], marks={"Contact": 8, "Clear": 26})

# The end of it, from the hands on.  He was steered: turned off his line and made to start again inside.
press("PressSuccessfulRedirect", [
    (0, GRAB, HIT, .86, .04),
    (9, over(GRAB, pelvis=(.030, -.120, -.240), pelvis_yaw=-6, chest_yaw=-20, chest_bank=4),
        over(HIT, pelvis=(.060, .060, -.220), pelvis_yaw=10, chest_yaw=20, chest_bank=-10, head_yaw=-12, hand_L=(.370, -.300, 1.170), hand_R=(-.250, -.420, 1.230), elbows=WIDE), .84, -.12),
    (18, over(GRAB, pelvis=(-.050, -.090, -.270), pelvis_yaw=-10, chest_yaw=-30, chest_bank=6, hand_R=(-.330, -.480, 1.170)),
         over(HIT, pelvis=(.090, .070, -.280), pelvis_yaw=14, pelvis_bank=-6, chest_pitch=22, chest_yaw=28, chest_bank=-13, head_yaw=-20, hand_L=(.500, -.170, 1.090), hand_R=(-.270, -.390, 1.160),
              elbows=WIDE), .90, -.32),
    (29, over(SLIDE, chest_yaw=-8), over(LOW, pelvis=(.020, -.020, -.300), chest_yaw=10, head_yaw=-10), 1.05, -.36),
    (44, MIRROR, over(OFF_L, chest_pitch=28), 1.1, -.4),
], frames=44, marks={"Contact": 1, "Turn": 14, "Clear": 24})
press("PressReceiverCleanWin", [
    (0, over(GRAB, chest_yaw=6), over(LOW, chest_yaw=-8, hand_L=(.090, -.500, 1.180), elbows=OUT), .80, .16),
    (8, over(TURNED, pelvis=(.020, -.120, -.280), chest_pitch=36, chest_yaw=16, hand_L=(.400, -.520, 1.020), hand_R=On("Shoulder", 1)),
        over(OFF_L, pelvis=(-.040, -.100, -.225), pelvis_yaw=-12, chest_yaw=-28, chest_bank=8), .50, .52),
    # Behind him already: the head has to go round before the hips can.
    (18, over(TURNED, pelvis=(.070, .0, -.320), pelvis_yaw=40, chest_yaw=62, chest_bank=-11, head_yaw=64, hand_L=(.480, -.020, 1.100), hand_R=(.200, -.460, 1.130)), OFF_R, -.10, .74),
    (30, over(CHASE, pelvis=(.0, -.090, -.215), chest_pitch=35), OFF_L, -.60, .70),
    (46, over(RUN_L, chest_pitch=22, head_yaw=10), RUN_R, -.9, .7),
], frames=46, marks={"Contact": 1, "Clear": 10})
press("PressDefenderCleanWin", [
    (0, GRAB, HIT, .86, .0),
    # Locked out: hips through, and the receiver goes over his heels.
    (8, over(GRAB, pelvis=(.0, -.170, -.200), pelvis_pitch=13, chest_pitch=20, hand_L=On("Chest", -1), hand_R=On("Chest", 1)),
        over(HIT, pelvis=(.0, .130, -.190), pelvis_pitch=-7, chest_pitch=-2, head_pitch=10, hand_L=(.380, -.360, 1.260), hand_R=(-.370, -.350, 1.250), elbows=WIDE), .92, .0),
    (18, over(LONG, pelvis=(.0, -.130, -.235), hand_L=(.150, -.700, 1.230), hand_R=(-.150, -.690, 1.210)),
         over(HIT, pelvis=(.040, .170, -.260), pelvis_pitch=-4, chest_pitch=8, chest_yaw=18, chest_bank=-9, head_pitch=2, hand_L=(.520, -.120, 1.170), hand_R=(-.420, -.200, 1.200), elbows=WIDE),
         1.05, -.06),
    (31, over(MIRROR, pelvis=(.0, -.020, -.270)), over(LOW, pelvis=(.010, .0, -.310), chest_pitch=30, chest_yaw=7, hand_L=(.320, -.260, 1.040), hand_R=(-.280, -.300, 1.050)), 1.20, -.08),
    (46, MIRROR, over(LOW, pelvis=(.0, -.050, -.250)), 1.2, 0),
], frames=46, marks={"Contact": 1, "Rock": 10, "Clear": 24})
# Nobody has it: hands on, off, on again, both of them working their feet.
press("PressNeutralHandFight", [
    (0, GRAB, over(HIT, hand_L=(.230, -.420, 1.260), hand_R=(-.230, -.400, 1.240)), .86, .0),
    (7, over(GRAB, chest_yaw=-9, hand_R=(-.350, -.500, 1.110), elbows=OUT), over(LOW, chest_yaw=-12, hand_L=(.120, -.560, 1.190), hand_R=(-.260, -.330, 1.120), elbows=OUT), .86, .04),
    (15, over(GRAB, pelvis=(.010, -.080, -.270), chest_yaw=8), over(LOW, pelvis=(-.030, -.050, -.270), chest_yaw=9, chest_bank=5, hand_R=(-.130, -.560, 1.240), hand_L=(.280, -.320, 1.110), elbows=OUT),
         .84, .10),
    (23, over(GRAB, pelvis=(.030, -.060, -.260), chest_yaw=16, hand_L=(.360, -.470, 1.130), hand_R=On("Shoulder", 1), elbows=OUT),
         over(LOW, pelvis=(-.040, -.080, -.250), chest_yaw=-16, chest_bank=7, hand_L=(.060, -.560, 1.200), hand_R=(-.330, -.300, 1.110), elbows=OUT), .76, .26),
    (34, over(TURNED, chest_yaw=24), over(OFF_L, chest_yaw=-16), .50, .50),
    (46, over(CHASE, chest_pitch=24), RUN_R, .2, .7),
], frames=46, marks={"Contact": 1, "Clear": 28})
press("PressMissedJam", [
    (0, MIRROR, LOW, 1.05, .10),
    (8, over(LONG, pelvis=(.020, -.150, -.250), pelvis_pitch=21, chest_pitch=33, hand_L=(.060, -.830, 1.250), hand_R=(-.190, -.820, 1.220)),
        over(LOW, pelvis=(-.080, -.040, -.255), pelvis_bank=6, chest_pitch=25, chest_yaw=34, chest_bank=12, head_yaw=-20, hand_L=(.300, -.050, 1.110), hand_R=(-.220, -.400, 1.160), elbows=WIDE),
        .80, .46),
    (16, over(LONG, pelvis=(-.020, -.230, -.300), pelvis_pitch=29, chest_pitch=50, chest_yaw=14, chest_bank=-6, head_yaw=36, hand_L=(.200, -.860, .960), hand_R=(-.280, -.800, .940), elbows=OUT),
         over(OFF_L, chest_yaw=-8, chest_bank=6), .30, .78),
    (26, over(TURNED, pelvis=(.040, -.090, -.330), chest_pitch=35, chest_yaw=52, head_yaw=54), OFF_R, -.30, .80),
    (38, over(CHASE, pelvis=(.0, -.090, -.215), chest_pitch=36), OFF_L, -.8, .75),
    (52, over(RUN_L, chest_pitch=23, head_yaw=10), RUN_R, -1.1, .7),
], frames=52, marks={"Contact": 8, "Past": 16, "Clear": 20})
# Clean contact on a man in mid-step: he is knocked across himself and has to find his feet.
press("PressReceiverDisrupted", [
    (0, GRAB, over(HIT, chest_yaw=10), .86, .02),
    (7, over(GRAB, pelvis=(.0, -.140, -.220), chest_yaw=16),
        over(HIT, pelvis=(.050, .090, -.200), pelvis_pitch=-2, chest_pitch=6, chest_yaw=30, chest_bank=-11, head_pitch=5, hand_L=(.460, -.240, 1.240), hand_R=(-.280, -.430, 1.260), elbows=WIDE), .90, -.04),
    (16, over(LONG, pelvis=(-.030, -.080, -.255), chest_yaw=8, hand_L=(.180, -.620, 1.210), hand_R=(-.220, -.560, 1.180)),
         over(HIT, pelvis=(.110, .110, -.300), pelvis_yaw=16, pelvis_bank=-8, chest_pitch=20, chest_yaw=36, chest_bank=-17, head_yaw=-24, hand_L=(.580, -.080, 1.010), hand_R=(-.250, -.420, 1.180),
              elbows=WIDE), 1.02, -.20),
    (28, over(SLIDE, chest_yaw=-4), over(LOW, pelvis=(.030, .0, -.320), pelvis_pitch=18, chest_pitch=35, chest_yaw=9, hand_L=(.350, -.260, 1.000), hand_R=(-.270, -.320, 1.050)), 1.15, -.26),
    (46, MIRROR, over(OFF_L, chest_pitch=30), 1.2, -.3),
], frames=46, marks={"Contact": 1, "Stagger": 13, "Clear": 24})

# --- Running the stem ---------------------------------------------------------------------------------------------

# Selling the go: long arms, chin still, chest over his knees.
clip("WRStemVertical", 44, {"Drive": 8}, [
    (0, RUN_L),
    (8, run("R", 1.15, pelvis=(.0, -.035, -.145), pelvis_pitch=8, chest_pitch=22, chest_yaw=11, head_pitch=-5, head_yaw=-9)),
    (19, run("L", 1.2, pelvis=(.0, -.040, -.140), pelvis_pitch=9, chest_pitch=24, chest_yaw=-12, head_pitch=-6, head_yaw=10)),
    (31, run("R", 1.15, pelvis=(.0, -.030, -.135), pelvis_pitch=8, chest_pitch=20, chest_yaw=11, head_pitch=-4, head_yaw=-9)),
    (44, RUN_L),
])
clip("WRStemInside", 34, {"Bend": 12}, [
    (0, RUN_L),
    (12, run("R", pelvis=(-.015, -.030, -.165), pelvis_pitch=8, pelvis_yaw=-5, chest_pitch=20, chest_yaw=0, chest_bank=8, head_yaw=-10, head_pitch=-4)),
    (23, run("L", pelvis=(-.010, -.030, -.150), pelvis_pitch=7, pelvis_yaw=-3, chest_pitch=18, chest_yaw=-13, chest_bank=5, head_yaw=0)),
    (34, RUN_R),
])
# Widening, with his eyes still straight up the field.
clip("WRStemOutside", 34, {"Bend": 12}, [
    (0, RUN_L),
    (12, run("R", pelvis=(-.020, -.025, -.155), pelvis_pitch=6, pelvis_yaw=-9, chest_pitch=16, chest_yaw=6, chest_bank=5, head_yaw=9, head_pitch=-3)),
    (23, run("L", pelvis=(-.012, -.025, -.145), pelvis_pitch=6, pelvis_yaw=-5, chest_pitch=16, chest_yaw=-9, chest_bank=3, head_yaw=11)),
    (34, RUN_R),
])
clip("WRStemAttackLeverage", 40, {"Attack": 10, "Square": 24}, [
    # Straight at the shoulder the corner is protecting, until he has to turn.
    (0, RUN_L),
    (10, run("R", 1.15, pelvis=(-.020, -.050, -.180), pelvis_pitch=11, pelvis_yaw=-7, chest_pitch=27, chest_yaw=4, chest_bank=9, head_yaw=-9, head_pitch=-8)),
    (18, run("L", 1.1, pelvis=(-.015, -.050, -.185), pelvis_pitch=11, pelvis_yaw=-6, chest_pitch=27, chest_yaw=-18, chest_bank=8, head_yaw=6, head_pitch=-8)),
    (27, run("R", pelvis=(.0, -.035, -.160), pelvis_pitch=8, chest_pitch=20, chest_yaw=11, head_yaw=-9, head_pitch=-5)),
    (40, RUN_L),
])
# Beaten him and now getting in front of him: the near arm feels for him, the hips slide over.
clip("WRStemStackDefender", 42, {"Feel": 10, "Over": 22}, [
    (0, RUN_L),
    (10, over(run("L", pelvis=(-.010, -.040, -.160), pelvis_pitch=9, pelvis_yaw=-6, chest_pitch=22, chest_yaw=-8, chest_bank=7, head_yaw=-24, head_pitch=-3),
              hand_R=(-.440, -.020, 1.080), elbows=((.58, .10, -.81), (-.80, .30, -.52)))),
    (22, run("R", 1.1, pelvis=(-.015, -.045, -.150), pelvis_pitch=9, pelvis_yaw=-4, chest_pitch=22, chest_yaw=6, chest_bank=5, head_yaw=-4, head_pitch=-5)),
    (42, RUN_L),
])
# Throttled down without looking like it: taller, shorter arms, ready to go either way.
clip("WRStemThrottle", 40, {"Ease": 9, "Ready": 24}, [
    (0, RUN_L),
    (9, run("R", .6, pelvis=(.0, .005, -.165), pelvis_pitch=4, chest_pitch=12, chest_yaw=6, head_pitch=-1)),
    (18, run("L", .55, pelvis=(.0, .010, -.185), pelvis_pitch=5, chest_pitch=13, chest_yaw=-6, head_pitch=-2)),
    (28, run("R", .6, pelvis=(.0, .0, -.190), pelvis_pitch=6, chest_pitch=16, chest_yaw=6, head_pitch=-3)),
    (40, RUN_L),
])
# Leaning on him: the shoulder nearest him does the work and he never looks at it.
clip("WRStemLean", 38, {"Lean": 11, "Off": 25}, [
    (0, RUN_L),
    (11, over(run("R", pelvis=(-.035, -.030, -.165), pelvis_pitch=8, pelvis_bank=5, chest_pitch=20, chest_yaw=4, chest_bank=14, head_bank=-7, head_yaw=-3, head_pitch=-4),
              hand_R=(-.330, -.330, 1.150), elbows=((.44, .62, -.65), (-.80, -.10, -.55)))),
    (24, over(run("L", pelvis=(-.030, -.030, -.160), pelvis_pitch=8, pelvis_bank=4, chest_pitch=19, chest_yaw=-10, chest_bank=11, head_bank=-5, head_yaw=6, head_pitch=-4),
              hand_R=(-.400, -.120, 1.090), elbows=((.58, .10, -.81), (-.80, .20, -.55)))),
    (38, RUN_R),
])
clip("WRStemShoulderFake", 28, {"Sell": 8, "Back": 17}, [
    (0, RUN_L),
    (8, over(run("R", .8, pelvis=(-.030, -.020, -.190), pelvis_pitch=7, pelvis_bank=4, chest_pitch=22, chest_yaw=-17, chest_bank=13, head_yaw=-12, head_pitch=-4),
             hand_L=(.110, -.430, 1.190))),
    (17, run("L", pelvis=(.020, -.030, -.170), pelvis_pitch=8, chest_pitch=20, chest_yaw=-4, chest_bank=-6, head_yaw=6, head_pitch=-4)),
    (28, RUN_R),
])
# Only the helmet goes, as if the ball were coming.
clip("WRStemHeadFake", 26, {"Look": 8, "Back": 16}, [
    (0, RUN_L),
    (8, run("R", .85, pelvis=(.0, -.010, -.160), pelvis_pitch=5, chest_pitch=13, chest_yaw=-3, head_yaw=-52, head_pitch=-6)),
    (14, run("L", .9, pelvis=(.0, -.020, -.155), pelvis_pitch=6, chest_pitch=15, chest_yaw=-11, head_yaw=-34, head_pitch=-5)),
    (26, RUN_R),
])
clip("WRStemReaccelerate", 40, {"Drop": 6, "Drive": 14, "Up": 28}, [
    (0, run("R", .6, pelvis=(.0, .0, -.185), pelvis_pitch=6, chest_pitch=15, chest_yaw=6, head_pitch=-2)),
    (6, run("L", 1.15, pelvis=(.0, -.070, -.215), pelvis_pitch=13, chest_pitch=34, chest_yaw=-15, head_pitch=-11, head_yaw=10)),
    (15, run("R", 1.2, pelvis=(.0, -.070, -.190), pelvis_pitch=12, chest_pitch=31, chest_yaw=15, head_pitch=-10, head_yaw=-11)),
    (27, run("L", 1.1, pelvis=(.0, -.045, -.150), pelvis_pitch=9, chest_pitch=23, chest_yaw=-12, head_pitch=-6, head_yaw=9)),
    (40, RUN_R),
])

# --- The break ----------------------------------------------------------------------------------------------------
# ``Plant`` is the tick the turn starts: the client begins each of these that much before the receiver gets to his depth.


def broken(name, frames, marks, keys):
    clip(name, frames, marks, keys, left_name=right(name) if name.endswith("Right") else None)


# Rounded and never braked: he leans in and rolls over the outside foot.
broken("WRBreakSpeedOutRight", 38, {"Plant": 9, "Exit": 20, "Look": 28}, [
    (0, RUN_L),
    (5, run("R", pelvis=(-.005, -.020, -.170), pelvis_pitch=7, chest_pitch=18, chest_yaw=6, chest_bank=4, head_yaw=-6)),
    (11, over(run("L", 1.1, pelvis=(-.030, -.035, -.200), pelvis_pitch=9, pelvis_yaw=-14, pelvis_bank=7, chest_pitch=22, chest_yaw=-22, chest_bank=14, head_yaw=-18, head_pitch=-5),
              hand_L=(.030, -.530, 1.210))),
    (20, run("R", 1.1, pelvis=(-.015, -.045, -.180), pelvis_pitch=9, pelvis_yaw=-6, chest_pitch=23, chest_yaw=7, chest_bank=7, head_yaw=-14, head_pitch=-5)),
    (29, run("L", pelvis=(.0, -.030, -.145), pelvis_pitch=7, chest_pitch=17, chest_yaw=-3, head_yaw=38, head_pitch=-6)),
    (38, over(RUN_R, head_yaw=26)),
])
# Ninety degrees across the middle: chopped down, square through the turn, flat out of it.
broken("WRBreakSquareInRight", 46, {"Sink": 6, "Plant": 14, "Drive": 22, "Exit": 31}, [
    (0, RUN_L),
    (6, pose(pelvis=(.0, .015, -.205), pelvis_pitch=3, chest_pitch=14, chest_yaw=3, head_pitch=-1, hand_L=(.300, -.350, 1.150), hand_R=(-.310, -.240, 1.120), elbows=WIDE)),
    (14, pose(pelvis=(.045, .020, -.290), pelvis_pitch=6, pelvis_yaw=-5, pelvis_bank=5, chest_pitch=25, chest_yaw=10, chest_bank=4, head_yaw=-38, head_pitch=-6,
              hand_L=(.450, -.230, 1.060), hand_R=(-.270, -.390, 1.080), elbows=WIDE)),
    (22, over(run("L", 1.1, pelvis=(-.030, -.045, -.265), pelvis_pitch=12, pelvis_yaw=-24, pelvis_bank=6, chest_pitch=31, chest_yaw=-31, chest_bank=9, head_yaw=-20, head_pitch=-9),
              hand_L=(-.010, -.570, 1.170))),
    (31, run("R", 1.1, pelvis=(-.010, -.055, -.205), pelvis_pitch=11, pelvis_yaw=-8, chest_pitch=28, chest_yaw=13, head_yaw=-20, head_pitch=-7)),
    (46, over(RUN_L, chest_pitch=18, head_yaw=-24)),
])
# The same turn to the sideline: his back is to the ball in the plant, so the head has to whip round after it.
broken("WRBreakSquareOutRight", 48, {"Sink": 6, "Plant": 14, "Drive": 22, "Look": 32}, [
    (0, RUN_L),
    (6, pose(pelvis=(.0, .015, -.200), pelvis_pitch=3, chest_pitch=15, chest_yaw=-4, head_pitch=-1, head_yaw=7, hand_L=(.300, -.340, 1.160), hand_R=(-.320, -.230, 1.110), elbows=WIDE)),
    (14, pose(pelvis=(.050, .015, -.300), pelvis_pitch=7, pelvis_yaw=-3, pelvis_bank=6, chest_pitch=27, chest_yaw=17, chest_bank=5, head_yaw=-20, head_pitch=-7,
              hand_L=(.460, -.190, 1.050), hand_R=(-.230, -.420, 1.090), elbows=WIDE)),
    (22, over(run("L", 1.15, pelvis=(-.030, -.050, -.270), pelvis_pitch=12, pelvis_yaw=-26, pelvis_bank=6, chest_pitch=32, chest_yaw=-38, chest_bank=10, head_yaw=-6, head_pitch=-9),
              hand_L=(-.020, -.560, 1.160))),
    (32, run("R", 1.0, pelvis=(-.010, -.050, -.195), pelvis_pitch=10, pelvis_yaw=-8, chest_pitch=24, chest_yaw=22, head_yaw=50, head_pitch=-6)),
    (48, over(RUN_L, chest_yaw=0, head_yaw=40)),
])
# Three steps and one hard plant, low, chin already over the inside shoulder.
broken("WRBreakSlantRight", 34, {"Plant": 7, "Drive": 14, "Look": 22}, [
    (0, RUN_L),
    (7, pose(pelvis=(.040, -.010, -.260), pelvis_pitch=8, pelvis_bank=5, chest_pitch=25, chest_yaw=12, chest_bank=3, head_yaw=-32, head_pitch=-5, hand_L=(.410, -.220, 1.090),
             hand_R=(-.210, -.420, 1.140), elbows=WIDE)),
    (14, over(run("L", 1.1, pelvis=(-.025, -.060, -.235), pelvis_pitch=13, pelvis_yaw=-16, pelvis_bank=5, chest_pitch=30, chest_yaw=-24, chest_bank=8, head_yaw=-32, head_pitch=-7),
              hand_L=(.010, -.570, 1.200))),
    (22, pose(pelvis=(.0, -.050, -.185), pelvis_pitch=9, chest_pitch=20, chest_yaw=-10, head_yaw=-38, head_pitch=-4, hand_L=(.200, -.410, 1.230), hand_R=(-.220, -.390, 1.230), elbows=DOWN)),
    (34, over(RUN_R, head_yaw=-26)),
])
# Forty-five degrees at speed: a stick, a lean and a long look over the inside shoulder.
broken("WRBreakPostRight", 42, {"Plant": 9, "Drive": 17, "Look": 28}, [
    (0, RUN_L),
    (4, run("R", pelvis=(.010, -.020, -.165), pelvis_pitch=6, chest_pitch=17, chest_yaw=10, chest_bank=-6, head_yaw=9)),
    (10, over(run("R", .8, pelvis=(.030, -.015, -.220), pelvis_pitch=7, pelvis_bank=4, chest_pitch=21, chest_yaw=13, chest_bank=-2, head_yaw=-26, head_pitch=-4),
              hand_L=(.400, -.130, 1.120))),
    (17, over(run("L", 1.15, pelvis=(-.025, -.045, -.205), pelvis_pitch=10, pelvis_yaw=-13, pelvis_bank=5, chest_pitch=25, chest_yaw=-22, chest_bank=9, head_yaw=-16, head_pitch=-6),
              hand_L=(.020, -.550, 1.230))),
    (28, run("R", 1.1, pelvis=(-.005, -.035, -.150), pelvis_pitch=8, pelvis_yaw=-4, chest_pitch=19, chest_yaw=4, chest_bank=2, head_yaw=-46, head_pitch=-10)),
    (42, over(RUN_L, head_yaw=-30, head_pitch=-5)),
])
# Leans inside first; then the outside shoulder drops and he is looking over the other one.
broken("WRBreakCornerRight", 46, {"Lie": 5, "Plant": 12, "Drive": 20, "Look": 32}, [
    (0, RUN_L),
    (5, run("R", .9, pelvis=(.030, -.020, -.180), pelvis_pitch=7, pelvis_bank=-4, chest_pitch=19, chest_yaw=18, chest_bank=-11, head_yaw=22, head_pitch=-3)),
    (12, over(run("R", .8, pelvis=(.040, -.005, -.250), pelvis_pitch=7, pelvis_bank=5, chest_pitch=24, chest_yaw=15, chest_bank=0, head_yaw=-12, head_pitch=-5),
              hand_L=(.430, -.170, 1.080))),
    (20, over(run("L", 1.15, pelvis=(-.035, -.045, -.225), pelvis_pitch=11, pelvis_yaw=-18, pelvis_bank=7, chest_pitch=27, chest_yaw=-29, chest_bank=13, head_yaw=-8, head_pitch=-7),
              hand_L=(.0, -.560, 1.210))),
    (32, run("R", 1.1, pelvis=(-.010, -.030, -.155), pelvis_pitch=7, chest_pitch=16, chest_yaw=22, chest_bank=3, head_yaw=52, head_pitch=-12)),
    (46, over(RUN_L, chest_yaw=2, head_yaw=40, head_pitch=-8)),
])
# Three shorter and shorter steps, all the way down, round to the ball with the hands coming up.
clip("WRBreakCurl", 58, {"Brake": 7, "Plant": 19, "Turn": 28, "Show": 40}, [
    (0, RUN_L),
    (7, pose(pelvis=(.0, .030, -.195), pelvis_pitch=0, chest_pitch=9, chest_yaw=4, head_pitch=0, hand_L=(.330, -.380, 1.180), hand_R=(-.340, -.200, 1.130), elbows=WIDE)),
    (13, pose(pelvis=(.010, .035, -.240), pelvis_pitch=2, chest_pitch=15, chest_yaw=-5, head_pitch=-2, hand_L=(.330, -.240, 1.120), hand_R=(-.340, -.350, 1.110), elbows=WIDE)),
    (20, pose(pelvis=(.040, .030, -.310), pelvis_pitch=8, pelvis_bank=4, pelvis_yaw=-8, chest_pitch=27, chest_yaw=4, chest_bank=3, head_yaw=-46, head_pitch=-6,
              hand_L=(.420, -.260, 1.020), hand_R=(-.300, -.350, 1.040), elbows=WIDE)),
    (29, over(run("L", .9, pelvis=(-.010, -.020, -.270), pelvis_pitch=9, pelvis_yaw=-26, chest_pitch=27, chest_yaw=-34, chest_bank=5, head_yaw=-26, head_pitch=-6),
              hand_L=(.050, -.480, 1.180))),
    (41, pose(pelvis=(.0, -.050, -.220), pelvis_pitch=9, chest_pitch=21, head_pitch=-6, hand_L=(.130, -.430, 1.270), hand_R=(-.130, -.430, 1.270), elbows=DOWN, palms=UPRIGHT)),
    (58, over(RUN_R, chest_pitch=17)),
])
# Stops harder than a curl, comes back downhill to the sideline and beats the corner to the ball.
broken("WRBreakComebackRight", 56, {"Brake": 6, "Plant": 18, "Turn": 26, "Drive": 34}, [
    (0, RUN_L),
    (6, pose(pelvis=(.0, .045, -.200), pelvis_pitch=-2, chest_pitch=6, chest_yaw=5, head_pitch=1, head_yaw=4, hand_L=(.370, -.360, 1.180), hand_R=(-.370, -.190, 1.120), elbows=WIDE)),
    (18, pose(pelvis=(.055, .035, -.330), pelvis_pitch=9, pelvis_bank=5, pelvis_yaw=-6, chest_pitch=30, chest_yaw=14, chest_bank=5, head_yaw=-30, head_pitch=-8,
              hand_L=(.480, -.190, 1.000), hand_R=(-.280, -.390, 1.030), elbows=WIDE)),
    (26, over(run("L", 1.0, pelvis=(-.020, -.040, -.295), pelvis_pitch=13, pelvis_yaw=-32, pelvis_bank=5, chest_pitch=34, chest_yaw=-44, chest_bank=8, head_yaw=-30, head_pitch=-9),
              hand_L=(-.020, -.530, 1.130))),
    (35, run("R", 1.2, pelvis=(-.010, -.085, -.225), pelvis_pitch=14, pelvis_yaw=-9, chest_pitch=35, chest_yaw=15, head_yaw=-4, head_pitch=-11)),
    (56, over(RUN_L, chest_pitch=20)),
])
# Sits down in a hole and turns his numbers to the quarterback.
clip("WRBreakStop", 44, {"Brake": 5, "Plant": 12, "Show": 26}, [
    (0, RUN_L),
    (5, pose(pelvis=(.0, .035, -.190), pelvis_pitch=1, chest_pitch=11, head_pitch=0, head_yaw=-14, hand_L=(.310, -.350, 1.170), hand_R=(-.320, -.260, 1.130), elbows=WIDE)),
    (12, pose(pelvis=(.0, .035, -.270), pelvis_pitch=5, pelvis_yaw=-10, chest_pitch=20, chest_yaw=-14, head_yaw=-32, head_pitch=-4, hand_L=(.300, -.330, 1.090), hand_R=(-.330, -.270, 1.080),
              elbows=WIDE)),
    (26, pose(pelvis=(.0, .0, -.225), pelvis_pitch=7, chest_pitch=17, chest_yaw=-5, head_yaw=-7, head_pitch=-5, hand_L=(.140, -.400, 1.250), hand_R=(-.140, -.390, 1.250), elbows=DOWN,
              palms=UPRIGHT)),
    (44, pose(pelvis=(.0, -.010, -.190), pelvis_pitch=6, chest_pitch=16, head_pitch=-4, hand_L=(.170, -.370, 1.200), hand_R=(-.170, -.360, 1.190), elbows=DOWN, palms=UPRIGHT)),
])
# The first break as it really is, hands and all, and out of the back of it before anybody has stopped.
clip("WRBreakDoubleMove", 54, {"Sell": 9, "Plant": 18, "Go": 26, "Look": 42}, [
    (0, RUN_L),
    (9, pose(pelvis=(.040, .005, -.255), pelvis_pitch=6, pelvis_bank=5, chest_pitch=22, chest_yaw=4, chest_bank=4, head_yaw=-40, head_pitch=-4, hand_L=(.390, -.250, 1.110),
             hand_R=(-.230, -.390, 1.150), elbows=WIDE)),
    (15, pose(pelvis=(-.030, -.010, -.260), pelvis_pitch=7, pelvis_yaw=-14, chest_pitch=22, chest_yaw=-20, chest_bank=7, head_yaw=-34, head_pitch=-5, hand_L=(.100, -.430, 1.240),
              hand_R=(-.230, -.380, 1.240), elbows=DOWN, palms=UPRIGHT)),
    (20, over(run("R", .9, pelvis=(-.050, -.030, -.285), pelvis_pitch=11, pelvis_bank=-6, chest_pitch=28, chest_yaw=-8, chest_bank=-3, head_yaw=10, head_pitch=-8),
              hand_R=(-.400, -.230, 1.080))),
    (28, run("L", 1.2, pelvis=(.010, -.075, -.225), pelvis_pitch=13, pelvis_yaw=8, chest_pitch=34, chest_yaw=-10, chest_bank=-7, head_yaw=9, head_pitch=-11)),
    (41, run("R", 1.1, pelvis=(.0, -.040, -.150), pelvis_pitch=8, chest_pitch=20, chest_yaw=4, head_yaw=-36, head_pitch=-10)),
    (54, over(RUN_L, head_yaw=-22, head_pitch=-6)),
])
# Shows it one way, spins on the inside foot and goes out the other.
broken("WRBreakPivotRight", 50, {"Show": 7, "Plant": 14, "Round": 23, "Out": 34}, [
    (0, RUN_L),
    (7, pose(pelvis=(.025, .010, -.230), pelvis_pitch=4, pelvis_yaw=10, chest_pitch=17, chest_yaw=18, head_yaw=28, head_pitch=-3, hand_L=(.250, -.370, 1.180), hand_R=(-.200, -.400, 1.180),
             elbows=WIDE)),
    (14, pose(pelvis=(.050, .020, -.300), pelvis_pitch=6, pelvis_yaw=8, pelvis_bank=5, chest_pitch=23, chest_yaw=24, chest_bank=3, head_yaw=4, head_pitch=-5, hand_L=(.380, -.200, 1.080),
              hand_R=(-.100, -.420, 1.140), elbows=WIDE)),
    (23, over(run("L", .8, pelvis=(-.010, -.010, -.275), pelvis_pitch=8, pelvis_yaw=-26, pelvis_bank=4, chest_pitch=24, chest_yaw=-42, chest_bank=6, head_yaw=-30, head_pitch=-5),
              hand_L=(.030, -.430, 1.150))),
    (34, run("R", 1.1, pelvis=(-.005, -.060, -.200), pelvis_pitch=12, pelvis_yaw=-6, chest_pitch=28, chest_yaw=12, head_yaw=-10, head_pitch=-8)),
    (50, over(RUN_L, chest_pitch=18, head_yaw=20)),
])

# --- Going back with him ------------------------------------------------------------------------------------------
# One cycle of the backpedal gait: the client locks them to its phase, so each arm goes with the leg across from it.

PEDAL = pose(pelvis=(.0, .010, -.215), pelvis_pitch=16, chest_pitch=29, head_pitch=-10, foot_L=(.150, -.080, 0, 6), foot_R=(-.150, .120, 0, 14),
             hand_L=(.230, -.300, 1.070), hand_R=(-.230, -.290, 1.060), elbows=LOOSE)


def pedal(base, frames, arms, twist=4.0, bob=.012, rock=0.0):
    """Arms short and opposite, hips level, pads over the toes."""
    (lx, ly, lz), (rx, ry, rz), (x, y, z) = base["hand_L"], base["hand_R"], base["pelvis"]
    keys = []
    for i, swing in enumerate((1, .1, -1, -.1, 1)):
        dip = bob if i % 2 else 0
        keys.append((round(frames * i / 4), over(
            base, pelvis=(x + rock * swing, y, z + dip), pelvis_yaw=base["pelvis_yaw"] + .6 * twist * swing, chest_yaw=base["chest_yaw"] - twist * swing,
            head_yaw=base["head_yaw"] + .7 * twist * swing, hand_L=(lx, ly - arms * swing, lz + .4 * arms * swing), hand_R=(rx, ry + arms * swing, rz - .4 * arms * swing))))
    return keys


for name, base, frames, options in (
        ("DBBackpedalControlled", PEDAL, 40, {"arms": .070}),
        ("DBBackpedalFast", over(PEDAL, pelvis=(.0, -.010, -.195), pelvis_pitch=19, chest_pitch=33, head_pitch=-13, hand_L=(.235, -.300, 1.120), hand_R=(-.235, -.290, 1.110)), 32,
         {"arms": .150, "twist": 7, "bob": .018}),
        # Flat-footed reading: taller, slower hands, a man waiting to be told.
        ("DBBackpedalRead", over(PEDAL, pelvis=(.0, .020, -.190), pelvis_pitch=11, chest_pitch=22, head_pitch=-6, hand_L=(.250, -.260, 1.010), hand_R=(-.250, -.250, 1.000)), 48,
         {"arms": .035, "twist": 2.5, "rock": .010}),
        ("DBSoftPedal", over(PEDAL, pelvis=(.0, .025, -.160), pelvis_pitch=8, chest_pitch=17, head_pitch=-4, hand_L=(.260, -.180, 1.000), hand_R=(-.260, -.170, .990)), 52,
         {"arms": .055, "twist": 3})):
    clip(name, frames, {"Set": 1}, pedal(base, frames, **options), loop=True, left=False)
# Still going back and still square, but sliding across: the hips tilt into it and the shoulders do not.
sided("DBWeaveRight", 38, {"Set": 1}, pedal(over(PEDAL, pelvis=(-.040, .010, -.235), pelvis_yaw=-12, pelvis_bank=5, chest_yaw=-3, chest_bank=7, head_yaw=5, hand_R=(-.290, -.270, 1.060),
                                                 hand_L=(.190, -.320, 1.080)), 38, arms=.080, twist=5, bob=.014), loop=True)
clip("DBWeaveRecover", 28, {"Square": 16}, [
    (0, over(PEDAL, pelvis=(-.050, .010, -.250), pelvis_yaw=-13, pelvis_bank=6, chest_bank=8, hand_R=(-.330, -.270, 1.050), elbows=WIDE)),
    (9, over(PEDAL, pelvis=(.020, .0, -.260), pelvis_yaw=5, pelvis_bank=-4, chest_bank=-5, chest_yaw=5, hand_L=(.330, -.270, 1.060), elbows=WIDE)),
    (28, PEDAL),
])
# Out of a press look: off the front foot, near hip open, eyes back inside to the quarterback.
sided("DBPressBailRight", 44, {"Push": 5, "Open": 13, "Run": 26}, [
    (0, over(PRESS, pelvis=(.0, .025, -.250))),
    (5, over(PRESS, pelvis=(.010, .060, -.290), pelvis_pitch=6, pelvis_yaw=-8, chest_pitch=21, chest_yaw=5, head_yaw=4, hand_L=(.240, -.340, 1.100), hand_R=(-.270, -.260, 1.080), elbows=WIDE)),
    (13, over(run("L", .9, pelvis=(-.010, .0, -.245), pelvis_pitch=6, pelvis_yaw=-32, chest_pitch=18, chest_yaw=-24, chest_bank=4, head_yaw=40, head_pitch=-4), hand_R=(-.450, .020, 1.110))),
    (26, run("R", 1.0, pelvis=(.0, -.020, -.180), pelvis_pitch=6, pelvis_yaw=-20, chest_pitch=16, chest_yaw=-2, head_yaw=52, head_pitch=-3)),
    (44, over(RUN_L, chest_yaw=4, head_yaw=44)),
])

# --- Turning with him ---------------------------------------------------------------------------------------------

BACK = pose(pelvis=(.0, .0, -.205), pelvis_pitch=11, chest_pitch=24, head_pitch=-8, hand_L=(.240, -.330, 1.100), hand_R=(-.240, -.320, 1.100), elbows=WIDE)
# A clean turn out of the pedal: he saw it coming and nothing is wasted.
sided("DBHipOpenRight", 34, {"Sink": 4, "Open": 12, "Run": 22}, [
    (0, BACK),
    (4, over(BACK, pelvis=(.020, .0, -.250), pelvis_yaw=-7, chest_yaw=3, head_yaw=4, hand_R=(-.290, -.280, 1.100))),
    (12, over(run("L", 1.0, pelvis=(-.015, -.015, -.230), pelvis_pitch=9, pelvis_yaw=-34, pelvis_bank=3, chest_pitch=21, chest_yaw=-22, chest_bank=5, head_yaw=20, head_pitch=-6),
              hand_R=(-.470, .040, 1.130))),
    (22, run("R", 1.1, pelvis=(.0, -.040, -.180), pelvis_pitch=9, pelvis_yaw=-13, chest_pitch=22, chest_yaw=8, head_yaw=16, head_pitch=-5)),
    (34, over(RUN_L, chest_pitch=17, head_yaw=14)),
])
# He was open the wrong way.  The planted foot throws the hips right across, the far leg follows, the shoulders come last.
sided("DBHipFlipRight", 38, {"Plant": 6, "Throw": 13, "Through": 20, "Run": 28}, [
    (0, over(RUN_R, pelvis_yaw=14, chest_yaw=16, head_yaw=-12)),
    (6, over(BACK, pelvis=(.045, .015, -.280), pelvis_yaw=10, pelvis_bank=5, chest_yaw=22, chest_bank=3, head_yaw=-26, hand_L=(.430, -.180, 1.090), hand_R=(-.160, -.400, 1.120))),
    (13, over(BACK, pelvis=(.0, .0, -.275), pelvis_yaw=-36, pelvis_bank=5, chest_pitch=22, chest_yaw=2, chest_bank=6, head_yaw=-24, hand_L=(.300, -.330, 1.120), hand_R=(-.460, -.100, 1.130))),
    (20, over(run("L", 1.1, pelvis=(-.020, -.035, -.235), pelvis_pitch=11, pelvis_yaw=-24, chest_pitch=27, chest_yaw=-38, chest_bank=8, head_yaw=-10, head_pitch=-7), hand_L=(-.010, -.520, 1.170))),
    (28, run("R", 1.15, pelvis=(.0, -.055, -.190), pelvis_pitch=11, chest_pitch=27, chest_yaw=12, head_yaw=-10, head_pitch=-7)),
    (38, over(RUN_L, chest_pitch=18)),
])
# Shoulders still to the ball and the legs already crossing under him.
sided("DBCrossoverRunRight", 40, {"Cross": 8, "Stride": 20, "Run": 31}, [
    (0, BACK),
    (8, over(run("L", .9, pelvis=(-.025, -.020, -.220), pelvis_pitch=9, pelvis_yaw=-38, pelvis_bank=4, chest_pitch=20, chest_yaw=6, chest_bank=6, head_yaw=20, head_pitch=-5))),
    (20, over(run("R", 1.0, pelvis=(-.015, -.030, -.190), pelvis_pitch=9, pelvis_yaw=-32, chest_pitch=20, chest_yaw=10, chest_bank=3, head_yaw=26, head_pitch=-5))),
    (31, run("L", 1.05, pelvis=(.0, -.035, -.165), pelvis_pitch=8, pelvis_yaw=-14, chest_pitch=19, chest_yaw=-10, head_yaw=22, head_pitch=-4)),
    (40, over(RUN_R, head_yaw=8)),
])
# The receiver crossed his face behind him: he gives up his eyes, whips all the way round and has to find him again.
sided("DBSpeedTurnRight", 46, {"Throw": 7, "Blind": 16, "Find": 27, "Run": 36}, [
    (0, over(RUN_L, head_yaw=20)),
    (7, over(BACK, pelvis=(.030, .010, -.265), pelvis_yaw=-22, pelvis_bank=5, chest_pitch=20, chest_yaw=-30, chest_bank=7, head_yaw=-40, hand_L=(.120, -.440, 1.140), hand_R=(-.460, .030, 1.120))),
    (16, over(BACK, pelvis=(-.010, -.010, -.265), pelvis_yaw=-34, chest_pitch=24, chest_yaw=-50, chest_bank=8, head_yaw=-56, head_pitch=-4, hand_L=(-.050, -.440, 1.140), hand_R=(-.330, .120, 1.080),
              elbows=((.60, -.30, -.74), (-.70, .40, -.60)))),
    (27, run("R", 1.1, pelvis=(-.010, -.060, -.225), pelvis_pitch=12, pelvis_yaw=-12, chest_pitch=30, chest_yaw=4, head_yaw=-38, head_pitch=-7)),
    (36, run("L", 1.2, pelvis=(.0, -.060, -.185), pelvis_pitch=11, chest_pitch=28, chest_yaw=-13, head_yaw=-16, head_pitch=-8)),
    (46, over(RUN_R, chest_pitch=19)),
])
# Planting out of the pedal and coming up: straight, to either side, or right through the ball.
clip("DBBreakForward", 38, {"Plant": 6, "Fire": 13, "Close": 26}, [
    (0, BACK),
    (6, over(BACK, pelvis=(.0, .030, -.290), pelvis_pitch=12, chest_pitch=31, head_pitch=-13, hand_L=(.260, -.200, 1.070), hand_R=(-.210, -.400, 1.110))),
    (13, run("L", 1.2, pelvis=(.0, -.100, -.255), pelvis_pitch=18, chest_pitch=43, chest_yaw=-14, head_pitch=-17, head_yaw=9)),
    (25, run("R", 1.1, pelvis=(.0, -.070, -.190), pelvis_pitch=12, chest_pitch=30, chest_yaw=12, head_pitch=-9, head_yaw=-8)),
    (38, over(RUN_L, chest_pitch=19)),
])
for name, turn, dip, look in (("DBBreakInside", 26, -.280, -26), ("DBBreakOutside", 34, -.265, -10)):
    clip(name, 40, {"Plant": 7, "Fire": 14, "Close": 27}, [
        (0, BACK),
        (7, over(BACK, pelvis=(.050, .020, dip), pelvis_bank=6, pelvis_yaw=-6, chest_pitch=27, chest_yaw=9, chest_bank=4, head_yaw=look, hand_L=(.430, -.220, 1.070), hand_R=(-.230, -.360, 1.090))),
        (14, over(run("L", 1.15, pelvis=(-.030, -.070, -.250), pelvis_pitch=15, pelvis_yaw=-turn * .7, pelvis_bank=6, chest_pitch=36, chest_yaw=-turn, chest_bank=9, head_yaw=look * .5, head_pitch=-11),
                  hand_L=(-.010, -.590, 1.140))),
        (27, run("R", 1.1, pelvis=(.0, -.060, -.190), pelvis_pitch=12, chest_pitch=29, chest_yaw=12, head_yaw=-9, head_pitch=-8)),
        (40, over(RUN_L, chest_pitch=18)),
    ])
clip("DBBreakDownhill", 42, {"Plant": 5, "Fire": 12, "Shoot": 28}, [
    (0, BACK),
    (5, over(BACK, pelvis=(.0, .025, -.275), pelvis_pitch=14, chest_pitch=34, head_pitch=-15)),
    # Lower than a man can run for long; he is not going to have to.
    (12, run("L", 1.25, pelvis=(.0, -.130, -.270), pelvis_pitch=22, chest_pitch=50, chest_yaw=-15, head_pitch=-22, head_yaw=9)),
    (21, run("R", 1.2, pelvis=(.0, -.110, -.230), pelvis_pitch=18, chest_pitch=42, chest_yaw=14, head_pitch=-17, head_yaw=-9)),
    (30, over(run("L", 1.0, pelvis=(.0, -.080, -.200), pelvis_pitch=13, chest_pitch=31, chest_yaw=-6, head_pitch=-11), hand_R=(-.190, -.480, 1.200))),
    (42, over(RUN_R, chest_pitch=20)),
])
# Beaten and running for his life: chin down, arms long, one look and no more.
clip("DBRecoverySprint", 48, {"Drive": 7, "Look": 28}, [
    (0, RUN_R),
    (7, run("L", 1.35, pelvis=(.0, -.075, -.185), pelvis_pitch=13, chest_pitch=34, chest_yaw=-16, head_pitch=-13, head_yaw=10)),
    (17, run("R", 1.35, pelvis=(.0, -.070, -.175), pelvis_pitch=12, chest_pitch=32, chest_yaw=16, head_pitch=-12, head_yaw=-11)),
    (28, run("L", 1.3, pelvis=(.0, -.060, -.165), pelvis_pitch=11, chest_pitch=29, chest_yaw=-14, head_pitch=-9, head_yaw=-24)),
    (38, run("R", 1.2, pelvis=(.0, -.045, -.150), pelvis_pitch=9, chest_pitch=23, chest_yaw=12, head_pitch=-6, head_yaw=-9)),
    (48, RUN_L),
])
clip("DBFalseStepRecover", 40, {"Stuck": 5, "Swing": 13, "Run": 26}, [
    (0, over(BACK, pelvis=(.070, -.030, -.265), pelvis_bank=-7, chest_yaw=16, chest_bank=-9, head_yaw=10, hand_L=(.420, -.270, 1.090))),
    (5, over(BACK, pelvis=(.085, .0, -.330), pelvis_bank=-3, chest_pitch=28, chest_yaw=12, chest_bank=1, head_yaw=-32, hand_L=(.480, -.180, 1.030), hand_R=(-.290, -.310, 1.050))),
    (13, over(run("L", 1.0, pelvis=(-.030, -.040, -.300), pelvis_pitch=14, pelvis_yaw=-30, pelvis_bank=8, chest_pitch=34, chest_yaw=-34, chest_bank=12, head_yaw=-24, head_pitch=-9),
              hand_L=(-.030, -.520, 1.100))),
    (26, run("R", 1.25, pelvis=(.0, -.070, -.210), pelvis_pitch=13, chest_pitch=32, chest_yaw=14, head_yaw=-12, head_pitch=-11)),
    (40, over(RUN_L, chest_pitch=20)),
])
# The receiver is across him.  A hand goes out to feel for him while the hips are still catching up.
clip("DBLostLeverageRecover", 42, {"Reach": 7, "Turn": 16, "Run": 28}, [
    (0, over(MIRROR, chest_yaw=6)),
    (7, over(BACK, pelvis=(-.030, -.010, -.270), pelvis_yaw=-14, pelvis_bank=5, chest_yaw=-20, chest_bank=8, head_yaw=-36, hand_R=(-.560, -.330, 1.180), hand_L=(.210, -.360, 1.120))),
    (16, over(run("L", 1.0, pelvis=(-.030, -.040, -.270), pelvis_pitch=12, pelvis_yaw=-36, chest_pitch=29, chest_yaw=-42, chest_bank=9, head_yaw=-30, head_pitch=-7),
              hand_R=(-.560, -.110, 1.140))),
    (28, run("R", 1.25, pelvis=(.0, -.070, -.205), pelvis_pitch=13, chest_pitch=32, chest_yaw=13, head_yaw=-18, head_pitch=-10)),
    (42, over(RUN_L, chest_pitch=20, head_yaw=-8)),
])

# --- Running with him ---------------------------------------------------------------------------------------------
# These hold the trunk and the eyes; the arms are the stride's own unless the clip reaches.


def carry(name, base, frames=44, left=True, twist=3.0, **more):
    clip(name, frames, {"Set": 1}, churn(base, frames, hips=.006, twist=twist, nod=1.2, dip=.010, hands=.030, beats=2), loop=True, left=left, **more)


STRIDE = pose(pelvis=(.0, -.025, -.135), pelvis_pitch=7, chest_pitch=18, hand_L=(.250, -.250, 1.130), hand_R=(-.250, -.250, 1.130), elbows=LOOSE)
# On his hip with the receiver to his right: inside of him, outside of him, or simply behind.
carry("DBTrailInside", over(STRIDE, pelvis_yaw=-3, chest_yaw=-9, chest_bank=5, chest_pitch=21, head_yaw=-24, head_pitch=-4, hand_R=(-.360, -.360, 1.150)))
carry("DBTrailOutside", over(STRIDE, pelvis_yaw=-5, chest_yaw=-14, chest_bank=8, chest_pitch=23, head_yaw=-34, head_pitch=-4, hand_R=(-.390, -.300, 1.120)), 48)
carry("DBTrailBehind", over(STRIDE, pelvis=(.0, -.045, -.150), chest_pitch=25, head_pitch=-9), 40, left=False, twist=5)
# Hip to hip: shoulders even with his and turned just enough to feel him.
clip("DBInPhaseRight", 46, {"Set": 1}, churn(over(STRIDE, chest_yaw=-6, chest_bank=6, chest_pitch=16, head_yaw=-42, head_pitch=-3, hand_R=(-.370, -.220, 1.110)), 46,
                                             hips=.006, twist=3, nod=1.0, dip=.010, hands=.030), loop=True, left_name="DBInPhaseLeft")
carry("DBMatchStride", over(STRIDE, chest_pitch=17, head_yaw=-14), 42)
clip("DBRecoverTopPosition", 44, {"Burst": 7, "Over": 26}, [
    (0, over(RUN_R, head_yaw=-24)),
    (7, run("L", 1.3, pelvis=(-.010, -.070, -.180), pelvis_pitch=12, chest_pitch=32, chest_yaw=-18, chest_bank=5, head_yaw=-16, head_pitch=-10)),
    (17, run("R", 1.3, pelvis=(-.010, -.060, -.170), pelvis_pitch=11, chest_pitch=28, chest_yaw=11, chest_bank=5, head_yaw=-34, head_pitch=-7)),
    # Level now: the shoulder comes across in front of him.
    (28, over(run("L", 1.0, pelvis=(-.020, -.035, -.155), pelvis_pitch=8, pelvis_yaw=-8, chest_pitch=20, chest_yaw=-20, chest_bank=9, head_yaw=-34, head_pitch=-4), hand_R=(-.400, -.180, 1.120))),
    (44, over(RUN_R, head_yaw=-24)),
])
# Between him and the sideline there is room for one: the defender takes it with his hip and shoulder.
clip("DBSqueezeBoundary", 50, {"Lean": 12, "Hold": 30}, [
    (0, over(RUN_L, head_yaw=-24)),
    (12, over(run("R", .9, pelvis=(-.050, -.030, -.165), pelvis_pitch=8, pelvis_bank=8, chest_pitch=19, chest_yaw=-8, chest_bank=16, head_bank=-6, head_yaw=-30, head_pitch=-4),
              hand_R=(-.350, -.340, 1.190), elbows=((.44, .62, -.65), (-.85, -.20, -.45)))),
    (30, over(run("L", .9, pelvis=(-.045, -.030, -.160), pelvis_pitch=8, pelvis_bank=7, chest_pitch=19, chest_yaw=-12, chest_bank=14, head_bank=-5, head_yaw=-26, head_pitch=-6),
              hand_R=(-.360, -.300, 1.170), elbows=((.58, .10, -.81), (-.85, -.10, -.50)))),
    (50, over(RUN_R, head_yaw=-16)),
])
# He has seen the receiver's eyes: the head comes round over his right shoulder, up, and finds it.
sided("DBLocateBallRight", 46, {"Turn": 8, "Find": 17, "Track": 30}, [
    (0, over(RUN_L, head_yaw=14)),
    (8, run("R", .9, pelvis=(.0, -.020, -.145), pelvis_pitch=6, chest_pitch=15, chest_yaw=-10, head_yaw=-40, head_pitch=-6)),
    (17, run("L", .85, pelvis=(.0, -.010, -.140), pelvis_pitch=4, pelvis_yaw=-6, chest_pitch=9, chest_yaw=-28, chest_bank=3, head_yaw=-62, head_pitch=-22)),
    (31, run("R", .85, pelvis=(.0, -.010, -.140), pelvis_pitch=4, pelvis_yaw=-6, chest_pitch=8, chest_yaw=-20, chest_bank=3, head_yaw=-58, head_pitch=-26)),
    (46, over(RUN_L, chest_yaw=-14, head_yaw=-40, head_pitch=-14)),
])
# Never saw the ball.  He watches the receiver's hands come up and puts his own right hand through them.
clip("DBPlayThroughHands", 44, {"Read": 8, "Contact": 18, "Off": 27}, [
    (0, over(RUN_L, head_yaw=-26)),
    (8, over(run("R", .9, pelvis=(.0, -.030, -.150), pelvis_pitch=7, chest_pitch=16, chest_yaw=-8, chest_bank=4, head_yaw=-34, head_pitch=-6), hand_R=(-.360, -.330, 1.330), elbows=OUT)),
    (18, over(run("L", .8, pelvis=(-.040, -.050, -.125), pelvis_pitch=7, pelvis_bank=5, chest_pitch=15, chest_yaw=-3, chest_bank=13, head_yaw=-28, head_pitch=-8), hand_R=(-.450, -.620, 1.590),
              elbows=((.58, .10, -.81), (-.70, -.30, -.60)), palms=((-.84, -.30, -.45), (-.10, -.60, -.78)))),
    (27, over(run("L", .8, pelvis=(-.040, -.055, -.150), pelvis_pitch=9, pelvis_bank=4, chest_pitch=24, chest_yaw=4, chest_bank=10, head_yaw=-24, head_pitch=-3), hand_R=(-.360, -.590, 1.180),
              elbows=OUT, palms=((-.84, -.30, -.45), (-.10, -.50, -.86)))),
    (44, over(RUN_R, head_yaw=-10)),
])
