"""Tackling clips for the M3 library: strikes, held loops, paired finishes, misses, escapes, stumbles and rises.

These are what the client's contact solver (TackleFollowThrough) steers its muscles toward.  The solver owns the real
contact: it moves the roots, holds the hands on the carrier and lets go of the clip region by region as a man loses his
feet.  So the clips concentrate on what a solver cannot invent: pad level, which shoulder leads, footwork, how a body
folds, and how it gets up again.

Naming: the base name leads with the right shoulder, or belongs to a tackler on the carrier's right, or drops onto the
left side.  The same name with ``Left`` appended is baked from the mirrored keys.  Key times are frames at 60 FPS.  In a
finish both halves share one clock: their markers are the moments they have to reach together.
"""

from poses import ground_pose, mirrored, pose

CLIPS = {}
KEYS = {}

WIDE = ((.62, -.20, -.70), (-.62, -.20, -.70))
ROUND = ((.55, -.30, -.62), (-.55, -.30, -.62))
PRONE_ELBOWS = ((.73, .15, .67), (-.73, .15, .67))
FLAT_PALMS = ((-.18, -.06, -.98), (.18, -.06, -.98))
CLASP_PALMS = ((-.80, .30, -.45), (.80, .30, -.45))
SUPINE = (0, -.45, .88)


def clip(name, frames, phases, keys, loop=False, left=True, left_name=None):
    """Register a clip and, unless it is symmetric, its mirror image."""
    assert keys[0][0] == 0 and keys[-1][0] == frames, name
    spec = {"frames": frames, "loop": loop, "phases": phases}
    timed = [(frame / frames, dict(values)) for frame, values in keys]
    if any(isinstance(values["knee_pole"][0], tuple) for _, values in timed):
        # One knee turns on its own somewhere in the clip, so both need their own pole throughout.
        for _, values in timed:
            pole = values["knee_pole"]
            values["knee_pole"] = pole if isinstance(pole[0], tuple) else (pole, pole)
    CLIPS[name] = spec
    KEYS[name] = lambda: timed
    if left:
        mirror_name = left_name or name + "Left"
        CLIPS[mirror_name] = dict(spec)
        KEYS[mirror_name] = lambda: mirrored(timed)


# --- Held loops ---------------------------------------------------------------------------------------------------

def _wrap_drive(phase):
    """Short choppy steps under a clasped wrap, hips low, chest into the carrier."""
    back, front = (.17, 0, 24), (-.27, 0, -2)
    passing, planted = (-.03, .10, 12), (-.05, 0, 6)
    feet = {0: (front, back), 1: (planted, passing), 2: (back, front), 3: (passing, planted)}[phase]
    sway = 1 if phase in (0, 1) else -1
    return pose(pelvis=(.005 + .010 * sway, -.130, -.270 + (.024 if phase % 2 else 0)), pelvis_pitch=19,
                pelvis_yaw=3 * sway, chest_pitch=39 + (1.5 if phase % 2 else 0), chest_yaw=9 - 3 * sway,
                chest_bank=5 + 1.5 * sway, head_pitch=6, head_bank=6,
                foot_L=(.235, *feet[0]), foot_R=(-.225, *feet[1]), foot_yaw=(9, -9),
                hand_L=(.105, -.620, 1.050), hand_R=(-.105, -.640, 1.020), elbows=ROUND, palms=CLASP_PALMS)


clip("WrapDrive", 34, {"StepLeft": 1, "StepRight": 18},
     [(0, _wrap_drive(0)), (8, _wrap_drive(1)), (17, _wrap_drive(2)), (25, _wrap_drive(3)), (34, _wrap_drive(0))],
     loop=True)


def _leg_drive(phase):
    """The carrier fighting for ground with weight on him: pads over his knees, high recovery, ball covered."""
    push, plant = (.27, 0, 36), (-.27, 0, -4)
    knee, under = (-.10, .19, 26), (-.02, 0, 8)
    feet = {0: (plant, push), 1: (under, knee), 2: (push, plant), 3: (knee, under)}[phase]
    sway = 1 if phase in (0, 1) else -1
    return pose(pelvis=(.012 * sway, -.080, -.225 + (.030 if phase % 2 else 0)), pelvis_pitch=18,
                pelvis_yaw=4 * sway, chest_pitch=39, chest_yaw=-4 * sway, chest_bank=2 * sway, head_pitch=9,
                foot_L=(.205, *feet[0]), foot_R=(-.205, *feet[1]), foot_yaw=(7, -7),
                hand_L=(.050, -.330, 1.070), hand_R=(-.140, -.255, 1.035))


clip("LegDrive", 32, {"StepLeft": 1, "StepRight": 17},
     [(0, _leg_drive(0)), (8, _leg_drive(1)), (16, _leg_drive(2)), (24, _leg_drive(3)), (32, _leg_drive(0))],
     loop=True, left=False)


def _drag_hold(sway=0.0):
    """Hanging on: arms locked round him, hips dead, knees and toes trailing on the turf."""
    return pose(pelvis=(.014 * sway, -.060 + .012 * sway, -.545), pelvis_pitch=46, pelvis_bank=3 * sway,
                chest_pitch=56 + 1.5 * sway, chest_yaw=8, chest_bank=4 + 2 * sway, head_pitch=20, head_yaw=-14,
                foot_L=(.175, .560 + .02 * sway, .020, 78), foot_R=(-.165, .600 - .02 * sway, .025, 82),
                foot_yaw=(6, -6), hand_L=(.100, -.690, .800), hand_R=(-.100, -.700, .770),
                elbows=ROUND, palms=CLASP_PALMS, knee_pole=(0, -.62, -.70))


clip("DragHold", 40, {"Set": 1}, [(0, _drag_hold()), (10, _drag_hold(1)), (20, _drag_hold()), (30, _drag_hold(-1)),
                                  (40, _drag_hold())], loop=True)

# --- Strikes ------------------------------------------------------------------------------------------------------

clip("TackleWrap", 48, {"Engage": 7, "Impact": 16, "Settle": 40}, [
    # Break down, near foot up, then the right shoulder goes through him with the head outside and up.
    (0, pose(pelvis=(.010, -.010, -.200), pelvis_pitch=10, chest_pitch=26, chest_yaw=-4, head_pitch=-2,
             foot_L=(.230, -.170, 0, -4), foot_R=(-.230, .200, 0, 18), foot_yaw=(10, -8),
             hand_L=(.330, -.330, 1.080), hand_R=(-.330, -.310, 1.060), elbows=WIDE)),
    (8, pose(pelvis=(.004, -.060, -.300), pelvis_pitch=20, chest_pitch=39, chest_yaw=-9, head_pitch=-1,
             foot_L=(.235, -.210, 0, 0), foot_R=(-.225, -.010, .085, 12), foot_yaw=(11, -8),
             hand_L=(.430, -.470, 1.010), hand_R=(-.430, -.430, .980), elbows=WIDE)),
    (15, pose(pelvis=(-.020, -.150, -.320), pelvis_pitch=24, chest_pitch=43, chest_yaw=18, chest_bank=8,
              head_pitch=6, head_bank=9, head_yaw=4,
              foot_L=(.230, .150, 0, 26), foot_R=(-.205, -.290, 0, -5), foot_yaw=(10, -6),
              hand_L=(.310, -.680, 1.030), hand_R=(-.260, -.700, 1.020), elbows=ROUND)),
    (24, pose(pelvis=(-.008, -.160, -.255), pelvis_pitch=18, chest_pitch=37, chest_yaw=14, chest_bank=7,
              head_pitch=5, head_bank=8,
              foot_L=(.230, -.080, .095, 10), foot_R=(-.210, -.110, 0, 18), foot_yaw=(9, -7),
              hand_L=(.120, -.640, 1.090), hand_R=(-.115, -.660, 1.060), elbows=ROUND, palms=CLASP_PALMS)),
    (34, pose(pelvis=(.000, -.145, -.270), pelvis_pitch=19, chest_pitch=39, chest_yaw=10, chest_bank=6,
              head_pitch=6, head_bank=7,
              foot_L=(.235, -.310, 0, -2), foot_R=(-.215, .120, 0, 30), foot_yaw=(9, -8),
              hand_L=(.105, -.620, 1.060), hand_R=(-.105, -.640, 1.030), elbows=ROUND, palms=CLASP_PALMS)),
    (48, _wrap_drive(0)),
])

clip("TackleDrive", 42, {"Engage": 7, "Impact": 16, "Settle": 38}, [
    # The big hit: hips coil under him, then unload up and through as the far leg swings past.
    (0, pose(pelvis=(-.020, .000, -.215), pelvis_pitch=12, chest_pitch=28, chest_yaw=-15, head_pitch=-3, head_yaw=8,
             foot_L=(.225, -.190, 0, 0), foot_R=(-.240, .220, 0, 24), foot_yaw=(10, -12),
             hand_L=(.330, -.280, 1.010), hand_R=(-.360, -.140, .930), elbows=WIDE)),
    (8, pose(pelvis=(-.024, -.050, -.395), pelvis_pitch=32, chest_pitch=54, chest_yaw=-13, head_pitch=6, head_yaw=6,
             foot_L=(.230, -.230, 0, 4), foot_R=(-.230, .020, .080, 16), foot_yaw=(11, -10),
             hand_L=(.400, -.430, .860), hand_R=(-.400, -.300, .800), elbows=WIDE)),
    (15, pose(pelvis=(-.024, -.190, -.355), pelvis_pitch=33, chest_pitch=50, chest_yaw=24, chest_bank=10,
              head_pitch=9, head_bank=11, head_yaw=2,
              foot_L=(.225, .240, 0, 40), foot_R=(-.200, -.330, 0, -5), foot_yaw=(10, -5),
              hand_L=(.300, -.710, .960), hand_R=(-.250, -.760, .980), elbows=ROUND)),
    (23, pose(pelvis=(-.006, -.250, -.180), pelvis_pitch=15, chest_pitch=33, chest_yaw=18, chest_bank=7,
              head_pitch=0, head_bank=8,
              foot_L=(.220, -.140, .115, 6), foot_R=(-.205, -.130, 0, 30), foot_yaw=(9, -7),
              hand_L=(.130, -.690, 1.140), hand_R=(-.115, -.710, 1.110), elbows=ROUND, palms=CLASP_PALMS)),
    (32, pose(pelvis=(.000, -.200, -.235), pelvis_pitch=18, chest_pitch=38, chest_yaw=12, chest_bank=6,
              head_pitch=5, head_bank=7,
              foot_L=(.230, -.360, 0, -3), foot_R=(-.215, .080, 0, 32), foot_yaw=(9, -8),
              hand_L=(.110, -.660, 1.080), hand_R=(-.105, -.680, 1.050), elbows=ROUND, palms=CLASP_PALMS)),
    (42, _wrap_drive(0)),
])

clip("TackleLowWrap", 42, {"Engage": 8, "Impact": 19, "Clasp": 28}, [
    # Drop under his pads, near shoulder at the thigh, trailing knee to the turf, arms round both legs.
    (0, pose(pelvis=(.006, .000, -.240), pelvis_pitch=16, chest_pitch=34, head_pitch=2,
             foot_L=(.240, -.180, 0, 0), foot_R=(-.230, .200, 0, 22), foot_yaw=(12, -10),
             hand_L=(.340, -.340, .940), hand_R=(-.340, -.320, .920), elbows=WIDE)),
    (9, pose(pelvis=(.004, -.060, -.460), pelvis_pitch=38, chest_pitch=60, chest_yaw=-6, head_pitch=14,
             foot_L=(.245, -.250, 0, 2), foot_R=(-.225, .270, 0, 42), foot_yaw=(13, -9),
             hand_L=(.400, -.500, .700), hand_R=(-.400, -.470, .670), elbows=WIDE)),
    (18, pose(pelvis=(-.012, -.250, -.545), pelvis_pitch=48, chest_pitch=70, chest_yaw=16, chest_bank=8,
              head_pitch=26, head_bank=8,
              foot_L=(.240, -.260, 0, 14), foot_R=(-.190, .400, .015, 66), foot_yaw=(12, -7),
              hand_L=(.300, -.830, .580), hand_R=(-.260, -.850, .560), elbows=ROUND,
              knee_pole=((0, -.8, .4), (0, -.7, -.6)))),
    (27, pose(pelvis=(.000, -.300, -.560), pelvis_pitch=50, chest_pitch=72, chest_yaw=12, chest_bank=6,
              head_pitch=28, head_bank=6,
              foot_L=(.220, .020, .030, 32), foot_R=(-.180, .470, .020, 76), foot_yaw=(9, -6),
              hand_L=(.120, -.800, .560), hand_R=(-.115, -.820, .530), elbows=ROUND, palms=CLASP_PALMS,
              knee_pole=((0, -.8, -.2), (0, -.6, -.7)))),
    (42, _drag_hold()),
])

clip("TackleSide", 42, {"Engage": 7, "Impact": 16, "Clasp": 25}, [
    # Running across him: cut off the angle, shoulder through the ribs, far arm round the front, then sink.
    (0, pose(pelvis=(.014, -.010, -.190), pelvis_pitch=10, chest_pitch=26, chest_yaw=-10, head_yaw=8,
             foot_L=(.205, -.260, 0, -4), foot_R=(-.200, .300, .030, 36), foot_yaw=(6, -8),
             hand_L=(.330, -.320, 1.090), hand_R=(-.350, -.220, 1.030), elbows=WIDE)),
    (8, pose(pelvis=(.000, -.080, -.290), pelvis_pitch=20, chest_pitch=39, chest_yaw=2, chest_bank=-5, head_yaw=8,
             foot_L=(.215, -.080, 0, 6), foot_R=(-.190, -.060, .110, 10), foot_yaw=(6, -8),
             hand_L=(.400, -.500, 1.040), hand_R=(-.420, -.560, .980), elbows=WIDE)),
    (15, pose(pelvis=(-.028, -.190, -.345), pelvis_pitch=26, chest_pitch=46, chest_yaw=26, chest_bank=-6,
              head_pitch=6, head_yaw=12,
              foot_L=(.210, .280, 0, 42), foot_R=(-.180, -.340, 0, -4), foot_yaw=(6, -4),
              hand_L=(.330, -.660, 1.030), hand_R=(-.300, -.740, .980), elbows=ROUND)),
    (24, pose(pelvis=(-.018, -.220, -.375), pelvis_pitch=28, chest_pitch=48, chest_yaw=20, chest_bank=-4,
              head_pitch=8, head_yaw=10,
              foot_L=(.240, -.100, .080, 14), foot_R=(-.185, -.060, 0, 22), foot_yaw=(8, -5),
              hand_L=(.120, -.690, .980), hand_R=(-.115, -.710, .940), elbows=ROUND, palms=CLASP_PALMS)),
    (42, pose(pelvis=(.000, -.170, -.420), pelvis_pitch=30, chest_pitch=50, chest_yaw=12, head_pitch=12,
              foot_L=(.290, -.310, 0, -2), foot_R=(-.190, .250, 0, 46), foot_yaw=(12, -6),
              hand_L=(.105, -.680, .930), hand_R=(-.105, -.700, .890), elbows=ROUND, palms=CLASP_PALMS)),
])

clip("TackleRearDrag", 48, {"Reach": 8, "Impact": 16, "Sit": 28, "Drag": 48}, [
    # Catch him from behind, clamp the waist, then sit the hips back and become dead weight.
    (0, pose(pelvis=(.010, -.010, -.150), pelvis_pitch=8, chest_pitch=22, head_yaw=2,
             foot_L=(.190, -.300, 0, -4), foot_R=(-.190, .320, .060, 48),
             hand_L=(.300, -.380, 1.180), hand_R=(-.310, -.260, 1.140), elbows=WIDE)),
    (8, pose(pelvis=(.006, -.060, -.190), pelvis_pitch=14, chest_pitch=31, chest_yaw=-4,
             foot_L=(.195, .020, 0, 14), foot_R=(-.190, -.080, .130, 12),
             hand_L=(.370, -.680, 1.130), hand_R=(-.370, -.660, 1.100), elbows=WIDE)),
    (15, pose(pelvis=(-.004, -.110, -.235), pelvis_pitch=16, chest_pitch=33, chest_yaw=10, head_yaw=-16,
              foot_L=(.200, .260, 0, 40), foot_R=(-.190, -.340, 0, -6),
              hand_L=(.270, -.700, 1.060), hand_R=(-.250, -.710, 1.030), elbows=ROUND)),
    (27, pose(pelvis=(.004, .040, -.440), pelvis_pitch=10, chest_pitch=36, chest_yaw=8, head_pitch=4, head_yaw=-20,
              foot_L=(.215, -.110, 0, -4), foot_R=(-.205, -.250, 0, -8), foot_yaw=(9, -9),
              hand_L=(.105, -.580, .960), hand_R=(-.100, -.590, .920), elbows=ROUND, palms=CLASP_PALMS)),
    (37, pose(pelvis=(.012, .030, -.570), pelvis_pitch=26, chest_pitch=48, chest_yaw=8, head_pitch=12, head_yaw=-18,
              foot_L=(.205, .300, .020, 50), foot_R=(-.195, .160, .040, 38), foot_yaw=(8, -8),
              hand_L=(.100, -.640, .860), hand_R=(-.100, -.650, .830), elbows=ROUND, palms=CLASP_PALMS,
              knee_pole=(0, -.9, -.2))),
    (48, _drag_hold()),
])

clip("TackleHit", 33, {"Load": 7, "Impact": 14, "Follow": 24}, [
    # A shoulder with no wrap behind it: forearms stay home, the whole near side goes through the target.
    (0, pose(pelvis=(-.014, .000, -.200), pelvis_pitch=9, chest_pitch=25, chest_yaw=-17, head_yaw=8,
             foot_L=(.215, -.180, 0, -2), foot_R=(-.230, .210, 0, 22), foot_yaw=(9, -11),
             hand_L=(.200, -.280, 1.150), hand_R=(-.250, -.110, 1.060))),
    (7, pose(pelvis=(-.026, -.060, -.330), pelvis_pitch=24, chest_pitch=43, chest_yaw=-22, chest_bank=-4, head_yaw=12,
             foot_L=(.220, -.220, 0, 2), foot_R=(-.225, .000, .080, 14), foot_yaw=(10, -9),
             hand_L=(.210, -.400, 1.020), hand_R=(-.230, -.230, .960))),
    (13, pose(pelvis=(-.016, -.210, -.250), pelvis_pitch=22, chest_pitch=38, chest_yaw=30, chest_bank=10,
              head_pitch=3, head_bank=8, head_yaw=2,
              foot_L=(.215, .230, 0, 38), foot_R=(-.200, -.330, 0, -4), foot_yaw=(9, -4),
              hand_L=(.190, -.340, 1.080), hand_R=(-.120, -.420, 1.090))),
    (22, pose(pelvis=(.014, -.230, -.190), pelvis_pitch=12, chest_pitch=28, chest_yaw=33, chest_bank=5, head_yaw=10,
              foot_L=(.225, -.110, .090, 8), foot_R=(-.205, -.110, 0, 22), foot_yaw=(10, -6),
              hand_L=(.300, -.220, 1.080), hand_R=(-.120, -.440, 1.130))),
    (33, pose(pelvis=(.012, -.100, -.190), pelvis_pitch=8, chest_pitch=24, chest_yaw=8,
              foot_L=(.230, -.300, 0, -2), foot_R=(-.215, .110, 0, 24), foot_yaw=(9, -8),
              hand_L=(.280, -.300, 1.110), hand_R=(-.260, -.290, 1.110))),
])


def _dive_landing(**overrides):
    return dict(ground_pose(), **overrides)


clip("TackleDive", 60, {"Engage": 10, "Impact": 30, "Settle": 54}, [
    # Off one foot: plant the left, drive the right knee, lay out behind the hands and land on the chest.
    (0, pose(pelvis=(.012, .000, -.150), chest_pitch=19, foot_L=(.190, -.090, 0, 0), foot_R=(-.190, .230, .050, 34),
             hand_L=(.270, -.250, 1.130), hand_R=(-.280, -.190, 1.100))),
    (8, pose(pelvis=(.014, -.050, -.330), pelvis_pitch=20, chest_pitch=36, head_pitch=-2,
             foot_L=(.190, -.120, 0, 2), foot_R=(-.185, .240, .140, 52), foot_yaw=(7, -7),
             hand_L=(.290, -.300, .980), hand_R=(-.300, -.250, .960), elbows=WIDE)),
    (16, pose(pelvis=(.006, -.220, -.235), pelvis_pitch=36, chest_pitch=46, head_pitch=10,
              foot_L=(.180, .300, .010, 56), foot_R=(-.180, .000, .270, 34),
              hand_L=(.300, -.690, 1.080), hand_R=(-.300, -.720, 1.060), elbows=ROUND,
              knee_pole=((0, -.9, -.35), (0, -1, 0)))),
    (23, pose(pelvis=(.002, -.300, -.300), pelvis_pitch=50, chest_pitch=58, head_pitch=22,
              foot_L=(.165, .470, .270, 100), foot_R=(-.172, .280, .330, 86),
              hand_L=(.310, -.960, .850), hand_R=(-.310, -.970, .830), elbows=((.63, -.49, -.53), (-.63, -.49, -.53)),
              knee_pole=(0, -.80, -.55))),
    (29, pose(pelvis=(.000, -.320, -.575), pelvis_pitch=65, chest_pitch=80, head_pitch=45,
              foot_L=(.156, .440, .165, 130), foot_R=(-.155, .440, .170, 128),
              hand_L=(.281, -1.15, .48), hand_R=(-.273, -1.16, .47), elbows=((.67, -.51, -.38), (-.67, -.51, -.38)),
              palms=((-.76, -.04, -.65), (.76, -.04, -.65)), knee_pole=(0, -.42, -.91))),
    (42, _dive_landing(pelvis=(.004, -.346, -.793), head_yaw=24, foot_L=(.158, .560, .060, 158),
                       foot_R=(-.168, .568, .030, 166), hand_L=(.346, -1.025, .229), hand_R=(-.306, -1.020, .238))),
    (60, ground_pose()),
])

clip("TackleShoestring", 57, {"Launch": 14, "Impact": 28, "Settle": 48}, [
    # Last chance: full lay-out, one hand snapping at the ankle, the other forearm taking the fall.
    (0, pose(pelvis=(.012, .000, -.170), chest_pitch=22, foot_L=(.190, -.100, 0, 0), foot_R=(-.190, .240, .060, 36),
             hand_L=(.280, -.260, 1.080), hand_R=(-.290, -.200, 1.050))),
    (7, pose(pelvis=(.014, -.080, -.380), pelvis_pitch=30, chest_pitch=48, head_pitch=6,
             foot_L=(.190, -.100, 0, 6), foot_R=(-.185, .260, .130, 56), foot_yaw=(7, -7),
             hand_L=(.300, -.430, .820), hand_R=(-.300, -.480, .800), elbows=WIDE)),
    (15, pose(pelvis=(.008, -.250, -.430), pelvis_pitch=54, chest_pitch=66, chest_yaw=10, head_pitch=24,
              foot_L=(.178, .370, .030, 74), foot_R=(-.176, .260, .240, 76),
              hand_L=(.330, -.800, .640), hand_R=(-.260, -.980, .660), elbows=((.63, -.40, -.55), (-.55, -.55, -.45)),
              knee_pole=(0, -.75, -.60))),
    (27, pose(pelvis=(.004, -.340, -.740), pelvis_pitch=75, chest_pitch=85, chest_yaw=12, chest_bank=3, head_pitch=52,
              foot_L=(.162, .510, .130, 146), foot_R=(-.165, .520, .150, 142),
              hand_L=(.360, -.860, .230), hand_R=(-.170, -1.250, .250), elbows=((.70, .10, .55), (-.60, -.50, .10)),
              palms=((-.18, -.06, -.98), (.60, -.20, -.76)), knee_pole=(0, -.30, -.95))),
    (40, _dive_landing(chest_yaw=8, head_yaw=14, hand_L=(.372, -.900, .215), hand_R=(-.190, -1.190, .205))),
    (57, _dive_landing(hand_L=(.366, -.930, .212), hand_R=(-.220, -1.120, .215))),
])

clip("TackleStrip", 42, {"Engage": 7, "Impact": 16, "Punch": 22}, [
    # Near arm wraps, far fist comes down through the ball and rakes it back.
    (0, pose(pelvis=(.010, -.010, -.190), pelvis_pitch=9, chest_pitch=25, chest_yaw=-4,
             foot_L=(.215, -.220, 0, -3), foot_R=(-.215, .250, .020, 28), foot_yaw=(8, -8),
             hand_L=(.340, -.240, 1.260), hand_R=(-.340, -.320, 1.070), elbows=WIDE)),
    (8, pose(pelvis=(.002, -.070, -.270), pelvis_pitch=17, chest_pitch=35, chest_yaw=-12,
             foot_L=(.220, -.160, 0, 2), foot_R=(-.210, -.010, .095, 12), foot_yaw=(9, -8),
             hand_L=(.380, -.380, 1.360), hand_R=(-.420, -.480, 1.010), elbows=((.70, -.10, -.30), (-.62, -.20, -.70)))),
    (15, pose(pelvis=(-.018, -.150, -.300), pelvis_pitch=21, chest_pitch=41, chest_yaw=16, chest_bank=5,
              foot_L=(.220, .170, 0, 28), foot_R=(-.200, -.290, 0, -4), foot_yaw=(9, -6),
              hand_L=(.180, -.640, 1.230), hand_R=(-.260, -.690, 1.010), elbows=ROUND)),
    (22, pose(pelvis=(-.012, -.160, -.320), pelvis_pitch=22, chest_pitch=44, chest_yaw=24, chest_bank=6,
              foot_L=(.225, -.060, .085, 10), foot_R=(-.205, -.120, 0, 18), foot_yaw=(9, -6),
              hand_L=(.060, -.620, 1.020), hand_R=(-.180, -.660, 1.010), elbows=ROUND)),
    (32, pose(pelvis=(.000, -.140, -.290), pelvis_pitch=20, chest_pitch=40, chest_yaw=12,
              foot_L=(.235, -.310, 0, -2), foot_R=(-.215, .120, 0, 30), foot_yaw=(9, -8),
              hand_L=(.160, -.480, 1.040), hand_R=(-.120, -.640, 1.030), elbows=ROUND)),
    (42, _wrap_drive(0)),
])

# --- Resting shapes the finishes end in ----------------------------------------------------------------------------


def _supine(**overrides):
    """On the back, chin tucked, one knee still up."""
    values = pose(pelvis=(.010, .420, -.852), pelvis_pitch=-84, chest_pitch=-84, chest_yaw=3, head_pitch=-62,
                  foot_L=(.230, -.440, 0, -20), foot_R=(-.200, -.110, 0, 0), foot_yaw=(14, -10),
                  hand_L=(.440, .620, .160), hand_R=(-.170, .640, .400), knee_pole=(0, -.45, .88),
                  elbows=((.80, .10, -.45), (-.80, .10, -.45)), palms=((-.20, -.30, -.93), (.85, -.29, -.43)))
    values.update(overrides)
    return values


def _side_left(**overrides):
    """On the left hip and shoulder, knees drawn, the right arm over the ball."""
    values = pose(pelvis=(.280, -.020, -.700), pelvis_bank=83, pelvis_yaw=-20, chest_pitch=16, chest_bank=86, chest_yaw=-8,
                  head_bank=72, head_yaw=-8, foot_L=(.120, -.200, .010, 56), foot_R=(-.200, .180, .070, 76),
                  hand_L=(.700, -.220, .130), hand_R=(.360, -.250, .460), knee_pole=(.15, -.30, .90))
    values.update(overrides)
    return values


# --- Paired finishes: tackler half, carrier half, one clock ----------------------------------------------------------

FINISH = {"Loss": 1, "Knee": 19, "Land": 32, "Settle": 54}


def finish(name, tackler, carrier, frames=54, phases=None):
    clip(f"Finish{name}Tackler", frames, phases or FINISH, tackler)
    clip(f"Finish{name}Carrier", frames, phases or FINISH, carrier)


clip("FinishSideRollCarrier", 54, FINISH, [
    # Hit from his right while running: the trunk folds over the shoulder, the hips shoot out to the left, the near leg
    # crosses and he goes down along his left side - hip, ribs, shoulder - still turning over the ball.
    (0, pose(pelvis=(.020, -.020, -.180), pelvis_pitch=8, pelvis_bank=4, chest_pitch=22, chest_bank=-8, chest_yaw=-6,
             head_bank=-10, foot_L=(.230, -.220, 0, -2), foot_R=(-.180, .200, .040, 24), hand_L=(.330, -.220, 1.060),
             hand_R=(-.150, -.200, 1.050))),
    (9, pose(pelvis=(.110, -.020, -.300), pelvis_pitch=10, pelvis_bank=20, chest_pitch=24, chest_bank=6, chest_yaw=-8,
             head_bank=-6, foot_L=(.200, -.140, 0, 4), foot_R=(.020, .120, .090, 20), hand_L=(.520, -.180, .860),
             hand_R=(-.090, -.210, .980), elbows=WIDE)),
    (18, pose(pelvis=(.230, -.010, -.530), pelvis_pitch=10, pelvis_bank=48, chest_pitch=24, chest_bank=38, chest_yaw=-10,
              head_bank=18, foot_L=(.110, -.060, .010, 26), foot_R=(.040, .060, .160, 30), hand_L=(.720, -.250, .400),
              hand_R=(.080, -.230, .800), elbows=WIDE, knee_pole=(.25, -.90, .30))),
    (31, _side_left(pelvis_bank=76, chest_bank=74, head_bank=50, foot_R=(-.120, .120, .180, 60),
                    hand_L=(.740, -.260, .120))),
    (54, _side_left()),
])

finish("DriveBack", [
    # Legs keep running until the carrier's hips go, then he rides him down chest to chest.
    (0, _wrap_drive(0)),
    (9, pose(pelvis=(-.004, -.270, -.300), pelvis_pitch=30, chest_pitch=52, chest_yaw=12, chest_bank=6, head_pitch=16,
             foot_L=(.225, .180, 0, 36), foot_R=(-.210, -.200, .040, 4), foot_yaw=(9, -8),
             hand_L=(.120, -.780, .980), hand_R=(-.115, -.800, .950), elbows=ROUND, palms=CLASP_PALMS)),
    (18, pose(pelvis=(-.004, -.420, -.440), pelvis_pitch=46, chest_pitch=68, chest_yaw=10, chest_bank=5, head_pitch=30,
              foot_L=(.215, .220, .060, 58), foot_R=(-.205, .110, 0, 50), foot_yaw=(8, -8),
              hand_L=(.130, -.930, .720), hand_R=(-.125, -.950, .690), elbows=ROUND, palms=CLASP_PALMS)),
    (31, pose(pelvis=(.000, -.500, -.660), pelvis_pitch=66, chest_pitch=80, chest_yaw=8, head_pitch=48, head_yaw=16,
              foot_L=(.200, .330, .040, 98), foot_R=(-.195, .280, .030, 90), foot_yaw=(7, -7),
              hand_L=(.260, -1.030, .360), hand_R=(-.250, -1.040, .340), elbows=PRONE_ELBOWS,
              knee_pole=(0, -.5, -.85))),
    (54, pose(pelvis=(.010, -.500, -.735), pelvis_pitch=72, chest_pitch=80, chest_yaw=6, chest_bank=5, head_pitch=52,
              head_yaw=30, foot_L=(.200, .360, .010, 112), foot_R=(-.200, .240, .010, 98), foot_yaw=(7, -7),
              hand_L=(.330, -1.000, .260), hand_R=(-.320, -.980, .260), elbows=PRONE_ELBOWS, palms=FLAT_PALMS,
              knee_pole=(0, -.4, -.9))),
], [
    # Bent backward over his own feet, heels skating, hip then shoulder blades, chin tucked.
    (0, pose(pelvis=(.004, .040, -.200), pelvis_pitch=2, chest_pitch=16, head_pitch=12,
             foot_L=(.215, -.200, 0, -4), foot_R=(-.210, .160, 0, 10),
             hand_L=(.180, -.300, 1.060), hand_R=(-.150, -.200, 1.050))),
    (9, pose(pelvis=(.010, .170, -.330), pelvis_pitch=-16, chest_pitch=-8, chest_yaw=-6, head_pitch=14,
             foot_L=(.220, -.250, .020, -14), foot_R=(-.210, .180, 0, 4),
             hand_L=(.470, -.120, 1.040), hand_R=(-.160, -.050, .990), elbows=WIDE)),
    (18, pose(pelvis=(.014, .330, -.600), pelvis_pitch=-36, chest_pitch=-32, chest_yaw=-5, head_pitch=0,
              foot_L=(.230, -.330, .110, -28), foot_R=(-.205, .000, 0, -2),
              hand_L=(.560, .200, .640), hand_R=(-.165, .180, .760), knee_pole=(0, -.80, .55), elbows=WIDE)),
    (31, pose(pelvis=(.014, .420, -.835), pelvis_pitch=-70, chest_pitch=-72, chest_yaw=-2, head_pitch=-38,
              foot_L=(.245, -.440, .240, -44), foot_R=(-.200, -.100, 0, -4),
              hand_L=(.560, .560, .200), hand_R=(-.170, .540, .430), knee_pole=SUPINE,
              elbows=((.80, .10, -.45), (-.80, .10, -.45)))),
    (42, _supine(pelvis_pitch=-88, head_pitch=-74, foot_L=(.240, -.500, .080, -36))),
    (54, _supine()),
])

finish("FallForward", [
    # Carried backward by a stronger surge: he hangs on, turns to one side and goes down first.
    (0, _wrap_drive(0)),
    (9, pose(pelvis=(.020, .060, -.340), pelvis_pitch=2, chest_pitch=20, chest_yaw=12, chest_bank=8, head_pitch=6,
             foot_L=(.240, -.220, 0, -8), foot_R=(-.210, .120, 0, 6), foot_yaw=(10, -8),
             hand_L=(.110, -.480, 1.020), hand_R=(-.100, -.490, .980), elbows=ROUND, palms=CLASP_PALMS)),
    (18, pose(pelvis=(.080, .200, -.600), pelvis_pitch=-24, pelvis_bank=16, chest_pitch=-6, chest_yaw=16, chest_bank=24,
              head_pitch=6, head_bank=14, foot_L=(.260, -.330, .040, -20), foot_R=(-.170, -.040, 0, 2),
              hand_L=(.160, -.230, .820), hand_R=(-.050, -.240, .800), elbows=ROUND, palms=CLASP_PALMS,
              knee_pole=(0, -.85, .50))),
    (31, pose(pelvis=(.150, .260, -.815), pelvis_pitch=-46, pelvis_bank=36, chest_pitch=-40, chest_yaw=20, chest_bank=42,
              head_pitch=-22, head_bank=26, foot_L=(.300, -.380, .080, -30), foot_R=(-.120, -.260, .050, -10),
              hand_L=(.300, .020, .520), hand_R=(.060, .000, .560), elbows=ROUND, knee_pole=(.10, -.50, .85))),
    (54, pose(pelvis=(.180, .260, -.822), pelvis_pitch=-54, pelvis_bank=42, chest_pitch=-52, chest_yaw=20, chest_bank=48,
              head_pitch=-38, head_bank=34, foot_L=(.290, -.400, .010, -20), foot_R=(-.130, -.280, 0, -8),
              hand_L=(.420, .100, .330), hand_R=(.080, .060, .460), elbows=ROUND, knee_pole=(.10, -.45, .88))),
], [
    # Knees go, the trunk keeps travelling: a last long lunge, free hand out, chest to turf.
    (0, _leg_drive(0)),
    (9, pose(pelvis=(.010, -.200, -.300), pelvis_pitch=32, chest_pitch=55, head_pitch=20,
             foot_L=(.195, .300, .040, 54), foot_R=(-.195, -.180, 0, 0), foot_yaw=(6, -6),
             hand_L=(.300, -.600, .900), hand_R=(-.140, -.480, .880))),
    (18, pose(pelvis=(.010, -.360, -.500), pelvis_pitch=52, chest_pitch=70, chest_yaw=-8, head_pitch=30,
              foot_L=(.185, .450, .170, 92), foot_R=(-.190, .100, 0, 50), foot_yaw=(5, -5),
              hand_L=(.380, -.960, .600), hand_R=(-.140, -.720, .660), elbows=((.62, -.40, -.45), (-.38, -.12, -.92)),
              knee_pole=(0, -.75, -.60))),
    (31, pose(pelvis=(.008, -.430, -.790), pelvis_pitch=74, chest_pitch=84, chest_yaw=-8, head_pitch=50, head_yaw=10,
              foot_L=(.175, .500, .180, 130), foot_R=(-.185, .400, .080, 108), foot_yaw=(4, -4),
              hand_L=(.400, -1.050, .180), hand_R=(-.150, -.860, .300), elbows=((.70, .05, .60), (-.60, .15, .20)),
              palms=((-.18, -.06, -.98), (.85, -.29, -.43)), knee_pole=(0, -.35, -.93))),
    (54, dict(ground_pose(), chest_yaw=-6, foot_R=(-.200, .420, .010, 130), hand_L=(.420, -1.000, .205),
              hand_R=(-.140, -.840, .240), knee_pole=((0, -.21, -.98), (-.45, -.30, -.84)))),
])

finish("RearDrag", [
    # From the clamp he slides down hip to thigh, chest on the back of the legs, still holding.
    (0, _drag_hold()),
    (9, pose(pelvis=(.010, -.090, -.620), pelvis_pitch=52, chest_pitch=62, chest_yaw=8, head_pitch=26, head_yaw=-18,
             foot_L=(.175, .520, .020, 84), foot_R=(-.165, .550, .025, 88), hand_L=(.100, -.760, .680),
             hand_R=(-.100, -.770, .650), elbows=ROUND, palms=CLASP_PALMS, knee_pole=(0, -.60, -.75))),
    (18, pose(pelvis=(.008, -.180, -.730), pelvis_pitch=64, chest_pitch=72, chest_yaw=8, head_pitch=38, head_yaw=-24,
              foot_L=(.172, .500, .020, 104), foot_R=(-.166, .530, .020, 108), hand_L=(.120, -.860, .500),
              hand_R=(-.115, -.870, .470), elbows=ROUND, palms=CLASP_PALMS, knee_pole=(0, -.45, -.85))),
    (31, pose(pelvis=(.006, -.300, -.820), pelvis_pitch=74, chest_pitch=80, chest_yaw=6, head_pitch=52, head_yaw=-32,
              foot_L=(.166, .530, .020, 142), foot_R=(-.168, .550, .015, 148), hand_L=(.180, -.980, .300),
              hand_R=(-.170, -.990, .290), elbows=PRONE_ELBOWS, knee_pole=(0, -.30, -.95))),
    (54, dict(ground_pose(), head_yaw=-34, hand_L=(.240, -1.030, .225), hand_R=(-.230, -1.020, .230))),
], [
    # Hauled back off his stride: chest opens, knees fold under him, then he topples onto the front of one hip.
    (0, pose(pelvis=(.010, -.010, -.150), pelvis_pitch=6, chest_pitch=14, head_pitch=6,
             foot_L=(.200, -.260, 0, -6), foot_R=(-.195, .240, 0, 34),
             hand_L=(.300, -.200, 1.140), hand_R=(-.150, -.200, 1.090))),
    (9, pose(pelvis=(.012, .050, -.300), pelvis_pitch=-6, chest_pitch=0, chest_yaw=-8, head_pitch=10,
             foot_L=(.205, -.210, 0, -4), foot_R=(-.190, .260, .030, 46),
             hand_L=(.480, -.140, 1.060), hand_R=(-.155, -.130, 1.030), elbows=WIDE)),
    (18, pose(pelvis=(.026, .000, -.540), pelvis_pitch=12, pelvis_bank=6, chest_pitch=18, chest_yaw=-8, chest_bank=10,
              head_pitch=14, foot_L=(.200, .200, .020, 58), foot_R=(-.180, .400, .020, 78),
              hand_L=(.480, -.300, .660), hand_R=(-.140, -.200, .840), elbows=WIDE, knee_pole=(0, -.9, -.2))),
    (31, pose(pelvis=(.080, -.150, -.790), pelvis_pitch=52, pelvis_bank=22, chest_pitch=62, chest_yaw=-6, chest_bank=26,
              head_pitch=40, head_bank=16, foot_L=(.190, .420, .020, 116), foot_R=(-.160, .480, .040, 118),
              hand_L=(.520, -.640, .180), hand_R=(-.060, -.540, .380), elbows=((.75, .05, .45), (-.50, .20, -.70)),
              palms=((-.18, -.06, -.98), (.85, -.29, -.43)), knee_pole=(0, -.45, -.85))),
    (54, pose(pelvis=(.110, -.200, -.815), pelvis_pitch=66, pelvis_bank=26, chest_pitch=74, chest_yaw=-6, chest_bank=30,
              head_pitch=54, head_bank=22, head_yaw=12, foot_L=(.180, .440, .010, 140), foot_R=(-.170, .420, .010, 122),
              hand_L=(.540, -.700, .200), hand_R=(-.040, -.620, .300), elbows=PRONE_ELBOWS,
              palms=((-.18, -.06, -.98), (.85, -.29, -.43)), knee_pole=(0, -.35, -.92))),
])

finish("LowCollapse", [
    # Arms already round the legs: he keeps his shoulder driving and lies down across them.
    (0, pose(pelvis=(.000, -.280, -.580), pelvis_pitch=50, chest_pitch=72, chest_yaw=10, chest_bank=6, head_pitch=28,
             foot_L=(.220, .100, 0, 44), foot_R=(-.180, .480, .020, 78), hand_L=(.120, -.800, .560),
             hand_R=(-.115, -.820, .530), elbows=ROUND, palms=CLASP_PALMS, knee_pole=((0, -.8, -.2), (0, -.6, -.7)))),
    (12, pose(pelvis=(.000, -.360, -.700), pelvis_pitch=62, chest_pitch=80, chest_yaw=8, chest_bank=8, head_pitch=42,
              foot_L=(.205, .300, .020, 74), foot_R=(-.176, .500, .015, 98), hand_L=(.120, -.890, .420),
              hand_R=(-.115, -.910, .390), elbows=ROUND, palms=CLASP_PALMS, knee_pole=(0, -.55, -.80))),
    (28, pose(pelvis=(.000, -.390, -.810), pelvis_pitch=74, chest_pitch=84, chest_yaw=6, chest_bank=10, head_pitch=56,
              head_yaw=22, foot_L=(.182, .460, .020, 118), foot_R=(-.172, .530, .012, 138),
              hand_L=(.140, -.980, .270), hand_R=(-.130, -.990, .260), elbows=PRONE_ELBOWS, knee_pole=(0, -.35, -.92))),
    (54, dict(ground_pose(), chest_bank=6, hand_L=(.180, -1.010, .225), hand_R=(-.170, -1.000, .230))),
], [
    # Feet stop dead, everything above the knees keeps going: he pivots over his thighs and reaches for the turf.
    (0, pose(pelvis=(.010, -.060, -.150), pelvis_pitch=16, chest_pitch=32, head_pitch=8,
             foot_L=(.150, -.040, 0, 6), foot_R=(-.150, .160, .010, 26),
             hand_L=(.300, -.380, 1.080), hand_R=(-.145, -.270, 1.060))),
    (8, pose(pelvis=(.010, -.260, -.210), pelvis_pitch=40, chest_pitch=60, head_pitch=22,
             foot_L=(.135, .240, .020, 42), foot_R=(-.135, .290, .025, 48),
             hand_L=(.360, -.760, .820), hand_R=(-.145, -.560, .860), elbows=WIDE, knee_pole=(0, -1, -.1))),
    (17, pose(pelvis=(.010, -.430, -.480), pelvis_pitch=66, chest_pitch=80, chest_yaw=-6, head_pitch=40,
              foot_L=(.125, .400, .100, 92), foot_R=(-.130, .440, .110, 96),
              hand_L=(.380, -1.060, .420), hand_R=(-.145, -.790, .540), elbows=((.66, -.35, -.20), (-.45, .10, -.70)),
              knee_pole=(0, -.65, -.72))),
    (28, pose(pelvis=(.010, -.440, -.800), pelvis_pitch=78, chest_pitch=87, chest_yaw=-6, head_pitch=56, head_yaw=10,
              foot_L=(.130, .500, .160, 138), foot_R=(-.135, .520, .140, 140),
              hand_L=(.400, -1.070, .180), hand_R=(-.150, -.880, .280), elbows=((.70, .10, .60), (-.60, .15, .20)),
              palms=((-.18, -.06, -.98), (.85, -.29, -.43)), knee_pole=(0, -.25, -.96))),
    (54, dict(ground_pose(), chest_yaw=-6, hand_L=(.410, -1.010, .205), hand_R=(-.140, -.850, .235))),
], phases={"Loss": 1, "Hand": 18, "Land": 29, "Settle": 54})

finish("TwistDown", [
    # Plants the outside foot, swings his hips behind the carrier's and lets his own weight unwind them both.
    (0, _wrap_drive(0)),
    (9, pose(pelvis=(-.040, -.100, -.400), pelvis_pitch=22, pelvis_yaw=-10, chest_pitch=42, chest_yaw=-6, chest_bank=-6,
             head_pitch=10, foot_L=(.330, -.240, 0, -4), foot_R=(-.200, .120, 0, 24), foot_yaw=(16, -10),
             hand_L=(.105, -.600, .980), hand_R=(-.110, -.610, .940), elbows=ROUND, palms=CLASP_PALMS)),
    (18, pose(pelvis=(-.120, -.110, -.600), pelvis_pitch=24, pelvis_bank=-24, pelvis_yaw=-16, chest_pitch=42,
              chest_yaw=-16, chest_bank=-24, head_pitch=14, head_bank=-12, foot_L=(.330, -.240, 0, 10),
              foot_R=(-.200, .150, .030, 42), foot_yaw=(16, -8), hand_L=(.020, -.560, .780), hand_R=(-.170, -.560, .720),
              elbows=ROUND, palms=CLASP_PALMS)),
    (31, pose(pelvis=(-.230, -.110, -.760), pelvis_pitch=26, pelvis_bank=-56, pelvis_yaw=-14, chest_pitch=38,
              chest_yaw=-14, chest_bank=-60, head_pitch=22, head_bank=-42, foot_L=(.120, -.220, .070, 46),
              foot_R=(-.180, .200, .015, 66), hand_L=(-.220, -.520, .520), hand_R=(-.420, -.480, .340), elbows=ROUND,
              knee_pole=(-.30, -.60, .40))),
    (54, pose(pelvis=(-.270, -.100, -.735), pelvis_pitch=22, pelvis_bank=-74, pelvis_yaw=0, chest_pitch=32, chest_yaw=-6,
              chest_bank=-78, head_pitch=22, head_bank=-62, foot_L=(.060, -.180, .060, 60), foot_R=(-.170, .180, .010, 72),
              hand_L=(-.330, -.480, .400), hand_R=(-.560, -.420, .200), knee_pole=(-.15, -.40, .80))),
], [
    # Spun off his base: shoulders lead, hips follow, back of the left shoulder takes the ground.
    (0, pose(pelvis=(.010, .000, -.190), pelvis_pitch=8, chest_pitch=24, chest_yaw=8, head_pitch=6,
             foot_L=(.210, -.160, 0, 0), foot_R=(-.205, .180, 0, 20), hand_L=(.240, -.280, 1.090),
             hand_R=(-.150, -.200, 1.050))),
    (9, pose(pelvis=(.040, .020, -.320), pelvis_yaw=22, pelvis_bank=8, chest_pitch=16, chest_yaw=40, chest_bank=12,
             head_pitch=6, head_yaw=20, foot_L=(.240, -.160, 0, 4), foot_R=(-.150, .060, .070, 20), foot_yaw=(18, 4),
             hand_L=(.480, .060, 1.020), hand_R=(-.040, -.260, 1.010), elbows=WIDE)),
    (18, pose(pelvis=(.140, .040, -.570), pelvis_yaw=42, pelvis_bank=32, chest_pitch=6, chest_yaw=62, chest_bank=40,
              head_yaw=36, head_bank=22, foot_L=(.260, -.170, 0, 20), foot_R=(-.060, -.120, .110, 24), foot_yaw=(24, 10),
              hand_L=(.660, .240, .520), hand_R=(.140, -.220, .820), elbows=WIDE, knee_pole=(.30, -.80, .30))),
    (31, pose(pelvis=(.250, .060, -.790), pelvis_yaw=50, pelvis_bank=70, chest_pitch=-6, chest_yaw=60, chest_bank=78,
              head_yaw=40, head_bank=56, foot_L=(.150, -.260, .030, 40), foot_R=(-.080, -.200, .180, 30),
              hand_L=(.820, .240, .150), hand_R=(.380, -.200, .520), knee_pole=(.10, -.55, .80))),
    (54, pose(pelvis=(.270, .070, -.810), pelvis_yaw=54, pelvis_bank=80, chest_pitch=-10, chest_yaw=58, chest_bank=86,
              head_yaw=40, head_bank=70, foot_L=(.110, -.300, .010, 44), foot_R=(-.120, -.240, .040, 34),
              hand_L=(.840, .230, .140), hand_R=(.400, -.190, .480), knee_pole=(.10, -.50, .85))),
])

finish("Stonewall", [
    # Neither gives. Both sink to their knees where they met, then tip over together.
    (0, _wrap_drive(0)),
    (12, pose(pelvis=(.004, -.150, -.390), pelvis_pitch=26, chest_pitch=46, chest_yaw=8, chest_bank=6, head_pitch=10,
              foot_L=(.240, -.200, 0, 2), foot_R=(-.215, .280, 0, 44), foot_yaw=(10, -8),
              hand_L=(.105, -.650, .960), hand_R=(-.105, -.670, .920), elbows=ROUND, palms=CLASP_PALMS)),
    (24, pose(pelvis=(.000, -.200, -.580), pelvis_pitch=36, chest_pitch=56, chest_yaw=6, chest_bank=4, head_pitch=20,
              foot_L=(.220, .220, .020, 60), foot_R=(-.200, .380, .020, 72), foot_yaw=(8, -7),
              hand_L=(.110, -.720, .780), hand_R=(-.110, -.740, .740), elbows=ROUND, palms=CLASP_PALMS,
              knee_pole=(0, -.8, -.4))),
    (38, pose(pelvis=(-.040, -.280, -.740), pelvis_pitch=58, pelvis_bank=-10, chest_pitch=70, chest_yaw=4, chest_bank=-14,
              head_pitch=38, head_bank=-8, foot_L=(.190, .320, .030, 92), foot_R=(-.200, .420, .015, 100),
              hand_L=(.120, -.840, .460), hand_R=(-.180, -.840, .380), elbows=ROUND, knee_pole=(0, -.5, -.85))),
    (60, pose(pelvis=(-.070, -.310, -.800), pelvis_pitch=70, pelvis_bank=-14, chest_pitch=78, chest_yaw=2, chest_bank=-18,
              head_pitch=54, head_bank=-10, head_yaw=20, foot_L=(.180, .400, .010, 122), foot_R=(-.200, .430, .010, 128),
              hand_L=(.200, -.930, .280), hand_R=(-.300, -.900, .220), elbows=PRONE_ELBOWS, palms=FLAT_PALMS,
              knee_pole=(0, -.35, -.92))),
], [
    (0, _leg_drive(0)),
    (12, pose(pelvis=(.010, -.040, -.340), pelvis_pitch=16, chest_pitch=36, chest_yaw=-6, head_pitch=10,
              foot_L=(.220, -.180, 0, 0), foot_R=(-.205, .260, 0, 44),
              hand_L=(.090, -.340, 1.000), hand_R=(-.140, -.240, .960))),
    (24, pose(pelvis=(.030, .010, -.570), pelvis_pitch=14, pelvis_bank=8, chest_pitch=32, chest_yaw=-8, chest_bank=12,
              head_pitch=12, foot_L=(.205, .260, .020, 66), foot_R=(-.190, .340, .020, 72),
              hand_L=(.300, -.330, .720), hand_R=(-.120, -.230, .800), knee_pole=(0, -.95, -.1))),
    (38, _side_left(pelvis=(.190, -.010, -.720), pelvis_bank=54, chest_pitch=26, chest_bank=60, head_bank=42,
                    foot_L=(.130, .200, .010, 78), foot_R=(-.120, .280, .080, 84), hand_L=(.640, -.300, .160),
                    hand_R=(.180, -.260, .600), knee_pole=(.20, -.75, .20))),
    (60, _side_left(foot_L=(.100, .060, .010, 70), foot_R=(-.180, .240, .060, 80), knee_pole=(.15, -.50, .60))),
], frames=60, phases={"Loss": 1, "Knee": 25, "Land": 39, "Settle": 60})

finish("DefenderUnder", [
    # The weight wins: he goes over backward with the runner on his chest and never lets go.
    (0, _wrap_drive(0)),
    (9, pose(pelvis=(.006, .110, -.330), pelvis_pitch=-8, chest_pitch=10, chest_yaw=6, chest_bank=5, head_pitch=14,
             foot_L=(.235, -.250, .010, -10), foot_R=(-.215, .150, 0, 4), foot_yaw=(10, -9),
             hand_L=(.110, -.430, 1.060), hand_R=(-.105, -.440, 1.030), elbows=ROUND, palms=CLASP_PALMS)),
    (18, pose(pelvis=(.010, .290, -.620), pelvis_pitch=-36, chest_pitch=-22, chest_yaw=4, head_pitch=8,
              foot_L=(.245, -.320, .060, -22), foot_R=(-.220, -.080, 0, -2), foot_yaw=(12, -10),
              hand_L=(.110, -.130, .900), hand_R=(-.105, -.140, .880), elbows=ROUND, palms=CLASP_PALMS,
              knee_pole=(0, -.80, .55))),
    (31, pose(pelvis=(.010, .380, -.845), pelvis_pitch=-72, chest_pitch=-66, head_pitch=-34,
              foot_L=(.280, -.380, .120, -30), foot_R=(-.260, -.240, .040, -12), foot_yaw=(16, -14),
              hand_L=(.120, .260, .620), hand_R=(-.115, .250, .600), elbows=((.80, .10, -.30), (-.80, .10, -.30)),
              knee_pole=((.35, -.45, .82), (-.35, -.45, .82)))),
    (54, _supine(pelvis=(.010, .390, -.852), foot_L=(.300, -.380, 0, -14), foot_R=(-.270, -.220, 0, -6),
                 hand_L=(.300, .420, .360), hand_R=(-.290, .420, .340),
                 knee_pole=((.35, -.45, .82), (-.35, -.45, .82)))),
], [
    (0, _leg_drive(0)),
    (9, pose(pelvis=(.010, -.190, -.260), pelvis_pitch=30, chest_pitch=52, chest_yaw=-6, head_pitch=18,
             foot_L=(.205, .260, .030, 48), foot_R=(-.200, -.160, 0, 0), hand_L=(.240, -.520, .940),
             hand_R=(-.140, -.440, .900))),
    (18, pose(pelvis=(.008, -.330, -.430), pelvis_pitch=48, chest_pitch=66, chest_yaw=-6, head_pitch=28,
              foot_L=(.205, .380, .120, 82), foot_R=(-.200, .080, 0, 44), hand_L=(.400, -.830, .620),
              hand_R=(-.140, -.660, .700), elbows=WIDE, knee_pole=(0, -.80, -.45))),
    (31, pose(pelvis=(.006, -.380, -.640), pelvis_pitch=62, chest_pitch=74, chest_yaw=-6, head_pitch=38, head_yaw=10,
              foot_L=(.230, .360, .080, 96), foot_R=(-.225, .240, .020, 84), hand_L=(.460, -.920, .200),
              hand_R=(-.140, -.760, .480), elbows=((.75, .05, .40), (-.50, .10, -.60)), knee_pole=(0, -.55, -.80))),
    (54, pose(pelvis=(.040, -.380, -.700), pelvis_pitch=66, pelvis_bank=8, chest_pitch=76, chest_yaw=-6, chest_bank=10,
              head_pitch=48, head_yaw=20, foot_L=(.240, .380, .010, 108), foot_R=(-.225, .260, .010, 96),
              hand_L=(.480, -.880, .180), hand_R=(-.120, -.760, .420), elbows=((.75, .10, .50), (-.50, .10, -.60)),
              palms=((-.18, -.06, -.98), (.85, -.29, -.43)), knee_pole=(0, -.45, -.88))),
])

# Three men: one high in front, one low round the legs, the runner folding between them.  All three share a clock.
GANG = {"Loss": 1, "Knee": 19, "Land": 33, "Settle": 57}
clip("FinishGangTackler", 57, GANG, [
    (0, _wrap_drive(0)),
    (10, pose(pelvis=(-.004, -.240, -.260), pelvis_pitch=24, chest_pitch=46, chest_yaw=12, chest_bank=6, head_pitch=10,
              foot_L=(.230, .160, 0, 32), foot_R=(-.215, -.180, .040, 4), foot_yaw=(9, -8),
              hand_L=(.120, -.740, 1.060), hand_R=(-.115, -.760, 1.030), elbows=ROUND, palms=CLASP_PALMS)),
    (18, pose(pelvis=(-.004, -.380, -.370), pelvis_pitch=38, chest_pitch=60, chest_yaw=10, chest_bank=6, head_pitch=22,
              foot_L=(.220, .240, .050, 56), foot_R=(-.210, .080, 0, 44), foot_yaw=(8, -8),
              hand_L=(.130, -.880, .830), hand_R=(-.125, -.900, .800), elbows=ROUND, palms=CLASP_PALMS)),
    (32, pose(pelvis=(.000, -.480, -.580), pelvis_pitch=58, chest_pitch=74, chest_yaw=8, head_pitch=40, head_yaw=14,
              foot_L=(.205, .330, .040, 90), foot_R=(-.200, .260, .020, 82), hand_L=(.280, -1.000, .440),
              hand_R=(-.270, -1.010, .420), elbows=PRONE_ELBOWS, knee_pole=(0, -.55, -.80))),
    (57, pose(pelvis=(.010, -.490, -.680), pelvis_pitch=68, chest_pitch=78, chest_yaw=6, head_pitch=50, head_yaw=28,
              foot_L=(.200, .360, .010, 108), foot_R=(-.200, .250, .010, 96), hand_L=(.340, -.980, .280),
              hand_R=(-.330, -.970, .280), elbows=PRONE_ELBOWS, palms=FLAT_PALMS, knee_pole=(0, -.42, -.90))),
])
clip("FinishGangAssist", 57, GANG, [
    (0, pose(pelvis=(.000, -.260, -.560), pelvis_pitch=48, chest_pitch=70, chest_yaw=10, head_pitch=26, head_yaw=-14,
             foot_L=(.225, .060, 0, 38), foot_R=(-.180, .470, .020, 76), hand_L=(.120, -.790, .570),
             hand_R=(-.115, -.810, .540), elbows=ROUND, palms=CLASP_PALMS, knee_pole=((0, -.8, -.1), (0, -.6, -.7)))),
    (18, pose(pelvis=(.000, -.320, -.700), pelvis_pitch=62, chest_pitch=78, chest_yaw=8, chest_bank=-10, head_pitch=40,
              head_yaw=-20, foot_L=(.200, .320, .020, 78), foot_R=(-.176, .500, .015, 98),
              hand_L=(.110, -.850, .420), hand_R=(-.120, -.860, .380), elbows=ROUND, palms=CLASP_PALMS,
              knee_pole=(0, -.55, -.80))),
    (32, pose(pelvis=(-.020, -.360, -.800), pelvis_pitch=72, pelvis_bank=-10, chest_pitch=82, chest_yaw=6,
              chest_bank=-20, head_pitch=54, head_yaw=-26, foot_L=(.182, .440, .020, 116), foot_R=(-.175, .500, .012, 126),
              hand_L=(.110, -.930, .290), hand_R=(-.180, -.920, .250), elbows=PRONE_ELBOWS, knee_pole=(0, -.38, -.90))),
    (57, dict(ground_pose(), chest_bank=-8, head_yaw=-30, hand_L=(.150, -1.000, .230), hand_R=(-.200, -.980, .225))),
])
clip("FinishGangCarrier", 57, GANG, [
    (0, pose(pelvis=(.006, .010, -.210), pelvis_pitch=8, chest_pitch=26, head_pitch=12,
             foot_L=(.160, -.120, 0, 0), foot_R=(-.160, .100, 0, 14), hand_L=(.090, -.310, 1.070),
             hand_R=(-.140, -.220, 1.040))),
    (10, pose(pelvis=(.014, .110, -.360), pelvis_pitch=-4, chest_pitch=16, chest_yaw=-6, head_pitch=16,
              foot_L=(.150, -.160, 0, -4), foot_R=(-.150, .040, 0, 10), hand_L=(.280, -.220, .980),
              hand_R=(-.145, -.130, .940))),
    (18, pose(pelvis=(.030, .240, -.600), pelvis_pitch=-24, pelvis_bank=8, chest_pitch=-2, chest_yaw=-6, chest_bank=10,
              head_pitch=14, foot_L=(.150, -.220, .020, -8), foot_R=(-.140, -.080, 0, 4), hand_L=(.480, .080, .640),
              hand_R=(-.140, .020, .740), elbows=WIDE, knee_pole=(0, -.80, .55))),
    (32, pose(pelvis=(.060, .330, -.830), pelvis_pitch=-52, pelvis_bank=22, chest_pitch=-42, chest_yaw=-4, chest_bank=24,
              head_pitch=-14, head_bank=14, foot_L=(.170, -.360, .080, -24), foot_R=(-.120, -.280, .120, -18),
              hand_L=(.560, .420, .190), hand_R=(-.080, .300, .500), knee_pole=(.10, -.50, .86))),
    (57, _supine(pelvis=(.070, .350, -.848), pelvis_bank=24, pelvis_pitch=-70, chest_pitch=-70, chest_bank=26,
                 head_pitch=-48, head_bank=18, foot_L=(.190, -.420, 0, -16), foot_R=(-.120, -.320, .010, -10),
                 hand_L=(.560, .480, .160), hand_R=(-.060, .420, .430))),
])

# --- Misses -------------------------------------------------------------------------------------------------------

clip("MissInside", 48, {"Reach": 11, "Overreach": 19, "Recover": 38}, [
    # He cuts under the tackler's right arm: lunge, empty swipe, hand down to save it, turn and chase.
    (0, pose(pelvis=(.010, -.010, -.210), pelvis_pitch=10, chest_pitch=28, foot_L=(.240, -.140, 0, 0),
             foot_R=(-.230, .160, 0, 14), foot_yaw=(10, -8), hand_L=(.320, -.330, 1.080), hand_R=(-.330, -.320, 1.060),
             elbows=WIDE)),
    (10, pose(pelvis=(-.090, -.080, -.330), pelvis_pitch=20, pelvis_bank=-8, chest_pitch=42, chest_yaw=-20, chest_bank=-14,
              head_yaw=-22, foot_L=(.250, .060, 0, 22), foot_R=(-.360, -.200, .020, 0), foot_yaw=(6, -18),
              hand_L=(.080, -.640, .980), hand_R=(-.560, -.640, .960), elbows=WIDE)),
    (18, pose(pelvis=(-.170, -.100, -.400), pelvis_pitch=26, pelvis_bank=-14, chest_pitch=50, chest_yaw=-40, chest_bank=-24,
              head_yaw=-40, foot_L=(.200, .240, .030, 46), foot_R=(-.390, -.190, 0, 0), foot_yaw=(0, -24),
              hand_L=(-.140, -.560, .820), hand_R=(-.740, -.330, .700), elbows=WIDE)),
    (28, pose(pelvis=(-.170, -.080, -.340), pelvis_pitch=20, pelvis_yaw=-20, chest_pitch=40, chest_yaw=-50, chest_bank=-12,
              head_yaw=-50, foot_L=(.040, -.140, .100, 16), foot_R=(-.370, -.120, 0, 10), foot_yaw=(-14, -28),
              hand_L=(-.060, -.380, 1.000), hand_R=(-.640, .000, .900), elbows=WIDE)),
    (38, pose(pelvis=(-.100, -.040, -.230), pelvis_yaw=-20, chest_pitch=26, chest_yaw=-34, head_yaw=-36,
              foot_L=(.090, -.240, 0, 0), foot_R=(-.300, .060, .060, 20), foot_yaw=(-10, -20),
              hand_L=(.140, -.280, 1.120), hand_R=(-.420, -.060, 1.080))),
    (48, pose(pelvis=(-.030, -.010, -.150), chest_pitch=18, chest_yaw=-10, head_yaw=-14,
              foot_L=(.180, -.080, 0, 0), foot_R=(-.210, .080, 0, 4), hand_L=(.160, -.260, 1.170),
              hand_R=(-.230, -.170, 1.150))),
], left_name="MissOutside")

clip("MissOverrun", 45, {"Brake": 10, "Turn": 24, "Recover": 40}, [
    # Too fast: hips drop behind the feet, cleats chop, the head finds the runner going past the other way.
    (0, pose(pelvis=(.010, -.020, -.170), pelvis_pitch=8, chest_pitch=22, foot_L=(.200, -.240, 0, -4),
             foot_R=(-.200, .240, .040, 34), hand_L=(.320, -.330, 1.110), hand_R=(-.330, -.300, 1.090), elbows=WIDE)),
    (9, pose(pelvis=(.010, .130, -.330), pelvis_pitch=-6, chest_pitch=14, chest_yaw=-14, head_yaw=-26,
             foot_L=(.240, -.300, 0, -12), foot_R=(-.230, -.080, .060, 0), foot_yaw=(8, -12),
             hand_L=(.480, -.260, 1.060), hand_R=(-.500, -.120, 1.080), elbows=WIDE)),
    (18, pose(pelvis=(-.010, .120, -.370), pelvis_pitch=0, pelvis_yaw=-14, chest_pitch=22, chest_yaw=-36, head_yaw=-52,
              foot_L=(.240, -.160, 0, -4), foot_R=(-.270, -.260, 0, -10), foot_yaw=(0, -26),
              hand_L=(.380, -.420, 1.000), hand_R=(-.560, .080, 1.020), elbows=WIDE)),
    (30, pose(pelvis=(-.040, .050, -.270), pelvis_pitch=8, pelvis_yaw=-28, chest_pitch=28, chest_yaw=-50, head_yaw=-60,
              foot_L=(.150, -.180, .080, 8), foot_R=(-.260, -.060, 0, 4), foot_yaw=(-20, -34),
              hand_L=(.140, -.420, 1.080), hand_R=(-.440, .120, 1.080))),
    (45, pose(pelvis=(-.010, .000, -.160), chest_pitch=18, chest_yaw=-14, head_yaw=-20, foot_L=(.170, -.100, 0, 0),
              foot_R=(-.210, .080, 0, 4), hand_L=(.160, -.280, 1.160), hand_R=(-.250, -.120, 1.150))),
])

clip("MissDive", 84, {"Launch": 14, "Close": 27, "Land": 34, "Push": 48, "Stand": 84}, [
    # Same take-off as the dive, but the arms close on air: forearms and hip take it, he skids, and he is up at once.
    (0, pose(pelvis=(.012, .000, -.160), chest_pitch=20, foot_L=(.190, -.090, 0, 0), foot_R=(-.190, .230, .050, 34),
             hand_L=(.270, -.250, 1.130), hand_R=(-.280, -.190, 1.100))),
    (7, pose(pelvis=(.014, -.050, -.330), pelvis_pitch=20, chest_pitch=36, foot_L=(.190, -.120, 0, 2),
             foot_R=(-.185, .240, .140, 52), foot_yaw=(7, -7), hand_L=(.300, -.300, .980), hand_R=(-.310, -.250, .960),
             elbows=WIDE)),
    (15, pose(pelvis=(.006, -.220, -.250), pelvis_pitch=38, chest_pitch=48, head_pitch=12, foot_L=(.180, .300, .010, 56),
              foot_R=(-.180, .000, .260, 34), hand_L=(.360, -.700, 1.040), hand_R=(-.360, -.720, 1.020), elbows=WIDE,
              knee_pole=((0, -.9, -.35), (0, -1, 0)))),
    (24, pose(pelvis=(-.010, -.310, -.420), pelvis_pitch=58, chest_pitch=68, chest_bank=-6, chest_yaw=-8, head_pitch=28,
              foot_L=(.165, .470, .240, 108), foot_R=(-.172, .340, .270, 98), hand_L=(.140, -1.050, .660),
              hand_R=(-.120, -1.060, .640), elbows=ROUND, knee_pole=(0, -.70, -.68))),
    (33, pose(pelvis=(-.040, -.350, -.740), pelvis_pitch=70, pelvis_bank=-14, chest_pitch=76, chest_bank=-18, chest_yaw=-8,
              head_pitch=40, foot_L=(.165, .480, .190, 140), foot_R=(-.170, .470, .080, 134), hand_L=(.220, -1.000, .190),
              hand_R=(-.320, -.930, .150), elbows=PRONE_ELBOWS, palms=FLAT_PALMS, knee_pole=(0, -.35, -.93))),
    (44, pose(pelvis=(-.030, -.350, -.780), pelvis_pitch=72, pelvis_bank=-10, chest_pitch=70, chest_bank=-10, head_pitch=34,
              head_yaw=-16, foot_L=(.170, .500, .030, 140), foot_R=(-.176, .490, .010, 134), hand_L=(.290, -.950, .160),
              hand_R=(-.330, -.900, .150), elbows=PRONE_ELBOWS, palms=FLAT_PALMS, knee_pole=(0, -.32, -.95))),
    (55, pose(pelvis=(-.010, -.310, -.540), pelvis_pitch=54, chest_pitch=52, head_pitch=22, head_yaw=-14,
              foot_L=(.186, .400, 0, 86), foot_R=(-.198, -.180, .070, -10), hand_L=(.300, -.780, .230),
              hand_R=(-.280, -.700, .250), elbows=((.73, .17, .65), (-.70, .17, .55)), palms=FLAT_PALMS,
              knee_pole=(0, -.79, .62))),
    (68, pose(pelvis=(.000, -.140, -.330), pelvis_pitch=20, chest_pitch=30, head_yaw=-12, foot_L=(.198, .160, .040, 34),
              foot_R=(-.205, -.200, 0, 0), foot_yaw=(8, -9), hand_L=(.240, -.420, .860), hand_R=(-.260, -.340, .880))),
    (84, pose(pelvis=(.010, -.010, -.150), chest_pitch=18, foot_L=(.200, -.080, 0, 0), foot_R=(-.200, .080, 0, 0),
              hand_L=(.160, -.260, 1.170), hand_R=(-.170, -.200, 1.160))),
], left=False)

clip("MissArmSlip", 42, {"Grab": 6, "Slip": 15, "Recover": 34}, [
    # Only a hand on him: the arm is dragged round behind until the fingers let go, and it turns the tackler with it.
    (0, pose(pelvis=(-.004, -.060, -.260), pelvis_pitch=16, chest_pitch=36, chest_yaw=4, foot_L=(.225, -.180, 0, 0),
             foot_R=(-.215, .180, 0, 24), foot_yaw=(9, -8), hand_L=(.300, -.440, 1.060), hand_R=(-.330, -.700, 1.050),
             elbows=WIDE)),
    (7, pose(pelvis=(-.050, -.070, -.310), pelvis_pitch=16, chest_pitch=36, chest_yaw=-26, chest_bank=-8, head_yaw=-24,
             foot_L=(.220, .020, .080, 14), foot_R=(-.250, .060, 0, 12), foot_yaw=(4, -14),
             hand_L=(.260, -.440, 1.080), hand_R=(-.660, -.400, 1.060), elbows=WIDE)),
    (15, pose(pelvis=(-.080, -.020, -.330), pelvis_pitch=12, pelvis_yaw=-24, chest_pitch=30, chest_yaw=-62, chest_bank=-10,
              head_yaw=-58, foot_L=(.160, -.200, 0, 0), foot_R=(-.270, .020, 0, 8), foot_yaw=(-12, -26),
              hand_L=(.060, -.440, 1.080), hand_R=(-.700, .180, 1.080), elbows=WIDE)),
    (26, pose(pelvis=(-.060, .000, -.270), pelvis_pitch=10, pelvis_yaw=-26, chest_pitch=30, chest_yaw=-46, head_yaw=-52,
              foot_L=(.130, -.160, .060, 8), foot_R=(-.260, -.080, 0, 4), foot_yaw=(-16, -28),
              hand_L=(.060, -.380, 1.090), hand_R=(-.500, .060, 1.000))),
    (42, pose(pelvis=(-.010, .000, -.160), chest_pitch=18, chest_yaw=-12, head_yaw=-18, foot_L=(.170, -.100, 0, 0),
              foot_R=(-.210, .080, 0, 4), hand_L=(.150, -.280, 1.160), hand_R=(-.250, -.120, 1.150))),
])

clip("MissBrokenWrap", 51, {"Burst": 7, "Stagger": 18, "HandDown": 26, "Recover": 44}, [
    # The clasp is torn open and he is thrown back on his heels, catches himself, and gathers to give chase.
    (0, _wrap_drive(0)),
    (7, pose(pelvis=(.000, .040, -.250), pelvis_pitch=0, chest_pitch=14, chest_yaw=10, head_pitch=4,
             foot_L=(.235, -.260, .020, -10), foot_R=(-.225, .180, 0, 8), foot_yaw=(9, -9),
             hand_L=(.560, -.440, 1.160), hand_R=(-.540, -.480, 1.080), elbows=WIDE)),
    (17, pose(pelvis=(.040, .200, -.370), pelvis_pitch=-10, pelvis_bank=10, chest_pitch=10, chest_yaw=16, chest_bank=16,
              head_pitch=8, foot_L=(.290, -.060, .050, -8), foot_R=(-.190, .340, 0, 24), foot_yaw=(12, -12),
              hand_L=(.700, .060, .900), hand_R=(-.560, -.260, 1.220), elbows=WIDE)),
    (26, pose(pelvis=(.080, .180, -.460), pelvis_pitch=8, pelvis_bank=14, chest_pitch=34, chest_yaw=10, chest_bank=24,
              foot_L=(.330, .200, 0, 0), foot_R=(-.180, .260, 0, 24), foot_yaw=(16, -8),
              hand_L=(.640, -.080, .300), hand_R=(-.340, -.420, 1.000), elbows=WIDE)),
    (38, pose(pelvis=(.020, .060, -.300), pelvis_pitch=14, chest_pitch=34, chest_yaw=-6, chest_bank=6,
              foot_L=(.250, .160, 0, 22), foot_R=(-.200, -.140, .050, 0), hand_L=(.400, -.160, .860),
              hand_R=(-.260, -.340, 1.060))),
    (51, pose(pelvis=(.010, .000, -.170), chest_pitch=20, foot_L=(.200, -.100, 0, 0), foot_R=(-.200, .090, 0, 4),
              hand_L=(.190, -.260, 1.150), hand_R=(-.190, -.200, 1.150))),
])

# --- Carrier: stumbles and escapes ----------------------------------------------------------------------------------


def _run(**overrides):
    values = pose(pelvis=(.010, -.030, -.140), pelvis_pitch=6, chest_pitch=22, head_pitch=2,
                  foot_L=(.190, -.260, 0, -4), foot_R=(-.185, .260, .060, 38), hand_L=(.300, -.140, 1.120),
                  hand_R=(-.200, -.220, 1.130), right_tuck=1)
    values.update(overrides)
    return values


def _run_other(**overrides):
    return _run(**{"foot_L": (.190, .260, .060, 38), "foot_R": (-.185, -.260, 0, -4), "hand_L": (.260, -.360, 1.180),
                   **overrides})


clip("StumbleMinor", 27, {"Impact": 4, "Catch": 12, "Recover": 24}, [
    # One interrupted step: shoulder dips, the next foot comes down early and wide, and he is running again.
    (0, _run()),
    (5, _run(pelvis=(-.030, -.040, -.210), pelvis_bank=-6, chest_pitch=30, chest_bank=-11, chest_yaw=12,
             foot_L=(.200, -.120, 0, 4), foot_R=(-.220, .060, .110, 18), hand_L=(.430, -.180, 1.130))),
    (12, _run(pelvis=(-.020, -.060, -.250), pelvis_pitch=14, chest_pitch=36, chest_bank=-6, chest_yaw=6,
              foot_L=(.200, .200, .010, 38), foot_R=(-.250, -.230, 0, -4), hand_L=(.420, -.300, 1.020))),
    (19, _run(pelvis=(.000, -.040, -.185), pelvis_pitch=10, chest_pitch=28, foot_L=(.195, -.120, .140, 12),
              foot_R=(-.205, .040, 0, 14), hand_L=(.330, -.200, 1.110))),
    (27, _run()),
])

clip("StumbleSevere", 63, {"Trip": 6, "HandDown": 20, "Gather": 38, "Recover": 58}, [
    # Nearly gone: chest over the toes, free hand to the turf, three scrambling steps to get back under himself.
    (0, _run()),
    (8, _run(pelvis=(-.010, -.140, -.260), pelvis_pitch=28, chest_pitch=52, chest_bank=-6, head_pitch=12,
             foot_L=(.200, .160, 0, 34), foot_R=(-.200, .240, .160, 54), hand_L=(.400, -.500, .860))),
    (19, _run(pelvis=(.020, -.200, -.480), pelvis_pitch=46, chest_pitch=70, chest_bank=10, head_pitch=22,
              foot_L=(.210, .420, .030, 66), foot_R=(-.240, -.200, 0, 4), hand_L=(.360, -.660, .200),
              elbows=((.60, -.10, -.60), (-.38, -.12, -.92)), knee_pole=((0, -.8, -.45), (0, -1, 0)))),
    (30, _run(pelvis=(.016, -.180, -.420), pelvis_pitch=38, chest_pitch=60, chest_bank=6, head_pitch=14,
              foot_L=(.240, -.260, .010, 0), foot_R=(-.220, .180, 0, 42), hand_L=(.440, -.480, .420))),
    (41, _run(pelvis=(.000, -.120, -.310), pelvis_pitch=26, chest_pitch=44, head_pitch=8,
              foot_L=(.220, .120, 0, 28), foot_R=(-.215, -.260, .040, -2), hand_L=(.430, -.180, .860))),
    (52, _run(pelvis=(.000, -.060, -.210), pelvis_pitch=14, chest_pitch=30, foot_L=(.200, -.240, .060, -4),
              foot_R=(-.200, .080, 0, 20), hand_L=(.360, -.120, 1.040))),
    (63, _run(foot_L=(.190, -.120, 0, 0), foot_R=(-.185, .220, .040, 30))),
])

clip("BreakPowerThrough", 36, {"Load": 7, "Break": 14, "Exit": 30}, [
    # Pads under his, then up and through: hips fire, knees pump, and the arms fall off him.
    (0, _leg_drive(0)),
    (7, _run(pelvis=(.010, -.080, -.300), pelvis_pitch=22, chest_pitch=46, chest_yaw=-10, head_pitch=10,
             foot_L=(.210, -.180, 0, 0), foot_R=(-.205, .020, .150, 20), hand_L=(.120, -.420, 1.000))),
    (14, _run(pelvis=(.010, -.150, -.180), pelvis_pitch=16, chest_pitch=32, chest_yaw=14, head_pitch=2,
              foot_L=(.200, .300, 0, 44), foot_R=(-.195, -.260, .100, -2), hand_L=(.360, -.500, 1.200), elbows=WIDE)),
    (22, _run_other(pelvis=(.010, -.110, -.160), pelvis_pitch=12, chest_pitch=30, foot_L=(.195, -.060, .260, 12),
                    foot_R=(-.195, .040, 0, 14), hand_L=(.400, -.200, 1.200))),
    (36, _run()),
], left=False)

clip("BreakShrugOff", 36, {"Dip": 6, "Break": 14, "Exit": 30}, [
    # Tackler on the right: dip that shoulder, rip it through and leave the arm behind.
    (0, _run(pelvis=(.010, -.050, -.190), chest_pitch=30, chest_bank=-6)),
    (6, _run(pelvis=(-.030, -.060, -.280), pelvis_pitch=16, pelvis_yaw=-12, chest_pitch=42, chest_yaw=-28, chest_bank=-14,
             foot_L=(.215, -.200, 0, 0), foot_R=(-.215, .040, .110, 16), hand_L=(.240, -.420, 1.050))),
    (14, _run(pelvis=(.040, -.090, -.210), pelvis_pitch=12, pelvis_yaw=16, chest_pitch=32, chest_yaw=38, chest_bank=12,
              foot_L=(.225, .180, 0, 32), foot_R=(-.190, -.260, .040, -4), hand_L=(.520, .040, 1.150), elbows=WIDE)),
    (23, _run_other(pelvis=(.030, -.060, -.170), pelvis_yaw=8, chest_pitch=26, chest_yaw=14,
                    foot_L=(.200, -.080, .200, 14), foot_R=(-.195, .040, 0, 14), hand_L=(.420, -.140, 1.160))),
    (36, _run()),
])

clip("BreakHighStep", 39, {"Lift": 8, "Clear": 18, "Exit": 34}, [
    # Hands at his feet: yank the knees up and out of them, eyes up, one long step clear.
    (0, _run(chest_pitch=26)),
    (8, _run(pelvis=(.014, -.030, -.090), pelvis_pitch=4, chest_pitch=22, chest_yaw=-8, foot_L=(.190, -.020, 0, 8),
             foot_R=(-.200, -.120, .420, 30), hand_L=(.420, -.380, 1.260), elbows=WIDE)),
    (17, _run(pelvis=(.004, -.100, -.110), pelvis_pitch=10, chest_pitch=26, chest_yaw=6, foot_L=(.200, .260, .120, 58),
              foot_R=(-.205, -.360, .040, -10), hand_L=(.480, -.080, 1.240), elbows=WIDE)),
    (26, _run(pelvis=(.000, -.060, -.130), chest_pitch=24, foot_L=(.205, -.140, .420, 26), foot_R=(-.195, .040, 0, 12),
              hand_L=(.380, -.260, 1.220), elbows=WIDE)),
    (39, _run()),
])

clip("BreakArmTackle", 33, {"Tug": 6, "Break": 13, "Exit": 27}, [
    # A trailing arm hooks the waist, turns him a little, and slides off as he drives out of it.
    (0, _run()),
    (6, _run(pelvis=(.000, .010, -.200), pelvis_pitch=2, chest_pitch=16, chest_yaw=-20, chest_bank=-8, head_yaw=-6,
             foot_L=(.200, -.160, 0, 0), foot_R=(-.205, .060, .100, 18), hand_L=(.440, -.200, 1.120), elbows=WIDE)),
    (13, _run(pelvis=(.010, -.110, -.230), pelvis_pitch=20, chest_pitch=42, chest_yaw=10, foot_L=(.195, .260, 0, 42),
              foot_R=(-.195, -.240, .060, -2), hand_L=(.300, -.480, 1.060))),
    (22, _run_other(pelvis=(.008, -.080, -.170), pelvis_pitch=12, chest_pitch=32, foot_L=(.195, -.080, .230, 14),
                    foot_R=(-.195, .040, 0, 14), hand_L=(.400, -.160, 1.160))),
    (33, _run()),
])

# --- Rises.  Every one lasts as long as GetUp, so the after-play timing does not depend on how a man landed ----------

STAND = pose(pelvis=(.010, -.010, -.130), chest_pitch=14, foot_L=(.200, -.040, 0, 0), foot_R=(-.200, .040, 0, 0),
             hand_L=(.090, -.230, 1.220), hand_R=(-.090, -.190, 1.220))
RISE = {"Push": 14, "Knee": 38, "Rise": 60, "Stand": 78}


def _half_kneel(**overrides):
    """Left knee and right foot down, one hand pushing off."""
    values = pose(pelvis=(.000, -.200, -.470), pelvis_pitch=30, chest_pitch=36, head_pitch=8,
                  foot_L=(.190, .330, 0, 78), foot_R=(-.200, -.230, 0, -2), foot_yaw=(6, -9),
                  hand_L=(.300, -.560, .300), hand_R=(-.200, -.420, .560), palms=((-.33, -.08, -.93), (.80, -.3, -.45)),
                  knee_pole=((0, -.8, -.3), (0, -.9, .4)))
    values.update(overrides)
    return values


clip("GetUpSupine", 78, RISE, [
    # Knees up, rock to the left hip, post the hand, swing the right foot under and stand.
    (0, _supine()),
    (13, pose(pelvis=(.060, .340, -.840), pelvis_pitch=-60, pelvis_bank=14, chest_pitch=-46, chest_bank=16, head_pitch=-18,
              foot_L=(.200, -.260, 0, 0), foot_R=(-.200, -.180, 0, 0), hand_L=(.560, .360, .170), hand_R=(-.060, -.040, .640),
              knee_pole=SUPINE, elbows=((.80, .20, -.30), (-.60, .10, -.60)), palms=((-.18, .06, -.98), (.85, -.29, -.43)))),
    (26, pose(pelvis=(.120, .160, -.760), pelvis_pitch=-14, pelvis_bank=34, chest_pitch=8, chest_bank=28, head_pitch=6,
              foot_L=(.120, -.120, 0, 40), foot_R=(-.200, -.220, 0, 0), foot_yaw=(20, -8), hand_L=(.620, .060, .150),
              hand_R=(-.140, -.360, .600), knee_pole=((.40, -.80, .20), (0, -.60, .80)),
              palms=((-.18, .06, -.98), (.80, -.3, -.45)))),
    (40, _half_kneel(pelvis=(.050, -.060, -.520), pelvis_pitch=22, chest_pitch=36, chest_bank=8, hand_L=(.420, -.360, .260),
                     foot_L=(.170, .360, 0, 80))),
    (56, pose(pelvis=(.010, -.100, -.290), pelvis_pitch=16, chest_pitch=28, foot_L=(.200, .140, 0, 24),
              foot_R=(-.205, -.180, 0, 0), hand_L=(.200, -.380, .820), hand_R=(-.190, -.380, .800),
              knee_pole=((0, -.9, 0), (0, -.9, .1)))),
    (68, pose(pelvis=(.010, -.030, -.170), pelvis_pitch=4, chest_pitch=18, foot_L=(.200, -.010, .015, 4),
              foot_R=(-.200, .000, 0, 0), hand_L=(.120, -.260, 1.140), hand_R=(-.120, -.220, 1.140))),
    (78, STAND),
], left=False)

clip("GetUpSide", 78, RISE, [
    # Off the left hip: elbow, hand, gather the knees under, then up through the right foot.
    (0, _side_left()),
    (13, pose(pelvis=(.220, -.020, -.720), pelvis_bank=62, pelvis_yaw=-10, chest_pitch=22, chest_bank=44, head_bank=20,
              foot_L=(.060, -.120, .010, 58), foot_R=(-.200, -.060, .040, 46), hand_L=(.620, -.220, .150),
              hand_R=(.240, -.380, .330), knee_pole=(.20, -.60, .60), palms=((-.18, -.06, -.98), (.40, -.10, -.90)))),
    (26, pose(pelvis=(.130, -.060, -.640), pelvis_pitch=24, pelvis_bank=30, chest_pitch=40, chest_bank=20, head_pitch=8,
              foot_L=(.120, .220, .010, 72), foot_R=(-.200, -.100, .030, 24), hand_L=(.480, -.440, .180),
              hand_R=(.080, -.560, .240), knee_pole=((.20, -.90, 0), (0, -.80, .50)), palms=FLAT_PALMS)),
    (40, _half_kneel(pelvis=(.040, -.140, -.490), chest_bank=4)),
    (56, pose(pelvis=(.010, -.100, -.290), pelvis_pitch=16, chest_pitch=28, foot_L=(.200, .140, 0, 24),
              foot_R=(-.205, -.180, 0, 0), hand_L=(.200, -.380, .820), hand_R=(-.190, -.380, .800),
              knee_pole=((0, -.9, 0), (0, -.9, .1)))),
    (68, pose(pelvis=(.010, -.030, -.170), pelvis_pitch=4, chest_pitch=18, foot_L=(.200, -.010, .015, 4),
              foot_R=(-.200, .000, 0, 0), hand_L=(.120, -.260, 1.140), hand_R=(-.120, -.220, 1.140))),
    (78, STAND),
])

clip("GetUpKneeling", 78, RISE, [
    (0, pose(pelvis=(.000, .060, -.560), pelvis_pitch=16, chest_pitch=34, head_pitch=14, foot_L=(.190, .400, .010, 82),
             foot_R=(-.190, .400, .010, 82), hand_L=(.240, -.260, .560), hand_R=(-.230, -.240, .570),
             knee_pole=(0, -1, -.1))),
    (18, pose(pelvis=(.010, .000, -.500), pelvis_pitch=18, chest_pitch=32, head_pitch=6, foot_L=(.190, .400, .010, 82),
              foot_R=(-.200, .100, .100, 30), hand_L=(.230, -.300, .600), hand_R=(-.220, -.320, .640),
              knee_pole=((0, -1, -.1), (0, -.9, .4)))),
    (36, _half_kneel(pelvis=(.000, -.140, -.450), hand_L=(.180, -.380, .620), hand_R=(-.200, -.420, .600))),
    (56, pose(pelvis=(.010, -.100, -.290), pelvis_pitch=16, chest_pitch=28, foot_L=(.200, .140, 0, 24),
              foot_R=(-.205, -.180, 0, 0), hand_L=(.200, -.380, .820), hand_R=(-.190, -.380, .800),
              knee_pole=((0, -.9, 0), (0, -.9, .1)))),
    (68, pose(pelvis=(.010, -.030, -.170), pelvis_pitch=4, chest_pitch=18, foot_L=(.200, -.010, .015, 4),
              foot_R=(-.200, .000, 0, 0), hand_L=(.120, -.260, 1.140), hand_R=(-.120, -.220, 1.140))),
    (78, STAND),
], left=False)

clip("GetUpSeated", 78, RISE, [
    (0, pose(pelvis=(.000, .300, -.850), pelvis_pitch=-26, chest_pitch=8, head_pitch=10, foot_L=(.200, -.420, 0, -10),
             foot_R=(-.200, -.340, 0, -6), hand_L=(.300, .420, .150), hand_R=(-.180, .000, .560),
             knee_pole=SUPINE, elbows=((.70, .30, -.40), (-.60, .10, -.60)), palms=((-.18, .06, -.98), (.85, -.29, -.43)))),
    (14, pose(pelvis=(.040, .240, -.830), pelvis_pitch=-14, pelvis_bank=10, chest_pitch=20, chest_bank=12, head_pitch=8,
              foot_L=(.160, -.200, 0, 12), foot_R=(-.200, -.260, 0, 0), hand_L=(.480, .240, .150), hand_R=(-.160, -.240, .620),
              knee_pole=((.30, -.70, .60), (0, -.60, .80)), palms=((-.18, .06, -.98), (.80, -.3, -.45)))),
    (28, pose(pelvis=(.080, .060, -.680), pelvis_pitch=8, pelvis_bank=20, chest_pitch=30, chest_bank=16, head_pitch=6,
              foot_L=(.130, .060, 0, 52), foot_R=(-.200, -.230, 0, 0), foot_yaw=(18, -8), hand_L=(.540, -.080, .170),
              hand_R=(-.160, -.380, .600), knee_pole=((.40, -.80, 0), (0, -.70, .70)),
              palms=((-.18, .06, -.98), (.80, -.3, -.45)))),
    (42, _half_kneel(pelvis=(.040, -.100, -.500), hand_L=(.380, -.420, .280))),
    (56, pose(pelvis=(.010, -.100, -.290), pelvis_pitch=16, chest_pitch=28, foot_L=(.200, .140, 0, 24),
              foot_R=(-.205, -.180, 0, 0), hand_L=(.200, -.380, .820), hand_R=(-.190, -.380, .800),
              knee_pole=((0, -.9, 0), (0, -.9, .1)))),
    (68, pose(pelvis=(.010, -.030, -.170), pelvis_pitch=4, chest_pitch=18, foot_L=(.200, -.010, .015, 4),
              foot_R=(-.200, .000, 0, 0), hand_L=(.120, -.260, 1.140), hand_R=(-.120, -.220, 1.140))),
    (78, STAND),
], left=False)

# The other half of a clip authored in animation.py.
CLIPS["CarrierStiffArmRight"] = {"frames": 36, "loop": False, "phases": {"Extend": 12, "Retract": 28}}
