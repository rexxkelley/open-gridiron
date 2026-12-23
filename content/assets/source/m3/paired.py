"""Two men written together: the end of a block, and two men after one ball.

Both halves are laid out in one place on one clock.  The first man stands on the origin facing -y; the second stands
``gap`` metres in front of him, facing back.  A hand that has hold of the other man is not given a position but a place on
his chest (``On``), and is worked out from the pose the other man is in on that frame, so the grip follows the lean, the
twist and the fall.  Each half is then baked in its own root space; the simulation moves the two roots the same way
(ContactRuntime.BlockFinish) and the client starts both halves from the tick it gives.

``Loss`` is the frame the loser is off his feet.  From there his body belongs to the solver (TackleFollowThrough), and
what is written here is only what his muscles go on trying to do.

Naming: the base name takes the loser to the winner's right, which is the loser's own left.  ``Left`` is the mirror image.
"""

from math import cos, radians, sin

from line import ANCHOR, BREAKDOWN, DOUBLE, DOWN, FIGHT, FIT, OUT, PROTECT, PUSH, RUNNING, SEAL, SET, SPLIT, over
from poses import ground_pose, pose
from receiving import CATCH, CRADLE, FACE, LOAD, RUN, TUCK, UP, WIDE
from tackles import FLAT_PALMS, PRONE_ELBOWS, SUPINE, _side_left, _supine, clip

BROAD = ((.85, -.05, -.45), (-.85, -.05, -.45))
BRACE = ((.70, .40, .20), (-.70, .40, .20))

# --- One man's hand on the other ----------------------------------------------------------------------------------

HIPS, WAIST = 1.021, .160
# Across from the breastbone, up from the bottom of the ribs, out from the spine: where PlayerHands puts a palm.
SPOTS = {"Chest": (.095, .210, .185), "Shoulder": (.235, .330, .115), "Ribs": (.185, .060, .135), "Back": (.080, .240, -.170)}


class On:
    """A place on the other man: ``side`` 1 is his left."""

    def __init__(self, spot, side, off=0.0):
        self.spot, self.side, self.off = spot, side, off


def turned(values, part, point):
    """``point`` turned the way animation.body_pose turns that part: yaw, then pitch, then bank."""
    x, y, z = point
    a, b, c = (radians(values[f"{part}_{turn}"]) for turn in ("yaw", "pitch", "bank"))
    x, y = x * cos(a) - y * sin(a), x * sin(a) + y * cos(a)
    y, z = y * cos(b) - z * sin(b), y * sin(b) + z * cos(b)
    return x * cos(c) + z * sin(c), y, z * cos(c) - x * sin(c)


def chest_point(values, spot, side, off):
    across, up, out = SPOTS[spot]
    waist = turned(values, "pelvis", (0, 0, WAIST))
    hand = turned(values, "chest", (side * across, -(out + off), up))
    return [rest + hips + a + b for rest, hips, a, b in zip((0, 0, HIPS), values["pelvis"], waist, hand)]


def across_gap(point, gap, aside):
    """From one man's own frame to the other's; the same both ways."""
    x, y, z = point
    return -(x - aside), -(y + gap), z


def settle(values, other, gap, aside):
    out = dict(values)
    for hand in ("hand_L", "hand_R"):
        if isinstance(out[hand], On):
            grip = out[hand]
            out[hand] = across_gap(chest_point(other, grip.spot, grip.side, grip.off), gap, aside)
    return out


def duet(first, second, frames, marks, beats, left=True):
    """``beats`` are (frame, first man, second man, gap between their roots, how far the second is to the first's left)."""
    a = [(at, settle(one, two, gap, aside)) for at, one, two, gap, aside in beats]
    b = [(at, settle(two, one, gap, aside)) for at, one, two, gap, aside in beats]
    clip(first, frames, marks, a, left=left)
    clip(second, frames, marks, b, left=left)


# Each hand on the side of him it is nearest to.
INSIDE = dict(hand_L=On("Chest", -1), hand_R=On("Chest", 1), elbows=DOWN, palms=PUSH)
UNDER = dict(hand_L=On("Ribs", -1), hand_R=On("Ribs", 1), elbows=DOWN, palms=PUSH)
CLINGS = dict(hand_L=On("Shoulder", -1), hand_R=On("Shoulder", 1), elbows=OUT, palms=PUSH)
FLOWN = dict(elbows=BROAD, palms=PUSH)

ON_HIS_BACK = _supine(hand_L=(.540, .560, .150), hand_R=(-.520, .480, .190), foot_L=(.230, -.420, 0, -16), foot_R=(-.215, -.170, 0, 0),
                      elbows=((.80, .10, -.45), (-.80, .10, -.45)), palms=((-.20, -.30, -.93), (.20, -.30, -.93)))
OVER_HEELS = pose(pelvis=(.010, .420, -.740), pelvis_pitch=-60, chest_pitch=-58, head_pitch=-22, foot_L=(.240, -.460, .230, -40),
                  foot_R=(-.210, -.200, .060, -14), hand_L=(.640, .400, .330), hand_R=(-.620, .420, .350), elbows=BRACE,
                  palms=((-.20, -.30, -.93), (.20, -.30, -.93)), knee_pole=SUPINE)

# --- Driven off his base --------------------------------------------------------------------------------------------

LOSS = 30
duet("PancakeDrive", "PancakeDriveLoser", 70, {"Coil": 8, "Extend": 18, "LoserOff": 25, "Loss": LOSS, "WinnerOff": 35, "Land": 46}, [
    (0, over(FIT, **INSIDE), over(FIGHT, **CLINGS), .92, 0),
    # Hips sink under his pads before anything moves.
    (8, over(FIT, pelvis=(.0, -.050, -.345), pelvis_pitch=25, chest_pitch=41, head_pitch=-2, **UNDER),
        over(FIGHT, pelvis=(.0, .030, -.190), pelvis_pitch=5, chest_pitch=13, head_pitch=0, **CLINGS), .92, 0),
    # And come through: he is up on his heels with nothing behind him.
    (18, over(FIT, pelvis=(.0, -.190, -.215), pelvis_pitch=15, chest_pitch=31, head_pitch=-10, **INSIDE),
         over(FIGHT, pelvis=(.010, .120, -.130), pelvis_pitch=-8, chest_pitch=-1, chest_bank=4, head_pitch=9, **CLINGS), .94, 0),
    (LOSS, over(FIT, pelvis=(.0, -.280, -.190), pelvis_pitch=20, chest_pitch=36, head_pitch=-6, **INSIDE),
           over(FIGHT, pelvis=(.015, .270, -.270), pelvis_pitch=-23, chest_pitch=-19, chest_yaw=-8, head_pitch=15,
                foot_L=(.220, -.220, .060, -16), foot_R=(-.210, .150, 0, 8), hand_L=(.470, -.210, 1.270), hand_R=(-.430, -.290, 1.230), **FLOWN),
           .97, 0),
    (46, over(FIT, pelvis=(.0, -.230, -.250), pelvis_pitch=25, chest_pitch=47, head_pitch=6, hand_L=(.230, -.640, .960), hand_R=(-.210, -.670, .930),
              elbows=OUT, palms=PUSH), OVER_HEELS, 1.1, 0),
    (58, over(RUNNING, pelvis=(.0, -.080, -.190), pelvis_pitch=12, chest_pitch=27, head_yaw=14, hand_L=(.300, -.240, .990), hand_R=(-.290, -.300, 1.010)),
         ON_HIS_BACK, 1.1, 0),
    (70, RUNNING, ON_HIS_BACK, 1.1, 0),
], left=False)

# Both men's weight goes past their feet, and they come down side by side.
duet("PancakeBoth", "PancakeBothLoser", 70, {"Coil": 8, "Extend": 18, "LoserOff": 25, "Loss": LOSS, "WinnerOff": 35, "Land": 46}, [
    (0, over(FIT, **INSIDE), over(FIGHT, **CLINGS), .92, 0),
    (8, over(FIT, pelvis=(.0, -.080, -.330), pelvis_pitch=27, chest_pitch=44, head_pitch=0, **UNDER),
        over(FIGHT, pelvis=(-.010, .030, -.190), pelvis_pitch=5, chest_pitch=12, chest_yaw=8, **CLINGS), .92, 0),
    (18, over(FIT, pelvis=(-.040, -.260, -.250), pelvis_pitch=27, chest_pitch=46, chest_bank=-6, head_pitch=0, **INSIDE),
         over(FIGHT, pelvis=(-.030, .130, -.150), pelvis_pitch=-9, pelvis_bank=-6, chest_pitch=-2, chest_bank=-12, chest_yaw=12, head_pitch=9, **CLINGS), .90, 0),
    (LOSS, over(FIT, pelvis=(-.120, -.400, -.380), pelvis_pitch=48, chest_pitch=66, chest_bank=-14, chest_yaw=-10, head_pitch=14,
                foot_L=(.210, .260, .050, 58), foot_R=(-.215, .080, 0, 46), hand_L=On("Chest", -1), hand_R=(-.420, -.820, .760), elbows=OUT, palms=PUSH),
           over(FIGHT, pelvis=(-.060, .280, -.330), pelvis_pitch=-26, pelvis_bank=-14, chest_pitch=-20, chest_bank=-24, chest_yaw=10, head_pitch=8,
                foot_L=(.210, -.200, .070, -14), foot_R=(-.230, .060, 0, 4), hand_L=On("Shoulder", -1), hand_R=(-.600, .080, .980), **FLOWN), .92, 0),
    (46, over(ground_pose(), pelvis=(-.180, -.440, -.700), pelvis_pitch=68, chest_pitch=79, chest_yaw=-8, head_pitch=40, head_yaw=20,
              foot_L=(.190, .420, .080, 112), foot_R=(-.190, .330, .020, 98), hand_L=(.180, -1.010, .240), hand_R=(-.480, -.920, .230)),
         over(OVER_HEELS, pelvis=(-.080, .400, -.750), pelvis_bank=-20, chest_bank=-26, hand_R=(-.700, .260, .240)), 1.0, 0),
    (70, over(ground_pose(), pelvis=(-.160, -.400, -.830), chest_yaw=-6, head_yaw=30, hand_R=(-.420, -.880, .220)),
         over(ON_HIS_BACK, pelvis=(-.060, .400, -.840), pelvis_bank=-24, chest_bank=-30, head_bank=-20, hand_R=(-.660, .300, .150)), 1.0, 0),
])

# --- Stood up in pass protection ------------------------------------------------------------------------------------

LUNGE = over(FIGHT, pelvis=(.0, -.070, -.240), pelvis_pitch=18, chest_pitch=32, head_pitch=-8)
duet("PancakeLift", "PancakeLiftLoser", 72, {"Sink": 9, "LoserOff": 17, "Lift": 19, "Loss": LOSS, "WinnerOff": 33, "Land": 46}, [
    (0, over(PROTECT, **INSIDE), over(LUNGE, **CLINGS), .92, 0),
    # He takes the rush on his hips, gets under the pads ...
    (9, over(ANCHOR, pelvis=(.0, .010, -.420), pelvis_pitch=20, chest_pitch=27, head_pitch=-10, **UNDER),
        over(LUNGE, pelvis=(.0, -.060, -.200), chest_pitch=24, head_pitch=-4, **CLINGS), .92, 0),
    # ... and stands him up on his toes.
    (19, over(PROTECT, pelvis=(.0, -.120, -.140), pelvis_pitch=6, chest_pitch=13, head_pitch=-10, **UNDER),
         over(FIGHT, pelvis=(.0, .080, -.030), pelvis_pitch=-5, chest_pitch=-6, chest_yaw=8, head_pitch=-10, foot_L=(.200, -.050, .0, 30),
              foot_R=(-.200, .090, .0, 36), hand_L=On("Shoulder", -1, .02), hand_R=(-.480, -.420, 1.480), **FLOWN), .92, 0),
    (LOSS, over(PROTECT, pelvis=(.0, -.220, -.150), pelvis_pitch=12, chest_pitch=24, head_pitch=-4, **INSIDE),
           over(FIGHT, pelvis=(.020, .260, -.170), pelvis_pitch=-26, chest_pitch=-26, chest_yaw=14, chest_bank=8, head_pitch=10,
                foot_L=(.220, -.260, .120, -18), foot_R=(-.200, .050, .0, 6), hand_L=(.560, -.060, 1.400), hand_R=(-.480, -.260, 1.460), **FLOWN),
           .98, 0),
    (42, over(PROTECT, pelvis=(.0, -.140, -.210), pelvis_pitch=12, chest_pitch=26, hand_L=(.190, -.640, 1.180), hand_R=(-.190, -.640, 1.160)),
         over(OVER_HEELS, pelvis=(.030, .400, -.560), pelvis_pitch=-52, chest_pitch=-50, chest_yaw=14, chest_bank=14, foot_L=(.240, -.440, .420, -44)), 1.1, 0),
    # The next man could come from anywhere: he sets again and looks.
    (56, over(SET, pelvis=(.0, .020, -.250), head_yaw=26, chest_yaw=10),
         over(ON_HIS_BACK, pelvis_bank=16, chest_bank=22, chest_yaw=10, head_bank=16), 1.1, 0),
    (72, over(SET, head_yaw=-18, chest_yaw=-6), over(ON_HIS_BACK, pelvis_bank=18, chest_bank=26, chest_yaw=10, head_bank=20), 1.1, 0),
])

# --- Turned and put down on his side --------------------------------------------------------------------------------

duet("PancakeSide", "PancakeSideLoser", 68, {"Turn": 10, "LoserOff": 19, "Tip": 20, "Loss": LOSS, "WinnerOff": 34, "Land": 45}, [
    (0, over(SEAL, hand_L=On("Chest", -1), hand_R=On("Ribs", 1), elbows=DOWN), over(FIGHT, **CLINGS), .92, 0),
    # Hips swing round to the far side; one hand lifts, the other pulls.
    (10, over(SEAL, pelvis=(.050, -.050, -.330), pelvis_pitch=21, pelvis_yaw=2, chest_pitch=36, chest_yaw=8, head_yaw=-10,
              hand_L=On("Ribs", -1), hand_R=On("Ribs", 1), elbows=DOWN),
         over(FIGHT, pelvis=(.050, .020, -.230), pelvis_bank=8, pelvis_pitch=8, chest_pitch=16, chest_bank=15, chest_yaw=8, head_bank=-6, **CLINGS), .92, 0),
    (20, over(SEAL, pelvis=(.020, -.170, -.230), pelvis_pitch=15, pelvis_yaw=-14, chest_pitch=28, chest_yaw=-30, chest_bank=-7, head_yaw=-24,
              hand_L=On("Chest", -1), hand_R=On("Ribs", 1), elbows=DOWN),
         over(FIGHT, pelvis=(.140, .050, -.230), pelvis_bank=21, pelvis_pitch=2, chest_pitch=8, chest_bank=32, chest_yaw=16, head_bank=6,
              foot_L=(.230, -.040, 0, 4), foot_R=(.000, .040, .100, 14), hand_L=(.660, -.240, 1.000), hand_R=On("Shoulder", 1), **FLOWN), .94, 0),
    (LOSS, over(SEAL, pelvis=(-.060, -.230, -.210), pelvis_pitch=17, pelvis_yaw=-22, chest_pitch=33, chest_yaw=-48, chest_bank=-8, head_yaw=-34,
                hand_L=On("Chest", -1), hand_R=(-.480, -.480, .960), elbows=OUT),
           over(FIGHT, pelvis=(.250, .050, -.390), pelvis_bank=42, pelvis_pitch=4, chest_pitch=10, chest_bank=54, chest_yaw=10, head_bank=26,
                foot_L=(.180, -.060, .010, 20), foot_R=(-.060, .080, .200, 26), hand_L=(.800, -.220, .520), hand_R=(-.020, -.420, 1.120),
                elbows=BROAD, palms=((-.18, -.06, -.98), (.60, -.60, -.40)), knee_pole=(.20, -.90, .30)), .92, 0),
    (45, over(SEAL, pelvis=(-.060, -.160, -.260), pelvis_pitch=20, pelvis_yaw=-18, chest_pitch=40, chest_yaw=-36, head_yaw=-30,
              hand_L=(-.080, -.640, .980), hand_R=(-.440, -.380, .930), elbows=OUT),
         _side_left(pelvis_bank=78, chest_bank=78, head_bank=52, foot_R=(-.140, .140, .190, 60), hand_L=(.760, -.260, .120), hand_R=(.200, -.520, .420)), 1.0, 0),
    (68, over(RUNNING, head_yaw=-20), _side_left(pelvis_yaw=-34, chest_yaw=-26, chest_pitch=4, hand_R=(.060, -.420, .400)), 1.0, 0),
])

# --- He lunged at a man who is not there any more -----------------------------------------------------------------

SLIP = 24
duet("PancakeSlip", "PancakeSlipLoser", 66, {"Give": 6, "LoserOff": 10, "Snatch": 13, "WinnerOff": 18, "Loss": SLIP, "Land": 38}, [
    (0, over(PROTECT, **INSIDE), over(LUNGE, **INSIDE), .90, 0),
    (6, over(ANCHOR, pelvis=(.020, .060, -.330), chest_pitch=17, **CLINGS),
        over(LUNGE, pelvis=(.0, -.120, -.260), pelvis_pitch=25, chest_pitch=42, head_pitch=-4, **INSIDE), .84, 0),
    # Hands on top of the pads, a step off the line, and down.
    (13, over(PROTECT, pelvis=(.100, .110, -.290), pelvis_yaw=-10, chest_pitch=25, chest_yaw=-20, head_pitch=10, head_yaw=-14, **CLINGS),
         over(LUNGE, pelvis=(.0, -.220, -.310), pelvis_pitch=37, chest_pitch=61, head_pitch=4, foot_L=(.190, -.240, .060, 6), foot_R=(-.190, .300, .0, 44),
              hand_L=(.300, -.640, .900), hand_R=(-.250, -.680, .880), elbows=OUT, palms=PUSH), .66, -.16),
    (SLIP, over(PROTECT, pelvis=(.120, .060, -.260), pelvis_yaw=-24, chest_pitch=31, chest_yaw=-50, head_pitch=14, head_yaw=-24,
                hand_L=(-.260, -.420, 1.000), hand_R=(-.470, -.110, .960), elbows=OUT, palms=PUSH),
           over(LUNGE, pelvis=(.0, -.400, -.460), pelvis_pitch=58, chest_pitch=77, head_pitch=14, foot_L=(.185, .180, .0, 52), foot_R=(-.185, .420, .140, 92),
                hand_L=(.330, -.960, .480), hand_R=(-.300, -.930, .520), elbows=PRONE_ELBOWS, palms=FLAT_PALMS, knee_pole=(0, -.70, -.65)), .40, -.40),
    (38, over(PROTECT, pelvis=(.060, .060, -.250), pelvis_yaw=-20, chest_pitch=22, chest_yaw=-42, head_pitch=12, head_yaw=-40,
              hand_L=(-.060, -.420, 1.080), hand_R=(-.400, -.180, 1.040)),
         over(ground_pose(), pelvis=(.0, -.400, -.800), chest_pitch=80, head_pitch=42, foot_L=(.175, .480, .150, 146), foot_R=(-.180, .500, .080, 140),
              hand_L=(.380, -1.060, .180), hand_R=(-.340, -1.040, .180)), .40, -.40),
    (52, over(SET, pelvis=(.0, .060, -.250), chest_yaw=-16, head_yaw=-30), ground_pose(), .40, -.40),
    (66, SET, ground_pose(1), .40, -.40),
])

# --- Caught in space ----------------------------------------------------------------------------------------------

BLOWN = 11
STRIKES = over(FIT, pelvis=(.0, -.160, -.300), pelvis_pitch=27, chest_pitch=43, head_pitch=0)
HITTER = [
    over(STRIKES, **INSIDE),
    over(FIT, pelvis=(.0, -.280, -.210), pelvis_pitch=20, chest_pitch=35, head_pitch=-6, **INSIDE),
    over(FIT, pelvis=(.0, -.270, -.150), pelvis_pitch=16, chest_pitch=31, head_pitch=-4, hand_L=(.220, -.740, 1.250), hand_R=(-.220, -.740, 1.240)),
    over(RUNNING, pelvis=(.0, -.140, -.200), pelvis_pitch=17, chest_pitch=36, hand_L=(.280, -.520, .980), hand_R=(-.280, -.540, .970), elbows=OUT),
    RUNNING]
TIMES = (0, 5, BLOWN, 25, 46)
MARKS = {"Hit": 1, "LoserOff": 0, "WinnerOff": 8, "Loss": BLOWN, "Land": 28}
duet("PancakeOpen", "PancakeOpenLoser", 46, MARKS, [
    (at, hitter, struck, gap, 0) for at, hitter, struck, gap in zip(TIMES, HITTER, (
        BREAKDOWN,
        # Folded over the blow, then snapped back by it.
        over(BREAKDOWN, pelvis=(.0, .110, -.170), pelvis_pitch=18, chest_pitch=33, head_pitch=24, hand_L=(.440, -.520, 1.180), hand_R=(-.430, -.540, 1.170), **FLOWN),
        over(BREAKDOWN, pelvis=(.010, .260, -.060), pelvis_pitch=-4, chest_pitch=2, head_pitch=-20, foot_L=(.210, -.300, .160, -12), foot_R=(-.210, -.160, .110, -6),
             foot_yaw=(8, -8), hand_L=(.560, -.420, 1.320), hand_R=(-.540, -.440, 1.300), **FLOWN),
        over(OVER_HEELS, pelvis=(.010, .420, -.640), foot_L=(.240, -.480, .420, -46), foot_R=(-.220, -.360, .300, -34)),
        over(ON_HIS_BACK, foot_L=(.240, -.520, .020, -30))), (.86, .90, .96, 1.1, 1.1))], left=False)
# Hit from his right while he looks somewhere else: the trunk goes over the shoulder, the feet out from under him.
clip("PancakeBlindLoser", 46, MARKS, [
    (0, BREAKDOWN),
    (5, over(BREAKDOWN, pelvis=(.090, .000, -.200), pelvis_bank=10, chest_pitch=22, chest_bank=-14, chest_yaw=-12, head_bank=-22,
             hand_L=(.560, -.260, 1.120), hand_R=(-.200, -.520, 1.160), **FLOWN)),
    (BLOWN, over(BREAKDOWN, pelvis=(.210, .010, -.180), pelvis_bank=28, chest_pitch=18, chest_bank=24, chest_yaw=-14, head_bank=2,
                 foot_L=(.150, -.060, .080, 14), foot_R=(-.020, .060, .220, 24), foot_yaw=(6, -6), hand_L=(.780, -.200, .980), hand_R=(.040, -.440, 1.240), **FLOWN)),
    (25, _side_left(pelvis=(.280, -.010, -.560), pelvis_bank=68, chest_bank=66, head_bank=40, foot_L=(.060, -.180, .120, 56), foot_R=(-.200, .120, .320, 70),
                    hand_L=(.780, -.260, .260), hand_R=(.160, -.480, .600), knee_pole=(.25, -.60, .60))),
    (46, _side_left(pelvis_yaw=-30, chest_yaw=-20, hand_R=(.120, -.460, .420))),
])

# --- Two on one ---------------------------------------------------------------------------------------------------

# Hip to hip with the man on his left, then off to the next level as soon as this one is going.
PRESS = [over(DOUBLE, hand_L=On("Chest", -1), hand_R=On("Chest", 1)),
         over(DOUBLE, pelvis=(.040, -.060, -.350), pelvis_pitch=25, chest_pitch=44, hand_L=On("Ribs", -1), hand_R=On("Chest", 1)),
         over(DOUBLE, pelvis=(.030, -.190, -.230), pelvis_pitch=16, chest_pitch=32, hand_L=On("Chest", -1), hand_R=On("Chest", 1)),
         over(DOUBLE, pelvis=(.0, -.260, -.200), pelvis_pitch=19, chest_pitch=36, chest_yaw=4, hand_L=On("Chest", -1), hand_R=On("Chest", 1)),
         over(DOUBLE, pelvis=(-.020, -.150, -.220), pelvis_pitch=18, chest_pitch=36, chest_yaw=-22, chest_bank=-4, head_yaw=-34, hand_L=(.080, -.600, 1.000),
              hand_R=(-.360, -.360, 1.010), elbows=OUT),
         over(RUNNING, chest_yaw=-8, head_yaw=-26),
         RUNNING]
FOLDS = [over(SPLIT, hand_L=(.400, -.460, 1.060), hand_R=(-.390, -.450, 1.040)),
         over(SPLIT, pelvis=(.0, -.010, -.330), pelvis_pitch=17, chest_pitch=28, head_pitch=-2, hand_L=(.410, -.480, 1.130), hand_R=(-.400, -.470, 1.110)),
         over(SPLIT, pelvis=(.0, .110, -.200), pelvis_pitch=-4, chest_pitch=3, head_pitch=6, foot_L=(.250, -.080, 0, 4), foot_R=(-.240, .140, 0, 14),
              hand_L=(.450, -.430, 1.250), hand_R=(-.440, -.420, 1.230)),
         over(SPLIT, pelvis=(.0, .270, -.300), pelvis_pitch=-25, chest_pitch=-22, head_pitch=12, foot_L=(.240, -.240, .070, -16), foot_R=(-.230, .060, 0, 4),
              hand_L=(.620, -.140, 1.180), hand_R=(-.600, -.120, 1.160), **FLOWN),
         over(OVER_HEELS, foot_R=(-.230, -.420, .210, -38)),
         over(ON_HIS_BACK, hand_L=(.640, .360, .140), hand_R=(-.620, .340, .150)),
         over(ON_HIS_BACK, hand_L=(.640, .360, .140), hand_R=(-.620, .340, .150))]
WHEN = (0, 10, 20, LOSS, 46, 58, 70)
clip("PancakeDouble", 70, {"Sink": 10, "Extend": 20, "LoserOff": 0, "Loss": LOSS, "WinnerOff": 34, "Climb": 46},
     [(at, settle(man, him, .95, .20)) for at, man, him in zip(WHEN, PRESS, FOLDS)])
clip("PancakeDoubleLoser", 70, {"Sink": 10, "Extend": 20, "Loss": LOSS, "Land": 46}, list(zip(WHEN, FOLDS)), left=False)

# --- The rusher wins -----------------------------------------------------------------------------------------------

SAT = 34
BULL = over(FIT, pelvis=(.0, -.080, -.260), pelvis_pitch=21, chest_pitch=33, head_pitch=-6)
duet("BullCollapse", "BullCollapseLoser", 76, {"Lift": 12, "Walk": 23, "LoserOff": 32, "Loss": SAT, "WinnerOff": 37, "Land": 48}, [
    (0, over(BULL, **INSIDE), over(ANCHOR, **CLINGS), .92, 0),
    (12, over(BULL, pelvis=(.0, -.100, -.340), pelvis_pitch=27, chest_pitch=42, head_pitch=0, **UNDER),
         over(ANCHOR, pelvis=(.0, .090, -.380), pelvis_pitch=6, chest_pitch=11, head_pitch=2, **CLINGS), .92, 0),
    # His heels skid, his backside goes behind his feet, and there is nothing left to stand on.
    (23, over(BULL, pelvis=(.0, -.220, -.230), pelvis_pitch=18, chest_pitch=32, **INSIDE),
         over(ANCHOR, pelvis=(.0, .210, -.360), pelvis_pitch=-10, chest_pitch=-2, head_pitch=8, foot_L=(.300, -.160, 0, -10), foot_R=(-.300, .060, 0, 0), **CLINGS), .94, 0),
    (SAT, over(BULL, pelvis=(.0, -.310, -.200), pelvis_pitch=22, chest_pitch=42, head_pitch=4, **INSIDE),
          over(ANCHOR, pelvis=(.0, .360, -.530), pelvis_pitch=-28, chest_pitch=-17, head_pitch=14, foot_L=(.300, -.280, .030, -18), foot_R=(-.300, -.080, 0, -6),
               hand_L=On("Shoulder", -1), hand_R=(-.560, .180, .820), knee_pole=(0, -.85, .50), **FLOWN), .95, 0),
    # Over him, and the hands are free for the man he came for.
    (48, over(RUNNING, pelvis=(.0, -.140, -.130), pelvis_pitch=12, chest_pitch=30, head_pitch=-4, hand_L=(.300, -.480, 1.020), hand_R=(-.300, -.380, .960), elbows=OUT),
         over(OVER_HEELS, pelvis=(.0, .440, -.800), pelvis_pitch=-52, chest_pitch=-38, head_pitch=4, foot_L=(.300, -.380, .060, -20), foot_R=(-.290, -.300, .0, -10),
              hand_L=(.540, .620, .180), hand_R=(-.520, .600, .170)), 1.1, 0),
    (62, RUNNING, over(ON_HIS_BACK, pelvis_pitch=-70, chest_pitch=-58, head_pitch=-26, hand_L=(.520, .640, .160), hand_R=(-.500, .620, .150)), 1.1, 0),
    (76, RUNNING, over(ON_HIS_BACK, chest_yaw=8, head_bank=10), 1.1, 0),
], left=False)

FLUNG = 20
duet("RushThrow", "BlockerThrown", 66, {"Load": 8, "LoserOff": 13, "Throw": 15, "WinnerOff": 18, "Loss": FLUNG, "Down": 32, "Up": 50}, [
    (0, over(FIGHT, **INSIDE), over(PROTECT, **CLINGS), .90, 0),
    # He sits back on it for an instant to load the blocker's weight one way ...
    (8, over(FIGHT, pelvis=(.040, .010, -.280), pelvis_yaw=6, chest_pitch=20, chest_yaw=18, head_yaw=-6, hand_L=On("Shoulder", -1), hand_R=On("Shoulder", 1), elbows=OUT),
        over(PROTECT, pelvis=(-.020, -.030, -.230), chest_pitch=22, chest_yaw=-8, **CLINGS), .86, 0),
    # ... and takes him the other with the whole trunk.
    (15, over(FIGHT, pelvis=(.020, -.080, -.240), pelvis_yaw=-14, chest_pitch=24, chest_yaw=-30, chest_bank=-6, head_yaw=-4,
              hand_L=On("Chest", -1), hand_R=On("Shoulder", 1), elbows=OUT),
         over(PROTECT, pelvis=(.110, .010, -.270), pelvis_bank=11, chest_pitch=27, chest_bank=24, chest_yaw=24, head_bank=-6, foot_R=(-.100, .080, .080, 10),
              hand_L=(.560, -.340, 1.000), hand_R=On("Shoulder", 1), elbows=OUT), .84, -.10),
    (FLUNG, over(FIGHT, pelvis=(.0, -.130, -.220), pelvis_yaw=-16, chest_pitch=29, chest_yaw=-46, chest_bank=-6, head_yaw=10,
                 hand_L=(-.330, -.500, 1.120), hand_R=(-.520, -.170, 1.030), elbows=OUT),
            over(PROTECT, pelvis=(.170, -.060, -.350), pelvis_pitch=16, pelvis_bank=17, chest_pitch=43, chest_bank=30, chest_yaw=26, foot_L=(.340, -.180, .060, 0),
                 foot_R=(-.140, .200, 0, 30), hand_L=(.640, -.520, .620), hand_R=(-.020, -.560, .900), elbows=OUT), .80, -.30),
    (32, over(RUNNING, pelvis=(.0, -.100, -.200), pelvis_pitch=14, chest_pitch=34, chest_yaw=-14, hand_L=(.120, -.420, 1.000), hand_R=(-.360, -.080, 1.020), elbows=OUT),
         # A hand on the turf is all that keeps him up.
         over(BREAKDOWN, pelvis=(.200, -.160, -.540), pelvis_pitch=32, pelvis_bank=13, chest_pitch=66, chest_bank=24, chest_yaw=16, head_pitch=10,
              foot_L=(.330, -.120, 0, 10), foot_R=(-.220, .340, 0, 56), hand_L=(.480, -.720, .130), hand_R=(-.100, -.540, .760), palms=FLAT_PALMS), .80, -.60),
    (48, RUNNING, over(BREAKDOWN, pelvis=(.070, -.110, -.370), pelvis_pitch=22, chest_pitch=47, chest_bank=8, chest_yaw=6, head_yaw=30,
                       hand_L=(.380, -.540, .620), hand_R=(-.220, -.420, .860)), .80, -.60),
    (66, RUNNING, over(RUNNING, head_yaw=20), .80, -.60),
])

# --- Two men, one ball ---------------------------------------------------------------------------------------------

# The receiver stands on the origin; the other man is at ``place``: (to his left, behind him, turned from his heading).
# Both hands of both men are on the ball, or as near as they get, on ``Catch``.  The base clip has the defender on the
# receiver's left and ends with the ball tucked on the right, away from him.  Played from the hips up over running legs
# unless the clip leaves the ground.  What the simulation then rules is a clip of its own that starts from the catch:
# ContestLost, ContestPick, ContestBeaten; left alone, the receiver brings it in and the arm goes through.


class Reach:
    """A point in the receiver's frame that the other man goes for."""

    def __init__(self, x, y, z):
        self.point = x, y, z


def seen_by(point, place):
    x, y, z = point
    x, y, turn = x - place[0], y - place[1], -radians(place[2])
    return x * cos(turn) - y * sin(turn), x * sin(turn) + y * cos(turn), z


def contest(name, frames, marks, place, beats, receiver=True):
    """``beats`` are (frame, receiver, defender)."""
    halves = [], []
    for at, his, other in beats:
        other = dict(other)
        for hand in ("hand_L", "hand_R"):
            grip = other[hand]
            if isinstance(grip, On):
                other[hand] = seen_by(chest_point(his, grip.spot, grip.side, grip.off), place)
            elif isinstance(grip, Reach):
                other[hand] = seen_by(grip.point, place)
        halves[0].append((at, his))
        halves[1].append((at, other))
    if receiver:
        clip(name + "Receiver", frames, marks, halves[0])
    clip(name + "Defender", frames, marks, halves[1])


STRIDE = {"Show": 10, "Catch": CATCH, "Secure": 31}
PALM = ((-.60, -.70, .30), (.60, -.70, .30))
HELD = over(TUCK, chest_yaw=-14, chest_pitch=25, hand_L=(.120, -.430, 1.180), elbows=((.70, -.40, -.55), (-.40, .10, -.90)))

# Side by side downfield.  The near arm comes across in front of him; he takes it away from it and shuts the door.
contest("ContestSide", 52, STRIDE, (.70, -.04, 0), [
    (0, RUN, RUN),
    (8, over(RUN, chest_yaw=-4, head_yaw=-20, head_pitch=-10, hand_L=(.250, -.260, 1.230), hand_R=(-.250, -.320, 1.250)),
        over(RUN, chest_yaw=-10, head_yaw=-36, head_pitch=-10, hand_R=(-.320, -.260, 1.330), hand_L=(.260, -.200, 1.140))),
    (14, over(RUN, pelvis=(-.020, -.040, -.115), chest_yaw=-8, chest_bank=-4, chest_pitch=15, head_yaw=-16, head_pitch=-10, hand_L=(.170, -.420, 1.400),
              hand_R=(-.170, -.400, 1.420), elbows=((.80, -.20, -.40), (-.44, .06, -.90)), palms=FACE),
         over(RUN, pelvis=(-.060, -.050, -.110), pelvis_bank=-5, chest_yaw=-20, chest_bank=-13, chest_pitch=18, head_yaw=-34, head_pitch=-8,
              hand_R=Reach(.260, -.400, 1.520), hand_L=(.330, -.120, 1.160), elbows=OUT, palms=PALM)),
    (CATCH, over(RUN, pelvis=(-.040, -.030, -.110), chest_yaw=-13, chest_bank=-8, chest_pitch=14, head_yaw=-8, head_pitch=2, hand_L=(.050, -.500, 1.500),
                 hand_R=(-.110, -.480, 1.500), elbows=((.80, -.20, -.40), (-.44, .06, -.90)), palms=FACE),
            over(RUN, pelvis=(-.120, -.060, -.120), pelvis_bank=-8, chest_yaw=-26, chest_bank=-22, chest_pitch=22, head_yaw=-30, head_pitch=-4,
                 hand_R=Reach(.060, -.540, 1.530), hand_L=(.380, -.060, 1.200), elbows=OUT, palms=PALM)),
    (26, over(RUN, pelvis=(-.040, -.040, -.140), chest_yaw=-24, chest_bank=-7, chest_pitch=24, head_pitch=14, hand_L=(.000, -.370, 1.260),
              hand_R=(-.170, -.310, 1.220), elbows=((.85, -.30, -.35), (-.44, .06, -.90)), palms=FACE),
         over(RUN, pelvis=(-.110, -.080, -.150), pelvis_bank=-6, chest_yaw=-10, chest_bank=-18, chest_pitch=30, head_yaw=-26, head_pitch=6,
              hand_R=Reach(.130, -.420, 1.230), hand_L=(.360, -.040, 1.120), elbows=OUT, palms=PALM)),
    # Near forearm in his chest from here on.
    (36, HELD, over(RUN, pelvis=(-.050, -.060, -.140), chest_yaw=-8, chest_bank=-7, chest_pitch=27, head_yaw=-24, hand_R=On("Shoulder", 1), hand_L=(.300, -.220, 1.080),
                    elbows=OUT, palms=PUSH)),
    (52, TUCK, RUN),
])

# He is over the top of him, running with his back to it, and has to find it late.
contest("ContestOver", 54, STRIDE, (.06, -.80, 0), [
    (0, RUN, RUN),
    (8, over(RUN, chest_yaw=-6, head_yaw=-34, head_pitch=-14), over(RUN, chest_yaw=20, head_yaw=54, head_pitch=-4, hand_L=(.340, -.060, 1.180))),
    (14, over(RUN, chest_yaw=-10, chest_pitch=12, head_yaw=-30, head_pitch=-16, hand_L=(.120, -.320, 1.440), hand_R=(-.190, -.300, 1.440), elbows=WIDE, palms=CRADLE),
         over(RUN, pelvis=(.0, -.010, -.110), pelvis_yaw=14, chest_yaw=48, chest_pitch=10, head_yaw=78, head_pitch=-4, hand_L=(.300, .280, 1.500),
              hand_R=(-.120, -.360, 1.160), elbows=((.80, .30, -.30), (-.46, .10, -.88)), palms=((-.60, .70, .30), (.60, -.60, -.30)))),
    (CATCH, over(RUN, pelvis=(.0, .000, -.120), chest_yaw=-14, chest_pitch=11, head_yaw=-16, head_pitch=-2, hand_L=(.050, -.390, 1.520), hand_R=(-.110, -.370, 1.520),
                 elbows=WIDE, palms=CRADLE),
            over(RUN, pelvis=(.0, .040, -.130), pelvis_yaw=24, chest_yaw=70, chest_pitch=6, chest_bank=5, head_yaw=88, head_pitch=4,
                 hand_L=Reach(.060, -.430, 1.560), hand_R=(-.060, -.400, 1.220), elbows=((.80, .30, -.30), (-.46, .10, -.88)), palms=((-.40, .90, .10), (.60, -.60, -.30)))),
    (26, over(RUN, pelvis=(.0, .010, -.160), chest_yaw=-28, chest_pitch=24, head_pitch=16, hand_L=(.020, -.320, 1.250), hand_R=(-.190, -.250, 1.210),
              elbows=((.85, -.20, -.40), (-.44, .06, -.90)), palms=CRADLE),
         over(RUN, pelvis=(.0, .040, -.160), pelvis_yaw=26, chest_yaw=78, chest_pitch=16, head_yaw=88, head_pitch=14, hand_L=Reach(.100, -.360, 1.210),
              hand_R=(.120, -.360, 1.180), elbows=OUT, palms=((-.40, .90, .10), (.60, -.60, -.30)))),
    # Turned right round now, and in his way.
    (38, HELD, over(RUN, pelvis=(.0, .020, -.170), pelvis_yaw=20, chest_yaw=58, chest_pitch=22, head_yaw=70, hand_L=On("Shoulder", 1), hand_R=(.060, -.380, 1.120), elbows=OUT)),
    (54, TUCK, RUN),
])

# Right behind him: one hand on the hip, the other round the outside and in under the elbow.
contest("ContestRear", 52, STRIDE, (.08, .66, 0), [
    (0, RUN, RUN),
    (8, over(RUN, head_yaw=-30, head_pitch=-10), over(RUN, chest_yaw=8, chest_pitch=20, hand_L=On("Ribs", 1, -.10), hand_R=(-.330, -.330, 1.420), elbows=OUT)),
    (14, over(RUN, pelvis=(.0, -.050, -.150), chest_pitch=24, chest_yaw=-6, head_yaw=-22, head_pitch=-10, hand_L=(.160, -.380, 1.260), hand_R=(-.170, -.380, 1.260),
              elbows=DOWN, palms=FACE),
         over(RUN, pelvis=(.0, -.100, -.110), pelvis_pitch=13, chest_yaw=20, chest_pitch=26, chest_bank=-8, head_pitch=-6, hand_L=On("Ribs", 1, -.10),
              hand_R=(-.330, -.640, 1.560), elbows=OUT, palms=((.30, -.70, -.60), (.50, -.80, -.20)))),
    (CATCH, over(RUN, pelvis=(.0, -.060, -.190), pelvis_pitch=12, chest_pitch=27, chest_yaw=-4, head_yaw=-6, head_pitch=6, hand_L=(.080, -.480, 1.290), hand_R=(-.090, -.480, 1.290),
                 elbows=DOWN, palms=FACE),
            over(RUN, pelvis=(.0, -.150, -.130), pelvis_pitch=18, chest_yaw=32, chest_pitch=33, chest_bank=-10, head_pitch=-4, hand_L=On("Ribs", 1, -.10),
                 hand_R=Reach(-.230, -.330, 1.350), elbows=OUT, palms=((.30, -.70, -.60), (.70, -.60, -.20)))),
    # Doubled over it: there is nothing to rake at but his arms.
    (27, over(RUN, pelvis=(.0, -.070, -.250), pelvis_pitch=20, chest_pitch=44, chest_yaw=8, head_pitch=22, hand_L=(.040, -.450, 1.050), hand_R=(-.120, -.420, 1.020),
              elbows=DOWN, palms=CRADLE),
         over(RUN, pelvis=(.0, -.160, -.170), pelvis_pitch=20, chest_yaw=38, chest_pitch=40, head_pitch=6, hand_L=On("Ribs", 1, -.10), hand_R=Reach(-.260, -.280, 1.050),
              elbows=OUT, palms=((.30, -.70, -.60), (.70, -.60, -.20)))),
    (38, over(TUCK, pelvis=(.0, -.060, -.190), chest_pitch=33, head_pitch=6, hand_L=(.030, -.370, 1.090)),
         over(RUN, pelvis=(.0, -.110, -.160), chest_yaw=14, chest_pitch=31, hand_L=On("Ribs", 1, -.10), hand_R=On("Shoulder", -1, -.20), elbows=OUT)),
    (52, TUCK, RUN),
])

# Driving on it from in front, with everything he has: hands between hands, then his chest.
contest("ContestFront", 52, STRIDE, (.26, -.90, 180), [
    (0, RUN, RUN),
    (8, over(RUN, chest_pitch=16, head_yaw=-24, head_pitch=-6), over(RUN, pelvis=(.0, -.050, -.170), chest_pitch=22, hand_L=(.270, -.330, 1.300), hand_R=(-.270, -.330, 1.330), elbows=OUT)),
    (14, over(RUN, chest_pitch=14, head_yaw=-14, head_pitch=-4, hand_L=(.170, -.360, 1.380), hand_R=(-.180, -.360, 1.380), elbows=OUT, palms=FACE),
         over(RUN, pelvis=(.0, -.070, -.170), pelvis_pitch=14, chest_yaw=10, chest_pitch=26, hand_L=(.180, -.420, 1.440), hand_R=Reach(.120, -.480, 1.520), elbows=OUT, palms=PALM)),
    (CATCH, over(RUN, pelvis=(.0, .010, -.130), chest_pitch=9, chest_yaw=-8, head_pitch=4, hand_L=(.080, -.440, 1.480), hand_R=(-.090, -.430, 1.480), elbows=OUT, palms=FACE),
            over(RUN, pelvis=(.040, -.090, -.170), pelvis_pitch=14, chest_yaw=16, chest_pitch=22, chest_bank=5, head_bank=6, hand_L=Reach(-.150, -.470, 1.400), hand_R=Reach(.050, -.460, 1.560),
                 elbows=OUT, palms=PALM)),
    (26, over(RUN, pelvis=(-.030, .050, -.190), pelvis_pitch=2, chest_pitch=22, chest_yaw=-28, chest_bank=-6, head_pitch=18, hand_L=(-.010, -.330, 1.240), hand_R=(-.190, -.260, 1.200),
              elbows=((.85, -.20, -.40), (-.44, .06, -.90)), palms=FACE),
         over(RUN, pelvis=(.060, -.110, -.230), pelvis_pitch=18, chest_yaw=-6, chest_pitch=28, chest_bank=8, head_bank=10, hand_L=On("Ribs", -1), hand_R=Reach(.100, -.400, 1.180), elbows=OUT, palms=PALM)),
    (36, over(HELD, pelvis=(-.020, .000, -.190), chest_yaw=-28, chest_bank=-5, chest_pitch=28),
         over(RUN, pelvis=(.050, -.110, -.220), pelvis_pitch=16, chest_pitch=27, chest_bank=7, head_bank=9, hand_L=On("Ribs", -1), hand_R=On("Shoulder", 1), elbows=OUT, palms=PUSH)),
    (52, TUCK, RUN),
])

# The receiver has stopped and turned for it (CatchBackShoulder); his momentum takes him by, and an arm is all he can send back.
clip("ContestBackDefender", 58, STRIDE, [
    (0, RUN),
    (10, over(RUN, pelvis=(.0, .040, -.150), chest_yaw=-16, head_yaw=-50, chest_pitch=12)),
    (CATCH, over(RUN, pelvis=(.020, .090, -.200), pelvis_yaw=-34, pelvis_bank=5, chest_yaw=-74, chest_pitch=5, chest_bank=8, head_yaw=-88, head_pitch=-6,
                 hand_R=(-.330, .620, 1.560), hand_L=(-.080, -.420, 1.240), elbows=((.60, -.10, -.80), (-.75, .30, -.30)), palms=((-.60, -.60, -.30), (.40, .90, .10)))),
    (29, over(RUN, pelvis=(.030, .070, -.250), pelvis_yaw=-46, chest_yaw=-92, chest_pitch=18, head_yaw=-96, hand_R=(-.360, .480, 1.140), hand_L=(-.200, -.380, 1.120), elbows=OUT)),
    (43, over(RUN, pelvis=(.0, .010, -.210), pelvis_yaw=-24, chest_yaw=-52, chest_pitch=24, head_yaw=-66, hand_R=(-.400, .040, 1.060), hand_L=(-.060, -.420, 1.080), elbows=OUT)),
    (58, RUN),
])
# The boundary is on the receiver's right (CatchToeTap): he crowds him over it without going with him.
contest("ContestSideline", 60, {"Show": 12, "Catch": 22, "Secure": 32}, (.72, .0, 0), [
    (0, RUN, RUN),
    (12, RUN, over(RUN, pelvis=(-.040, -.030, -.150), chest_yaw=-16, chest_bank=-8, head_yaw=-34, hand_R=(-.380, -.330, 1.360), hand_L=(.300, -.140, 1.140), elbows=OUT)),
    (22, over(RUN, pelvis=(-.210, .020, -.190), chest_bank=-37, chest_yaw=-28), over(
        RUN, pelvis=(-.100, -.030, -.190), pelvis_bank=-8, chest_yaw=-28, chest_bank=-24, chest_pitch=24, head_yaw=-30, hand_R=(-.800, -.440, 1.450),
        hand_L=(-.180, -.480, 1.260), elbows=OUT, palms=PALM)),
    (31, over(RUN, pelvis=(-.300, .020, -.250), chest_bank=-30, chest_yaw=-20), over(
        RUN, pelvis=(-.070, .010, -.230), pelvis_bank=-3, chest_yaw=-18, chest_bank=-12, chest_pitch=28, head_yaw=-34, hand_R=(-.640, -.380, 1.100),
        hand_L=(.120, -.420, 1.100), elbows=OUT, palms=PALM)),
    # Leaning back in, heels dug: he is staying on this side of the line.
    (44, RUN, over(RUN, pelvis=(.040, .060, -.230), pelvis_bank=6, chest_yaw=-10, chest_bank=8, chest_pitch=16, head_yaw=-40, hand_R=(-.480, -.160, 1.200), hand_L=(.480, -.060, 1.200),
                   elbows=WIDE)),
    (60, RUN, RUN),
], receiver=False)

# --- Off the ground for it

JUMP = {"Load": 11, "Off": 17, "Catch": 28, "Land": 44}
RISE = over(RUN, pelvis=(.0, -.020, .320), pelvis_pitch=0, chest_pitch=0, head_pitch=-30, foot_L=(.150, .120, .420, 44), foot_R=(-.150, .260, .480, 60), elbows=UP, palms=FACE)
DOWNED = over(TUCK, pelvis=(.0, .010, -.300), pelvis_pitch=16, chest_pitch=34, chest_yaw=-18, head_pitch=8, foot_L=(.250, -.080, 0, 2), foot_R=(-.230, .120, 0, 12),
              hand_L=(.030, -.350, 1.120), hand_R=(-.180, -.300, 1.080), elbows=((.85, -.20, -.40), (-.44, .06, -.90)))
STAGGER = over(LOAD, pelvis=(.060, .020, -.320), pelvis_pitch=15, chest_pitch=33, chest_bank=6, head_yaw=-26, head_pitch=6, foot_L=(.300, -.140, 0, 0), foot_R=(-.200, .180, 0, 20),
               hand_L=(.480, -.300, 1.020), hand_R=(-.260, -.480, 1.000), elbows=OUT)
contest("ContestHigh", 64, JUMP, (.60, .06, 0), [
    (0, RUN, RUN),
    # Backside into him, so that the ball is on the far side.
    (10, over(LOAD, pelvis=(-.020, .010, -.340), chest_yaw=-10, hand_L=(.380, .060, 1.060)),
         over(RUN, pelvis=(-.010, -.010, -.260), pelvis_pitch=12, chest_pitch=26, chest_yaw=-8, head_yaw=-22, head_pitch=-20, hand_R=(-.300, .040, 1.020), hand_L=(.300, .120, 1.000))),
    (16, over(LOAD, pelvis=(-.020, -.020, -.040), pelvis_pitch=4, chest_pitch=8, chest_yaw=-8, head_pitch=-26, foot_L=(.170, .040, .040, 46), foot_R=(-.170, .100, .040, 50),
              hand_L=(.250, -.400, 1.400), hand_R=(-.250, -.430, 1.420), elbows=OUT),
         over(LOAD, pelvis=(-.020, -.010, -.200), pelvis_pitch=10, chest_pitch=18, chest_yaw=-8, head_yaw=-16, head_pitch=-28, foot_L=(.180, -.040, .0, 14), foot_R=(-.180, .120, .010, 34),
              hand_L=(.280, -.300, 1.260), hand_R=(-.260, -.420, 1.360), elbows=OUT)),
    (22, over(RISE, chest_yaw=-6, hand_L=(.130, -.360, 2.120), hand_R=(-.150, -.360, 2.140)),
         over(RISE, pelvis=(-.060, -.030, .160), chest_yaw=-10, chest_bank=-8, head_yaw=-14, foot_L=(.160, .140, .240, 48), foot_R=(-.150, -.060, .400, 20),
              hand_R=(-.420, -.330, 2.060), hand_L=On("Shoulder", 1, -.06))),
    (28, over(RISE, pelvis=(-.020, -.010, .420), pelvis_pitch=-2, chest_pitch=-5, chest_yaw=-6, chest_bank=-5, head_pitch=-34, foot_L=(.150, .160, .490, 46), foot_R=(-.150, .340, .600, 66),
              hand_L=(.050, -.330, 2.450), hand_R=(-.120, -.330, 2.450)),
         # A little late and a little lower, one arm for the ball and one on the man.
         over(RISE, pelvis=(-.130, -.050, .300), pelvis_bank=-6, chest_pitch=0, chest_yaw=-14, chest_bank=-20, head_yaw=-10, head_pitch=-32, foot_L=(.180, .240, .360, 56),
              foot_R=(-.130, -.040, .520, 26), hand_R=Reach(.060, -.340, 2.440), hand_L=On("Shoulder", 1, -.06), palms=PALM)),
    (35, over(RISE, pelvis=(-.030, .000, .290), pelvis_pitch=4, chest_pitch=14, chest_yaw=-20, chest_bank=-5, head_pitch=2, foot_L=(.180, .020, .330, 22), foot_R=(-.180, .160, .380, 34),
              hand_L=(.020, -.340, 1.820), hand_R=(-.150, -.290, 1.780), elbows=OUT),
         over(RISE, pelvis=(-.110, -.050, .200), pelvis_bank=-5, pelvis_pitch=6, chest_pitch=14, chest_yaw=-4, chest_bank=-16, head_yaw=-18, head_pitch=-8, foot_L=(.210, .120, .250, 34),
              foot_R=(-.150, .020, .320, 18), hand_R=Reach(.110, -.330, 1.900), hand_L=On("Shoulder", 1, -.06), elbows=OUT)),
    (43, over(DOWNED, pelvis=(-.020, .000, -.120), pelvis_pitch=9, chest_pitch=24, foot_L=(.210, -.060, .010, -4), foot_R=(-.210, .080, .010, 16), hand_L=(.020, -.340, 1.330),
              hand_R=(-.170, -.290, 1.290)),
         over(STAGGER, pelvis=(-.020, -.010, -.140), pelvis_pitch=9, chest_pitch=22, chest_bank=-4, foot_L=(.230, .010, .020, 10), foot_R=(-.200, .120, .0, 26),
              hand_L=(.440, -.260, 1.240), hand_R=(-.330, -.450, 1.260))),
    (49, DOWNED, STAGGER),
    (64, TUCK, over(RUN, head_yaw=-22)),
])

# They meet up there.  He has the ball, and his legs go one way while the rest of him goes the other.
contest("ContestMidair", 68, dict(JUMP, Hit=31), (.80, -.10, -34), [
    (0, RUN, RUN),
    (10, LOAD, over(LOAD, pelvis=(.0, -.040, -.300), head_yaw=16)),
    (16, over(LOAD, pelvis=(.0, -.020, -.040), pelvis_pitch=4, chest_pitch=8, head_pitch=-26, foot_L=(.170, .040, .040, 46), foot_R=(-.170, .100, .040, 50),
              hand_L=(.250, -.400, 1.400), hand_R=(-.250, -.430, 1.420), elbows=OUT),
         over(RUN, pelvis=(.0, -.080, -.060), pelvis_pitch=12, chest_pitch=20, head_yaw=14, head_pitch=-14, foot_L=(.170, .200, .020, 52), foot_R=(-.180, -.160, .260, 14),
              hand_L=(.260, -.440, 1.380), hand_R=(-.260, -.440, 1.420), elbows=OUT)),
    (22, over(RISE, hand_L=(.140, -.360, 2.120), hand_R=(-.140, -.370, 2.120)),
         over(RISE, pelvis=(.0, -.130, .140), pelvis_pitch=16, chest_pitch=22, foot_L=(.160, .400, .340, 70), foot_R=(-.170, -.060, .460, 30), hand_L=(.180, -.560, 1.840),
              hand_R=(-.160, -.580, 1.900), palms=PALM)),
    (28, over(RISE, pelvis=(.0, -.010, .420), pelvis_pitch=-2, chest_pitch=-5, head_pitch=-34, foot_L=(.150, .160, .490, 46), foot_R=(-.150, .340, .600, 66),
              hand_L=(.085, -.330, 2.450), hand_R=(-.085, -.330, 2.450)),
         over(RISE, pelvis=(.0, -.260, .200), pelvis_pitch=26, chest_pitch=34, chest_yaw=-14, foot_L=(.160, .460, .400, 84), foot_R=(-.180, .160, .460, 56),
              hand_R=Reach(.060, -.360, 2.340), hand_L=(.220, -.660, 1.640), palms=PALM)),
    # Shoulder into his ribs: he folds round the ball and is turned in the air.
    (33, over(RISE, pelvis=(-.120, .030, .330), pelvis_bank=-14, pelvis_pitch=4, chest_pitch=16, chest_bank=10, chest_yaw=-20, head_pitch=10, head_bank=14, foot_L=(.060, .060, .520, 30),
              foot_R=(-.340, .160, .480, 40), hand_L=(.040, -.330, 1.940), hand_R=(-.130, -.300, 1.880), elbows=OUT),
         over(RISE, pelvis=(.0, -.280, .150), pelvis_pitch=24, chest_pitch=42, chest_yaw=-18, head_pitch=10, foot_L=(.170, .420, .320, 80), foot_R=(-.180, .200, .340, 56),
              hand_R=On("Ribs", 1), hand_L=On("Chest", 1), elbows=OUT, palms=PUSH)),
    (39, over(RISE, pelvis=(-.190, .060, .100), pelvis_bank=-16, pelvis_pitch=6, chest_pitch=30, chest_bank=6, chest_yaw=-26, head_pitch=18, foot_L=(-.020, -.040, .300, 6),
              foot_R=(-.380, .060, .200, 10), hand_L=(-.020, -.360, 1.600), hand_R=(-.200, -.290, 1.540), elbows=OUT),
         over(RUN, pelvis=(.0, -.200, -.020), pelvis_pitch=18, chest_pitch=36, foot_L=(.190, .220, .180, 40), foot_R=(-.190, .060, .160, 20), hand_L=(.320, -.480, 1.180),
              hand_R=(-.340, -.420, 1.160), elbows=OUT)),
    # One foot, a hop, then the other.
    (46, over(DOWNED, pelvis=(-.150, .020, -.310), pelvis_bank=-7, chest_pitch=43, chest_bank=-9, foot_L=(.000, .100, .140, 22), foot_R=(-.340, -.060, 0, -2)),
         over(STAGGER, pelvis=(.0, -.100, -.330), chest_pitch=42, chest_bank=0, hand_L=(.440, -.460, .900))),
    (56, over(DOWNED, pelvis=(-.040, -.020, -.280), chest_pitch=36, foot_L=(.240, -.180, 0, -4), foot_R=(-.260, .180, .060, 30)), STAGGER),
    (68, TUCK, over(RUN, head_yaw=-18)),
])

# --- What became of it

# He sees who is coming before he has it: takes it and folds up round it, and lets the hit arrive.
clip("ContestBrace", 46, STRIDE, [
    (0, RUN),
    (10, over(RUN, chest_pitch=16, head_pitch=0, hand_L=(.180, -.400, 1.240), hand_R=(-.180, -.400, 1.250), elbows=DOWN, palms=FACE)),
    (CATCH, over(RUN, pelvis=(.0, -.030, -.140), chest_pitch=18, head_pitch=10, hand_L=(.085, -.510, 1.330), hand_R=(-.085, -.510, 1.330), elbows=DOWN, palms=FACE)),
    (25, over(RUN, pelvis=(.0, -.030, -.250), pelvis_pitch=16, chest_pitch=39, chest_yaw=-12, head_pitch=30, hand_L=(.030, -.390, 1.090), hand_R=(-.120, -.370, 1.060),
              elbows=((.52, .02, -.85), (-.52, .02, -.85)), palms=CRADLE)),
    (34, over(TUCK, pelvis=(.0, -.030, -.230), pelvis_pitch=16, chest_pitch=38, chest_yaw=-10, head_pitch=22, hand_L=(.030, -.370, 1.080))),
    (46, TUCK),
])
# Raked out of his hands on the left: the arms go with it, and he turns to see where.
clip("ContestLost", 46, {"Catch": 0, "Open": 7}, [
    (0, over(RUN, pelvis=(-.030, -.020, -.120), chest_yaw=-10, chest_pitch=13, head_pitch=4, hand_L=(.060, -.470, 1.500), hand_R=(-.100, -.460, 1.500), elbows=OUT, palms=FACE)),
    (5, over(RUN, pelvis=(-.010, -.010, -.140), chest_yaw=12, chest_pitch=20, chest_bank=5, head_yaw=10, head_pitch=14, hand_L=(.320, -.480, 1.220), hand_R=(.020, -.560, 1.260), elbows=OUT)),
    (12, over(RUN, pelvis=(.0, -.020, -.170), chest_yaw=24, chest_pitch=30, chest_bank=7, head_yaw=34, head_pitch=22, hand_L=(.470, -.260, .980), hand_R=(-.080, -.560, .950), elbows=OUT)),
    (26, over(RUN, pelvis=(.0, -.010, -.150), chest_yaw=16, chest_pitch=26, head_yaw=46, head_pitch=18, hand_L=(.360, -.240, .960), hand_R=(-.270, -.340, .930), elbows=OUT)),
    (46, RUN),
])
# The arm that went across gets it instead: he pins it, and his back is what the receiver sees.
clip("ContestPick", 50, {"Catch": 0, "Secure": 13}, [
    (0, over(RUN, pelvis=(-.110, -.060, -.120), pelvis_bank=-7, chest_yaw=-24, chest_bank=-19, chest_pitch=21, head_yaw=-26, hand_R=(-.640, -.480, 1.520), hand_L=(-.200, -.560, 1.400),
             elbows=OUT, palms=PALM)),
    (6, over(RUN, pelvis=(-.060, -.050, -.140), chest_yaw=-6, chest_bank=-9, chest_pitch=24, head_yaw=-16, head_pitch=14, hand_R=(-.310, -.450, 1.300), hand_L=(-.120, -.460, 1.280),
             elbows=OUT, palms=FACE)),
    (14, over(RUN, pelvis=(.0, -.050, -.160), chest_yaw=20, chest_pitch=30, head_yaw=10, head_pitch=16, hand_L=(.110, -.380, 1.150), hand_R=(-.090, -.360, 1.160), elbows=DOWN, palms=CRADLE)),
    (28, over(TUCK, chest_yaw=10, chest_pitch=27)),
    (50, TUCK),
])
# Too late: the arm falls through where it was and finds the man.
clip("ContestBeaten", 46, {"Catch": 0, "Grab": 13}, [
    (0, over(RUN, pelvis=(-.110, -.060, -.120), pelvis_bank=-7, chest_yaw=-24, chest_bank=-19, chest_pitch=21, head_yaw=-26, hand_R=(-.640, -.500, 1.520), hand_L=(.360, -.060, 1.200),
             elbows=OUT, palms=PALM)),
    (7, over(RUN, pelvis=(-.110, -.080, -.170), pelvis_bank=-6, chest_yaw=-14, chest_bank=-18, chest_pitch=32, head_yaw=-26, hand_R=(-.500, -.560, 1.170), hand_L=(.160, -.420, 1.180), elbows=OUT)),
    (14, over(RUN, pelvis=(-.070, -.070, -.190), chest_yaw=-26, chest_bank=-10, chest_pitch=33, head_yaw=-24, hand_R=(-.580, -.360, 1.180), hand_L=(-.220, -.520, 1.140), elbows=OUT, palms=PUSH)),
    (28, over(RUN, pelvis=(-.020, -.050, -.150), chest_yaw=-12, chest_pitch=27, head_yaw=-24, hand_R=(-.440, -.400, 1.120), hand_L=(-.020, -.460, 1.100), elbows=OUT, palms=PUSH)),
    (46, RUN),
])
