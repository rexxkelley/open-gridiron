"""What the man with the ball does to the man in front of him: jukes, spins, stiff arms, trucks, hurdles and dives.

Three kinds of clip.  Jukes, stiff arms and trucks are played from the hips up over legs that are really running
(ActionLayerModifier), so their feet are only a fallback.  Spins, the jump cut and the hurdles leave the ground or turn on
it and take the legs as well; ``travel`` works out where each boot has to be in the body's frame for it to stay put on
the turf while the body runs over it.  Dives end on the ground.

Naming: a base name works to his right: he cuts or spins to his right, uses the right arm or leads with the right
shoulder, and an extended dive has the ball in the right hand.  ``Left`` is the mirror image.
"""

from math import cos, pi, radians, sin

from action_curves import sample
from movement import RUN_L, RUN_R, WIDE, over, run
from poses import ground_pose, pose
from tackles import CLIPS
import tackles

LOW_ELBOWS = ((.62, .10, -.78), (-.62, .10, -.78))
TIGHT = ((.40, .02, -.92), (-.40, .02, -.92))

# --- Feet that belong to the turf --------------------------------------------------------------------------------

# Metres a second the feet of each travelling clip were laid out for; check_m3.py holds the planted boots to it.
SPEEDS = {}


class Travel(list):
    speed = 0.0


def clip(name, frames, phases, keys, **options):
    if isinstance(keys, Travel):
        SPEEDS[name] = SPEEDS[name + "Left"] = keys.speed
    tackles.clip(name, frames, phases, keys, **options)


def _track(keys, frame):
    return sample([(at, {"v": tuple(map(float, value))}) for at, value in keys], frame, False)["v"]


def travel(frames, speed, body, left, right, turn=((0, 0),), air_l=None, air_r=None, lift=.17, clear=0):
    """Keys for a clip whose body moves ``speed`` metres a second straight ahead while it turns.

    ``left`` and ``right`` list each boot's steps as (down, up, across, ahead): it is planted from one frame to the
    other, ``across`` to his left of the line he runs on and ``ahead`` of the hips halfway through.  Between steps it
    swings by itself, ``lift`` high, or through the body-frame points of ``air_*``: {frame: (x, y, lift, pitch)}.
    ``clear`` is how high it already is a frame after it leaves the turf and still is a frame before it lands, for a
    swing so slow that it would skim.
    """
    turn = [(at, (value,)) for at, value in turn]
    facing = [_track(turn, f)[0] if len(turn) > 1 else 0.0 for f in range(frames + 1)]

    def faces(frame):
        return facing[max(0, min(frames, frame))]

    step = speed / 60.0

    def body_frame(x, y, frame):
        angle = -radians(faces(frame))
        y += step * frame
        return x * cos(angle) - y * sin(angle), x * sin(angle) + y * cos(angle)

    def boot(steps, air, side):
        spots, yaws = {}, {}
        for down, up, across, ahead in steps:
            middle = (down + up) / 2
            # He puts it down already turned a little the way he is about to go.
            opens = 5 * side if len(turn) < 2 or down < 0 else -18 if faces(up) - faces(down) < -30 else 5 * side
            world_yaw = None
            # A step wholly outside the clip is there so a loop's foot swings in from it.
            outside = up < 0 or down > frames
            for f in range(down if outside else max(0, down), (up if outside else min(frames, up)) + 1):
                x, y = body_frame(across, -ahead - step * middle, f)
                into = (f - down) / max(1, up - down)
                angle = -7 * max(0.0, 1 - into * 5) + 30 * max(0.0, (into - .62) / .38)
                world_yaw = faces(f) + opens if world_yaw is None else world_yaw
                relative = max(-34, min(34, world_yaw - faces(f)))
                world_yaw = faces(f) + relative
                spots[f] = (x, y, 0.0, angle)
                yaws[f] = (relative,)
            for f, angle in ((down - 1, -7), (up + 1, 30)) if clear else ():
                if outside or 0 <= f <= frames:
                    spots[f] = (*body_frame(across, -ahead - step * middle, f), clear, angle)
        planted = sorted(spots)
        for before, after in zip(planted, planted[1:]):
            if after - before > 1 and not any(before < f < after for f in (air or {})):
                a, b = spots[before], spots[after]
                middle = (before + after) // 2
                spots[middle] = ((a[0] + b[0]) / 2 + .02 * side, (a[1] + b[1]) / 2, lift, 26)
        spots.update(air or {})
        # Off the ground at either end he is still running: the foot is on its way down, or has just left.
        first, last = planted[0], planted[-1]
        if first > 0 and min(spots) == first:
            into, (x, y, _, angle) = min(6, first), spots[first]
            spots[first - into] = (x, y + .035 * into, .020 * into, angle + 2 * into)
        if last < frames and max(spots) == last:
            on, (x, y, _, angle) = min(6, frames - last), spots[last]
            spots[last + on] = (x, y + step * on * .6, .028 * on, angle + 5 * on)
        track, turned = sorted(spots.items()), sorted(yaws.items())
        return [(_track(track, f), _track(turned, f)[0]) for f in range(frames + 1)]

    feet_l, feet_r = boot(left, air_l, 1), boot(right, air_r, -1)
    timed = [(at, dict(values)) for at, values in body]
    keys = Travel()
    keys.speed = speed
    for f in range(frames + 1):
        values = sample(timed, f, False)
        values.update(foot_L=feet_l[f][0], foot_R=feet_r[f][0], foot_yaw=(feet_l[f][1], feet_r[f][1]), turn=facing[f])
        keys.append((f, values))
    return keys


# --- Jukes ----------------------------------------------------------------------------------------------------------

# One hard step: a dip of the outside shoulder and he is already going the other way.
clip("JukeQuick", 19, {"Fake": 4, "Go": 10}, [
    (0, RUN_R),
    (4, pose(pelvis=(.035, -.005, -.185), pelvis_pitch=5, pelvis_bank=-3, chest_pitch=18, chest_yaw=11, chest_bank=-10,
             head_yaw=9, head_pitch=-2, hand_L=(.440, -.190, 1.080), hand_R=(-.280, -.390, 1.190), elbows=WIDE)),
    (10, over(run("L", 1.1, pelvis=(-.035, -.035, -.185), pelvis_pitch=8, pelvis_yaw=-9, pelvis_bank=3, chest_pitch=22,
                  chest_yaw=-19, chest_bank=8, head_yaw=-17, head_pitch=-4), hand_L=(.030, -.500, 1.240))),
    (19, over(RUN_R, chest_pitch=17)),
])

# At full speed nothing below the ribs tells: the shoulders slide off one line and onto the next.
clip("JukeSpeed", 24, {"Slide": 7, "Lean": 14}, [
    (0, RUN_R),
    (7, run("R", .9, pelvis=(.018, -.020, -.145), pelvis_pitch=7, chest_pitch=18, chest_yaw=13, chest_bank=-6, head_yaw=-9)),
    (14, over(run("L", 1.05, pelvis=(-.022, -.030, -.150), pelvis_pitch=8, pelvis_yaw=-5, chest_pitch=20, chest_yaw=-15,
                  chest_bank=9, head_yaw=-11, head_pitch=-2), hand_L=(.070, -.470, 1.240))),
    (24, over(RUN_R, chest_pitch=17)),
])

# He means the first one: all the way down over the outside foot, eyes gone before the hips are, then out of it low.
clip("JukeHard", 34, {"Commit": 5, "Bottom": 11, "Drive": 19}, [
    (0, RUN_R),
    (5, pose(pelvis=(.060, .000, -.235), pelvis_pitch=5, pelvis_bank=-5, pelvis_yaw=6, chest_pitch=22, chest_yaw=17,
             chest_bank=-15, head_yaw=17, head_pitch=-4, hand_L=(.500, -.200, 1.030), hand_R=(-.270, -.430, 1.200), elbows=WIDE)),
    (11, pose(pelvis=(.055, .005, -.290), pelvis_pitch=7, pelvis_bank=-3, chest_pitch=28, chest_yaw=8, chest_bank=-9,
              head_yaw=-24, head_pitch=-8, hand_L=(.480, -.260, .980), hand_R=(-.330, -.330, 1.060), elbows=WIDE)),
    (19, over(run("L", 1.15, pelvis=(-.055, -.045, -.240), pelvis_pitch=11, pelvis_yaw=-19, pelvis_bank=4, chest_pitch=29,
                  chest_yaw=-27, chest_bank=10, head_yaw=-17, head_pitch=-9), hand_L=(.000, -.560, 1.180))),
    (27, run("R", 1.05, pelvis=(-.015, -.050, -.185), pelvis_pitch=10, pelvis_yaw=-6, chest_pitch=25, chest_yaw=12, head_yaw=-8,
             head_pitch=-6)),
    (34, over(RUN_L, chest_pitch=19)),
])

# The leg goes dead and so does everything above it; he stands there half turned the wrong way, then he is not there.
clip("JukeDeadLeg", 36, {"Show": 6, "Dead": 13, "Drop": 19, "Go": 26}, [
    (0, RUN_R),
    (6, pose(pelvis=(.030, .030, -.130), pelvis_pitch=1, pelvis_yaw=11, chest_pitch=11, chest_yaw=15, chest_bank=-6,
             head_yaw=12, hand_L=(.390, -.120, 1.040), hand_R=(-.290, -.300, 1.160), elbows=WIDE)),
    (13, pose(pelvis=(.040, .045, -.115), pelvis_pitch=-1, pelvis_yaw=13, pelvis_bank=-5, chest_pitch=8, chest_yaw=12,
              chest_bank=-8, head_yaw=10, hand_L=(.400, -.060, 1.000), hand_R=(-.310, -.250, 1.120), elbows=WIDE)),
    (19, pose(pelvis=(-.020, .010, -.245), pelvis_pitch=7, pelvis_yaw=-3, chest_pitch=25, chest_yaw=5, chest_bank=5,
              head_yaw=-22, head_pitch=-6, hand_L=(.400, -.260, 1.040), hand_R=(-.330, -.260, 1.050), elbows=WIDE)),
    (26, over(run("L", 1.15, pelvis=(-.030, -.070, -.215), pelvis_pitch=13, pelvis_yaw=-11, chest_pitch=33, chest_yaw=-19,
                  chest_bank=5, head_yaw=-10, head_pitch=-11), hand_L=(.050, -.560, 1.150))),
    (36, over(RUN_R, chest_pitch=20)),
])

# He comes up out of his run as if it were over, lets the man settle, and goes again from low.
clip("JukeHesitation", 38, {"Rise": 7, "Hang": 14, "Sink": 21, "Burst": 28}, [
    (0, RUN_R),
    (7, pose(pelvis=(.000, .040, -.085), pelvis_pitch=0, chest_pitch=5, chest_yaw=5, head_pitch=0, head_yaw=7,
             hand_L=(.330, -.360, 1.300), hand_R=(-.310, -.330, 1.270), elbows=WIDE)),
    (14, pose(pelvis=(-.015, .050, -.075), pelvis_pitch=-1, chest_pitch=3, chest_yaw=-6, chest_bank=3, head_yaw=-7,
              hand_L=(.320, -.340, 1.270), hand_R=(-.330, -.340, 1.290), elbows=WIDE)),
    (21, pose(pelvis=(.000, .010, -.235), pelvis_pitch=8, chest_pitch=27, chest_yaw=8, head_pitch=-7,
              hand_L=(.330, -.250, 1.060), hand_R=(-.280, -.360, 1.080), elbows=WIDE)),
    (28, run("L", 1.2, pelvis=(.000, -.085, -.215), pelvis_pitch=14, chest_pitch=37, chest_yaw=-15, head_pitch=-13, head_yaw=9)),
    (38, over(RUN_R, chest_pitch=21)),
], left=False)

# Both feet, one compact hop sideways, and he lands on a base he can run from.
clip("JukeJumpCut", 32, {"Load": 4, "Off": 8, "Land": 18, "Go": 25}, travel(32, 3.0, [
    (0, RUN_R),
    (4, pose(pelvis=(.040, .015, -.285), pelvis_pitch=8, chest_pitch=28, chest_yaw=6, chest_bank=-6, head_yaw=-14, head_pitch=-7,
             hand_L=(.430, -.260, .980), hand_R=(-.360, -.240, .990), elbows=WIDE)),
    (9, pose(pelvis=(-.020, -.010, -.065), pelvis_pitch=5, pelvis_bank=5, chest_pitch=17, chest_yaw=-4, chest_bank=8,
             head_yaw=-16, head_pitch=-4, hand_L=(.470, -.300, 1.260), hand_R=(-.440, -.260, 1.230), elbows=WIDE)),
    (13, pose(pelvis=(-.010, -.010, -.040), pelvis_pitch=5, pelvis_bank=2, chest_pitch=17, chest_yaw=-7, chest_bank=4,
              head_yaw=-15, head_pitch=-4, hand_L=(.480, -.280, 1.230), hand_R=(-.460, -.230, 1.190), elbows=WIDE)),
    (19, pose(pelvis=(-.030, .000, -.270), pelvis_pitch=8, pelvis_bank=-3, chest_pitch=27, chest_yaw=-6, chest_bank=-4,
              head_yaw=-9, head_pitch=-8, hand_L=(.440, -.270, 1.020), hand_R=(-.400, -.270, 1.010), elbows=WIDE)),
    (26, run("L", 1.15, pelvis=(-.010, -.070, -.210), pelvis_pitch=13, pelvis_yaw=-6, chest_pitch=33, chest_yaw=-15, head_yaw=4,
             head_pitch=-11)),
    (32, over(RUN_R, chest_pitch=20)),
], left=[(-2, 8, .235, .00), (18, 27, .220, -.05)], right=[(1, 8, -.215, .02), (18, 23, -.285, .08), (31, 42, -.150, .02)],
    air_l={13: (.185, .050, .160, 18)}, air_r={13: (-.235, -.030, .150, 4)}))

# --- Spins ----------------------------------------------------------------------------------------------------------


def _spin(low, lean, tuck=0.0, **changes):
    """Turning: hips under him, elbows in, both hands to the ball, the head round before the shoulders."""
    values = pose(pelvis=(-.010, .000, low), pelvis_pitch=5, chest_pitch=lean, chest_yaw=-13, chest_bank=3, head_yaw=-30,
                  head_pitch=-2, hand_L=(.080, -.330 + tuck, 1.140), hand_R=(-.090, -.320 + tuck, 1.130), elbows=TIGHT,
                  palms=((-.72, -.29, -.55), (.72, -.29, -.55)))
    values.update(changes)
    return values


# A phone booth: one foot, one turn, and a balanced step out.
clip("SpinTight", 31, {"Plant": 3, "Back": 13, "Step": 18, "Exit": 27}, travel(31, 2.6, [
    (0, over(RUN_R, chest_pitch=17)),
    (4, _spin(-.205, 22, chest_yaw=10, head_yaw=-16)),
    (12, _spin(-.225, 23)),
    (20, _spin(-.205, 23, head_yaw=-24)),
    (26, _spin(-.180, 25, chest_yaw=-8, head_yaw=-8, hand_L=(.250, -.300, 1.110), hand_R=(-.210, -.300, 1.110))),
    (31, over(RUN_L, chest_pitch=20)),
], left=[(-14, -4, .150, .00), (4, 17, .030, .02), (28, 38, .140, .02)], right=[(-8, 5, -.150, .00), (18, 28, -.110, .04)],
    turn=((0, 0), (5, -34), (10, -112), (17, -238), (23, -322), (28, -354), (31, -360))))

# On the move: the line he is running does not change, he just goes round on it.
clip("SpinRunning", 33, {"Plant": 2, "Back": 12, "Step": 12, "Exit": 28}, travel(33, 5.0, [
    (0, over(RUN_R, chest_pitch=17)),
    (4, _spin(-.175, 21, chest_yaw=10, head_yaw=-18)),
    (12, _spin(-.180, 21)),
    (20, _spin(-.165, 22, head_yaw=-26)),
    (27, _spin(-.150, 24, chest_yaw=-9, head_yaw=-9, hand_L=(.260, -.290, 1.120), hand_R=(-.220, -.300, 1.110))),
    (33, over(RUN_L, chest_pitch=20)),
], left=[(-14, -6, .150, .00), (5, 14, .030, .02), (24, 33, .130, .02)], right=[(-5, 4, -.140, .00), (15, 24, -.100, .04)],
    turn=((0, 0), (5, -36), (10, -118), (15, -222), (21, -312), (27, -351), (33, -360))))

# Off a body: the shoulder takes the hit, he rolls round it with his back to the man, and the grip has nothing to hold.
clip("SpinContact", 40, {"Hit": 4, "Roll": 14, "Free": 24, "Exit": 34}, travel(40, 2.2, [
    (0, over(RUN_R, chest_pitch=18)),
    (4, _spin(-.250, 30, chest_yaw=20, chest_bank=-7, head_yaw=-10)),
    (12, _spin(-.285, 30, tuck=.03, chest_bank=-6, pelvis_bank=-4)),
    (20, _spin(-.275, 29, tuck=.02, chest_bank=6, head_yaw=-28)),
    (28, _spin(-.230, 30, chest_yaw=-20, chest_bank=6, head_yaw=-22, hand_R=(-.420, -.050, 1.060), elbows=WIDE)),
    (34, _spin(-.195, 29, chest_yaw=6, head_yaw=-6, hand_L=(.250, -.360, 1.080), hand_R=(-.250, -.220, 1.080))),
    (40, over(RUN_L, chest_pitch=21)),
], left=[(-14, -5, .150, .00), (5, 18, .050, .02), (30, 42, .160, .04)], right=[(-8, 6, -.180, .00), (19, 30, -.160, .04)],
    turn=((0, 0), (5, -18), (11, -78), (18, -168), (24, -250), (30, -322), (36, -354), (40, -360))))

# Caught in the middle of it: the turn dies with his back to the play and he has to fight round on heavy feet.
clip("SpinFailed", 48, {"Plant": 3, "Caught": 15, "Stagger": 26, "Round": 40}, travel(48, 1.3, [
    (0, over(RUN_R, chest_pitch=17)),
    (4, _spin(-.205, 22, chest_yaw=10, head_yaw=-16)),
    (11, _spin(-.225, 23)),
    (16, _spin(-.175, 8, chest_yaw=17, chest_bank=-10, head_yaw=9, head_pitch=-10, pelvis_pitch=-4)),
    (25, _spin(-.310, 36, chest_yaw=9, chest_bank=-12, head_yaw=-9, head_pitch=6, hand_L=(.460, -.240, .900), elbows=WIDE)),
    (35, _spin(-.260, 33, chest_yaw=-12, chest_bank=5, head_yaw=-24, hand_L=(.300, -.320, 1.000), elbows=WIDE)),
    (48, over(RUN_L, chest_pitch=22)),
], left=[(-14, -5, .150, .00), (4, 19, .060, .02), (31, 44, .210, .02)], right=[(-8, 5, -.170, .00), (17, 32, -.210, .04), (44, 54, -.190, .04)],
    turn=((0, 0), (4, -20), (9, -95), (14, -158), (22, -172), (30, -215), (38, -310), (48, -360))))

# --- Stiff arms: the client puts the hand on the man; these say how the rest of him stands behind it ------------------

clip("StiffArmQuick", 26, {"Punch": 9, "Release": 16}, [
    (0, RUN_L),
    (5, over(run("L", .8, pelvis=(.010, -.015, -.140), pelvis_pitch=5, chest_pitch=16, chest_yaw=-10, head_yaw=-7),
             hand_R=(-.270, -.230, 1.270), elbows=((.58, .10, -.81), (-.62, .40, -.68)))),
    (9, pose(pelvis=(-.010, -.030, -.145), pelvis_pitch=6, chest_pitch=17, chest_yaw=15, chest_bank=3, head_yaw=-8,
             hand_R=(-.330, -.660, 1.370), hand_L=(.280, -.140, 1.110), elbows=((.44, .62, -.65), (-.50, -.10, -.86)),
             palms=((-.84, -.30, -.45), (.10, -.90, -.42)))),
    (14, pose(pelvis=(-.010, -.030, -.140), pelvis_pitch=6, chest_pitch=17, chest_yaw=17, chest_bank=3, head_yaw=-6,
              hand_R=(-.340, -.670, 1.360), hand_L=(.300, -.110, 1.100), elbows=((.44, .62, -.65), (-.50, -.10, -.86)),
              palms=((-.84, -.30, -.45), (.10, -.90, -.42)))),
    (26, RUN_R),
])

# Locked out: he runs on with a man on the end of his arm.
clip("StiffArmExtended", 44, {"Reach": 11, "Hold": 26, "Release": 33}, [
    (0, RUN_L),
    (6, over(run("L", .8, pelvis=(.010, -.015, -.145), pelvis_pitch=5, chest_pitch=16, chest_yaw=-9, head_yaw=-10),
             hand_R=(-.310, -.280, 1.310), elbows=((.58, .10, -.81), (-.62, .40, -.68)))),
    (12, pose(pelvis=(-.015, -.020, -.150), pelvis_pitch=5, chest_pitch=16, chest_yaw=18, chest_bank=5, head_yaw=-12,
              hand_R=(-.440, -.620, 1.400), hand_L=(.290, -.140, 1.110), elbows=((.44, .62, -.65), (-.56, -.06, -.83)),
              palms=((-.84, -.30, -.45), (.05, -.92, -.38)))),
    (28, pose(pelvis=(-.020, -.015, -.155), pelvis_pitch=5, chest_pitch=17, chest_yaw=22, chest_bank=7, head_yaw=-9,
              hand_R=(-.480, -.590, 1.380), hand_L=(.310, -.110, 1.100), elbows=((.44, .62, -.65), (-.56, -.06, -.83)),
              palms=((-.84, -.30, -.45), (.05, -.92, -.38)))),
    (35, over(RUN_L, hand_R=(-.400, -.330, 1.230), chest_yaw=6)),
    (44, RUN_R),
])

# Strength: he sits down behind it, gets the shoulder in line, and puts the man where he wants him.
clip("StiffArmPower", 46, {"Load": 7, "Plant": 13, "Press": 22, "Release": 33}, [
    (0, RUN_L),
    (7, pose(pelvis=(.010, .000, -.215), pelvis_pitch=6, chest_pitch=22, chest_yaw=-13, chest_bank=2, head_yaw=-10,
             hand_R=(-.290, -.220, 1.200), hand_L=(.270, -.220, 1.080), elbows=((.58, .10, -.81), (-.66, .40, -.64)))),
    (13, pose(pelvis=(-.015, -.050, -.210), pelvis_pitch=10, chest_pitch=25, chest_yaw=19, chest_bank=5, head_yaw=-10,
              head_pitch=-4, hand_R=(-.330, -.690, 1.300), hand_L=(.280, -.130, 1.050),
              elbows=((.44, .62, -.65), (-.52, -.06, -.85)), palms=((-.84, -.30, -.45), (.10, -.90, -.42)))),
    (22, pose(pelvis=(-.025, -.080, -.185), pelvis_pitch=12, pelvis_yaw=9, chest_pitch=27, chest_yaw=32, chest_bank=8, head_yaw=-5,
              head_pitch=-5, hand_R=(-.400, -.720, 1.290), hand_L=(.310, -.060, 1.040),
              elbows=((.44, .62, -.65), (-.52, -.06, -.85)), palms=((-.84, -.30, -.45), (.10, -.90, -.42)))),
    (33, over(RUN_L, pelvis=(.000, -.040, -.165), chest_pitch=22, chest_yaw=9, hand_R=(-.420, -.380, 1.180))),
    (46, over(RUN_R, chest_pitch=18)),
])

# He never gets square to it: the hand meets a shoulder going by and sweeps it past.
clip("StiffArmGlancing", 30, {"Meet": 8, "Sweep": 15}, [
    (0, RUN_L),
    (8, pose(pelvis=(-.010, -.020, -.155), pelvis_pitch=6, chest_pitch=16, chest_yaw=4, chest_bank=5, head_yaw=-19,
             hand_R=(-.560, -.420, 1.330), hand_L=(.270, -.180, 1.120), elbows=((.44, .62, -.65), (-.70, .10, -.70)),
             palms=((-.84, -.30, -.45), (-.40, -.80, -.40)))),
    (15, pose(pelvis=(.010, -.030, -.150), pelvis_pitch=7, chest_pitch=19, chest_yaw=-17, chest_bank=2, head_yaw=-9,
              hand_R=(-.640, .020, 1.170), hand_L=(.180, -.390, 1.200), elbows=((.58, .10, -.81), (-.50, .60, -.60)),
              palms=((-.84, -.30, -.45), (-.70, .10, -.70)))),
    (30, RUN_R),
])

# The arm goes: elbow folds, the shoulder is driven back over his hip.
clip("StiffArmFailed", 36, {"Reach": 8, "Fold": 14, "Gather": 25}, [
    (0, RUN_L),
    (8, pose(pelvis=(-.010, -.025, -.155), pelvis_pitch=5, chest_pitch=17, chest_yaw=15, chest_bank=3, head_yaw=-9,
             hand_R=(-.350, -.640, 1.360), hand_L=(.280, -.140, 1.110), elbows=((.44, .62, -.65), (-.50, -.10, -.86)))),
    (14, pose(pelvis=(.025, .030, -.205), pelvis_pitch=-2, chest_pitch=12, chest_yaw=-23, chest_bank=10, head_yaw=-6, head_pitch=-6,
              hand_R=(-.540, -.060, 1.060), hand_L=(.200, -.330, 1.130), elbows=((.62, .10, -.78), (-.55, .60, -.57)))),
    (24, pose(pelvis=(.010, -.040, -.245), pelvis_pitch=12, chest_pitch=33, chest_yaw=-9, chest_bank=6, head_pitch=2,
              hand_R=(-.450, -.300, .970), hand_L=(.250, -.260, 1.050), elbows=LOW_ELBOWS)),
    (36, over(RUN_R, chest_pitch=20)),
])

# --- Trucks: right shoulder leads, so the ball is on the other side -------------------------------------------------

FLIPPER = ((.42, .10, -.90), (-.86, -.22, -.46))


def _pads(low, reach, lean, turn_, dip, **changes):
    """Right shoulder presented, forearm across, eyes on what he is about to hit."""
    values = pose(pelvis=(-.010, -reach, low), pelvis_pitch=lean * .46, pelvis_yaw=turn_ * .35, chest_pitch=lean, chest_yaw=turn_,
                  chest_bank=dip, head_pitch=-lean * .28, head_yaw=turn_ * -.35, hand_R=(-.120, -.500, 1.090),
                  hand_L=(.170, -.330, 1.040), elbows=FLIPPER, palms=((-.72, -.29, -.55), (.55, .20, -.80)))
    values.update(changes)
    return values


clip("TruckPower", 38, {"Load": 6, "Hit": 12, "Drive": 20}, [
    (0, over(RUN_R, chest_pitch=18)),
    (6, _pads(-.200, .030, 27, 5, 2, hand_R=(-.330, -.260, 1.090), elbows=LOW_ELBOWS)),
    (12, _pads(-.215, .110, 38, 25, 7)),
    (20, _pads(-.155, .120, 30, 19, 4, hand_R=(-.170, -.560, 1.230))),
    (28, over(RUN_L, pelvis=(.0, -.070, -.170), pelvis_pitch=12, chest_pitch=28)),
    (38, over(RUN_R, chest_pitch=20)),
])

# He is a runner until the last step; the pads drop, it is over, and he is a runner again.
clip("TruckSpeed", 30, {"Dip": 8, "Hit": 12, "Clear": 19}, [
    (0, RUN_R),
    (6, over(RUN_L, chest_pitch=19)),
    (12, _pads(-.170, .070, 31, 28, 8)),
    (19, _pads(-.145, .060, 24, 9, 3, hand_R=(-.280, -.400, 1.190), elbows=LOW_ELBOWS)),
    (30, over(RUN_R, chest_pitch=19)),
])

# Half a man: the shoulder turns into it and rolls off, and so does he.
clip("TruckGlancing", 30, {"Hit": 9, "Roll": 16}, [
    (0, RUN_R),
    (4, _pads(-.180, .030, 26, 5, 3, hand_R=(-.340, -.240, 1.080), elbows=LOW_ELBOWS)),
    (9, _pads(-.180, .050, 29, 34, 13)),
    (16, _pads(-.160, .050, 27, -15, 5, head_yaw=4, hand_R=(-.420, -.120, 1.110), elbows=WIDE)),
    (30, over(RUN_L, chest_pitch=19)),
])


def _yard(low, sway):
    """Everything folded round the ball, short steps, and something always pushing."""
    return pose(pelvis=(.014 * sway, -.070, low), pelvis_pitch=17, pelvis_yaw=5 * sway, chest_pitch=37, chest_yaw=-6 * sway,
                chest_bank=3 * sway, head_pitch=-7, hand_L=(.080, -.430, 1.040), hand_R=(-.070, -.420, 1.050), elbows=LOW_ELBOWS,
                palms=((-.80, -.10, -.55), (.80, -.10, -.55)))


clip("TruckShortYardage", 54, {"Fold": 9, "Hit": 15, "Drive": 33}, [
    (0, over(RUN_R, chest_pitch=22)), (9, _yard(-.205, 1)), (17, _yard(-.180, -1)), (25, _yard(-.205, 1)), (33, _yard(-.175, -1)),
    (41, _yard(-.185, 1)), (54, over(RUN_R, chest_pitch=25, pelvis=(.0, -.050, -.170))),
])

# The other man wins it: stood up, turned, and looking for his feet.
clip("TruckFailed", 42, {"Hit": 10, "Stopped": 16, "Gather": 28}, [
    (0, over(RUN_R, chest_pitch=18)),
    (5, _pads(-.195, .030, 27, 5, 2, hand_R=(-.330, -.260, 1.090), elbows=LOW_ELBOWS)),
    (10, _pads(-.210, .100, 37, 24, 7)),
    (16, pose(pelvis=(.010, .080, -.190), pelvis_pitch=-5, chest_pitch=6, chest_yaw=-20, chest_bank=-8, head_pitch=-12, head_yaw=6,
              hand_R=(-.470, -.220, 1.210), hand_L=(.180, -.290, 1.160), elbows=WIDE)),
    (28, pose(pelvis=(.030, -.030, -.215), pelvis_pitch=12, chest_pitch=31, chest_yaw=7, chest_bank=-8, head_pitch=3,
              hand_R=(-.450, -.330, .930), hand_L=(.200, -.330, 1.000), elbows=WIDE)),
    (42, over(RUN_L, chest_pitch=22)),
])

# Nobody wins it: both fold on the hit, both come back off it.
clip("TruckMutual", 46, {"Hit": 10, "Compress": 14, "Rebound": 21, "Gather": 32}, [
    (0, over(RUN_R, chest_pitch=18)),
    (5, _pads(-.195, .030, 27, 5, 2, hand_R=(-.330, -.260, 1.090), elbows=LOW_ELBOWS)),
    (10, _pads(-.215, .100, 37, 24, 7)),
    (14, _pads(-.250, .050, 40, 14, 3, hand_R=(-.200, -.400, 1.050))),
    (21, pose(pelvis=(.000, .070, -.190), pelvis_pitch=2, chest_pitch=15, chest_yaw=-9, chest_bank=-4, head_pitch=-6,
              hand_R=(-.430, -.240, 1.120), hand_L=(.190, -.300, 1.110), elbows=WIDE)),
    (32, pose(pelvis=(.000, -.030, -.200), pelvis_pitch=11, chest_pitch=30, chest_yaw=6, head_pitch=1,
              hand_R=(-.380, -.330, .990), hand_L=(.190, -.330, 1.030), elbows=WIDE)),
    (46, over(RUN_L, chest_pitch=22)),
])

# --- The men they happen to -----------------------------------------------------------------------------------------

BREAKDOWN = pose(pelvis=(.0, .000, -.190), pelvis_pitch=6, chest_pitch=24, head_pitch=-4, hand_L=(.330, -.380, 1.080),
                 hand_R=(-.330, -.380, 1.080), elbows=WIDE)

# A hand in his right shoulder: it goes, the arms miss, and he spends two steps getting it back.
clip("StiffArmed", 44, {"Hit": 4, "Turned": 11, "Lurch": 23, "Back": 38}, [
    (0, BREAKDOWN),
    (4, pose(pelvis=(.010, .040, -.175), pelvis_pitch=0, chest_pitch=8, chest_yaw=-24, chest_bank=6, head_pitch=-12, head_yaw=10,
             hand_L=(.150, -.560, 1.230), hand_R=(-.480, -.060, 1.300), elbows=WIDE)),
    (11, pose(pelvis=(.040, .070, -.220), pelvis_pitch=-3, pelvis_yaw=-16, chest_pitch=5, chest_yaw=-44, chest_bank=10,
              head_pitch=-10, head_yaw=16, hand_L=(.020, -.520, 1.160), hand_R=(-.600, .160, 1.200), elbows=WIDE)),
    (23, pose(pelvis=(.020, -.050, -.230), pelvis_pitch=15, pelvis_yaw=-5, chest_pitch=36, chest_yaw=-14, chest_bank=-7, head_pitch=6,
              hand_L=(.330, -.560, .840), hand_R=(-.480, -.260, .960), elbows=WIDE)),
    (44, over(RUN_L, chest_pitch=22)),
])

# Run over but not down: the chest goes back, the arms come forward, and he sits into a stagger.
clip("Trucked", 50, {"Hit": 3, "Back": 9, "Sit": 20, "Back up": 40}, [
    (0, BREAKDOWN),
    (4, pose(pelvis=(.000, .090, -.200), pelvis_pitch=-9, chest_pitch=2, chest_yaw=-13, head_pitch=9,
             hand_L=(.300, -.520, 1.170), hand_R=(-.250, -.500, 1.150), elbows=WIDE)),
    (10, pose(pelvis=(.010, .130, -.250), pelvis_pitch=-15, chest_pitch=-18, chest_yaw=-22, chest_bank=7, head_pitch=-20,
              hand_L=(.480, -.330, 1.420), hand_R=(-.560, -.150, 1.340), elbows=WIDE)),
    (21, pose(pelvis=(.020, .080, -.300), pelvis_pitch=4, chest_pitch=22, chest_yaw=-8, chest_bank=5, head_pitch=4,
              hand_L=(.560, -.260, .880), hand_R=(-.590, -.160, .900), elbows=WIDE)),
    (34, pose(pelvis=(.000, -.020, -.215), pelvis_pitch=12, chest_pitch=31, chest_yaw=5, head_pitch=2,
              hand_L=(.380, -.360, .960), hand_R=(-.400, -.310, .970), elbows=WIDE)),
    (50, over(RUN_R, chest_pitch=22)),
])

# --- Hurdles: off the left foot, right knee through -------------------------------------------------------------------


def _over(high, lean, **changes):
    """In the air: tall through the hips, free arm out for balance."""
    values = pose(pelvis=(.000, -.030, high), pelvis_pitch=3, chest_pitch=lean, chest_yaw=9, head_pitch=4,
                  hand_L=(.460, -.330, 1.330 + high), hand_R=(-.430, -.120, 1.290 + high), elbows=WIDE)
    values.update(changes)
    return values


LOADED = pose(pelvis=(.0, .010, -.205), pelvis_pitch=6, chest_pitch=17, chest_yaw=-7, head_pitch=6, hand_L=(.370, -.060, 1.080),
              hand_R=(-.300, -.390, 1.150), elbows=WIDE)
TAKEOFF = pose(pelvis=(.0, -.060, -.045), pelvis_pitch=5, chest_pitch=12, chest_yaw=8, head_pitch=8, hand_L=(.340, -.480, 1.400),
               hand_R=(-.390, -.020, 1.220), elbows=WIDE)
LANDED = pose(pelvis=(.0, -.010, -.235), pelvis_pitch=8, chest_pitch=27, chest_yaw=6, head_pitch=-4, hand_L=(.420, -.260, 1.050),
              hand_R=(-.380, -.200, 1.060), elbows=WIDE)
OUT_OF_IT = run("L", 1.05, pelvis=(.0, -.050, -.180), pelvis_pitch=10, chest_pitch=27, chest_yaw=-12, head_pitch=-6, head_yaw=7)

# Over a man at his knees: one knee after the other and no higher than it has to be.
clip("HurdleLow", 40, {"Load": 2, "Off": 6, "Over": 16, "Land": 27}, travel(40, 6.0, [
    (0, over(RUN_R, chest_pitch=16)), (2, LOADED), (6, TAKEOFF), (16, _over(.115, 21)), (23, _over(.040, 20, chest_yaw=2)),
    (29, LANDED), (35, OUT_OF_IT), (40, over(RUN_R, chest_pitch=20)),
], left=[(-4, 6, .110, -.02), (37, 47, .150, .02)], right=[(-16, -8, -.150, .00), (27, 36, -.130, .08)],
    air_l={10: (.170, .380, .230, 62), 17: (.200, .230, .520, 66), 24: (.190, .260, .330, 52), 31: (.180, .150, .260, 34)},
    air_r={0: (-.170, .240, .200, 48), 6: (-.170, -.260, .480, 10), 14: (-.160, -.420, .560, -4), 21: (-.150, -.460, .280, -10)}))

# Over a man who is still half up: everything he has, both knees to his chest.
clip("HurdleHigh", 48, {"Load": 3, "Off": 7, "Over": 21, "Land": 35}, travel(48, 5.6, [
    (0, over(RUN_R, chest_pitch=16)), (3, over(LOADED, pelvis=(.0, .015, -.265))), (7, over(TAKEOFF, pelvis=(.0, -.060, -.030))),
    (14, _over(.190, 20)), (21, _over(.255, 30, hand_L=(.520, -.360, 1.500), hand_R=(-.500, -.200, 1.460))),
    (29, _over(.150, 22, chest_yaw=0)), (37, over(LANDED, pelvis=(.0, -.010, -.290), chest_pitch=31)), (43, OUT_OF_IT),
    (48, over(RUN_R, chest_pitch=20)),
], left=[(-4, 7, .100, -.02), (45, 55, .150, .02)], right=[(-16, -8, -.150, .00), (35, 44, -.120, .08)],
    air_l={12: (.170, .340, .340, 66), 21: (.210, -.020, .830, 40), 29: (.190, .200, .560, 46), 38: (.180, .160, .270, 36)},
    air_r={0: (-.170, .240, .200, 48), 7: (-.170, -.250, .560, 12), 16: (-.170, -.380, .900, 4), 24: (-.160, -.420, .740, -4),
           31: (-.140, -.360, .280, -8)}))

# A man coming in flat: no stride to it, both feet pulled up out of the way and put down again on the other side.
clip("HurdleDivingDefender", 42, {"Load": 2, "Off": 5, "Over": 15, "Land": 27}, travel(42, 5.0, [
    (0, over(RUN_R, chest_pitch=16)), (2, over(LOADED, pelvis=(.0, .015, -.250))), (6, over(TAKEOFF, pelvis=(.0, -.040, -.040))),
    (15, _over(.130, 32, head_pitch=14, hand_L=(.520, -.340, 1.260), hand_R=(-.520, -.280, 1.250))), (22, _over(.060, 24)),
    (30, over(LANDED, pelvis=(.0, .000, -.300), chest_pitch=33)), (36, OUT_OF_IT), (42, over(RUN_R, chest_pitch=20)),
], left=[(-4, 5, .130, -.02), (29, 39, .170, -.02)], right=[(-3, 4, -.150, .06), (27, 34, -.170, .10), (41, 51, -.150, .02)],
    air_l={10: (.190, .220, .380, 58), 16: (.210, .060, .660, 44), 23: (.190, -.080, .330, 14)},
    air_r={9: (-.190, .060, .420, 48), 15: (-.210, -.080, .690, 34), 22: (-.180, -.220, .330, 6)}))

# A body on the turf: hardly a jump, just the longest stride he owns.
clip("HurdleFallenPlayer", 36, {"Off": 5, "Over": 13, "Land": 22}, travel(36, 6.2, [
    (0, over(RUN_R, chest_pitch=17)), (3, over(LOADED, pelvis=(.0, .000, -.170))), (6, over(TAKEOFF, pelvis=(.0, -.050, -.060))),
    (13, _over(.030, 20, head_pitch=14)), (19, _over(-.030, 20, chest_yaw=0)), (25, over(LANDED, pelvis=(.0, -.020, -.205))),
    (30, OUT_OF_IT), (36, over(RUN_R, chest_pitch=19)),
], left=[(-4, 5, .110, -.02), (33, 43, .150, .02)], right=[(-16, -8, -.150, .00), (22, 31, -.130, .08)],
    air_l={10: (.170, .470, .190, 62), 17: (.180, .420, .300, 66), 26: (.180, .200, .300, 44)},
    air_r={0: (-.170, .220, .190, 46), 6: (-.170, -.280, .340, 8), 13: (-.150, -.540, .330, -8)}))

# He has him by the back foot: it is snatched out from under him and he lands running to catch up with himself.
clip("HurdlePartialContact", 58, {"Off": 6, "Clip": 15, "Land": 25, "Catch": 37}, travel(58, 4.8, [
    (0, over(RUN_R, chest_pitch=16)), (2, LOADED), (6, TAKEOFF), (13, _over(.100, 21)),
    (18, _over(.050, 40, pelvis_pitch=24, chest_bank=-9, hand_L=(.480, -.580, 1.120), hand_R=(-.420, -.420, 1.100))),
    (26, pose(pelvis=(.000, -.130, -.330), pelvis_pitch=33, chest_pitch=57, chest_bank=-6, head_pitch=14, hand_L=(.430, -.640, .600),
              hand_R=(-.380, -.480, .760), elbows=WIDE)),
    (37, pose(pelvis=(.000, -.110, -.290), pelvis_pitch=25, chest_pitch=45, chest_bank=5, head_pitch=8, hand_L=(.430, -.300, .860),
              hand_R=(-.360, -.340, .910), elbows=WIDE)),
    (47, over(OUT_OF_IT, pelvis=(.0, -.060, -.215), chest_pitch=33)), (58, over(RUN_R, chest_pitch=21)),
], left=[(-4, 6, .110, -.02), (34, 43, .190, .12), (52, 62, .150, .02)], right=[(-16, -8, -.150, .00), (24, 34, -.170, .12), (43, 52, -.170, .06)],
    air_l={10: (.170, .380, .230, 62), 15: (.190, .420, .400, 74), 20: (.200, .640, .340, 96), 27: (.190, .420, .200, 62)},
    air_r={0: (-.170, .240, .200, 48), 6: (-.170, -.260, .480, 10), 14: (-.160, -.400, .520, -4), 20: (-.160, -.380, .180, -4)}))

# Into his chest: the legs stop, the rest of him does not, and he comes down on whatever he can find.
clip("HurdleFailed", 60, {"Off": 6, "Hit": 11, "Down": 24, "Gather": 42}, travel(60, 2.4, [
    (0, over(RUN_R, chest_pitch=16)), (2, LOADED), (6, TAKEOFF),
    (12, _over(.050, 34, chest_yaw=-13, chest_bank=8, head_pitch=14, hand_L=(.400, -.620, 1.230), hand_R=(-.400, -.560, 1.160))),
    (24, pose(pelvis=(.010, -.060, -.420), pelvis_pitch=30, chest_pitch=52, chest_yaw=-10, chest_bank=7, head_pitch=14,
              hand_L=(.460, -.540, .480), hand_R=(-.400, -.440, .640), elbows=WIDE)),
    (36, pose(pelvis=(.000, -.080, -.350), pelvis_pitch=26, chest_pitch=46, head_pitch=8, hand_L=(.430, -.420, .700),
              hand_R=(-.360, -.360, .840), elbows=WIDE)),
    (48, over(OUT_OF_IT, pelvis=(.0, -.050, -.230), chest_pitch=34)), (60, over(RUN_R, chest_pitch=22)),
], left=[(-4, 6, .110, .00), (22, 36, .210, .10), (49, 64, .160, .04)], right=[(-16, -8, -.150, .00), (24, 28, -.200, .06), (34, 49, -.190, .10)],
    air_l={12: (.200, .330, .350, 70), 17: (.210, .180, .260, 44)},
    air_r={0: (-.170, .240, .200, 48), 6: (-.170, -.250, .470, 10), 12: (-.190, -.120, .520, 34), 18: (-.190, .040, .240, 24)}))

# --- Dives ----------------------------------------------------------------------------------------------------------

LAUNCH = pose(pelvis=(.012, -.043, -.200), pelvis_pitch=13, chest_pitch=32, foot_L=(.183, -.136, 0, 0), foot_R=(-.175, .200, 0, 24),
              hand_L=(.290, -.359, 1.106), hand_R=(-.193, -.330, 1.075), right_tuck=.68)
FLAT_BACK = dict(knee_pole=(0, -.44, -.90), foot_yaw=(5, -5))
DIVE = {"Launch": 10, "Reach": 17, "Land": 22, "Settle": 35}
BALL_OUT = ((-.12, -.10, -.98), (.10, -.30, -.95))


def _settled(**changes):
    values = ground_pose()
    values.update(changes)
    return values


# Flat on his front the ball is beside his ribs and not under them, with the forearm on the turf around it.
OVER_IT = dict(hand_R=(-.255, -.640, .125), right_tuck=0)
AROUND = ((.66, .05, .65), (-.80, -.30, .20))


# For the line: the ball goes as far as the arm does and stays there.
clip("DiveExtended", 36, DIVE, [
    (0, over(LAUNCH, pelvis=(.012, -.018, -.113), pelvis_pitch=4, chest_pitch=20, right_tuck=1)),
    (4, LAUNCH),
    (10, pose(pelvis=(.012, -.200, -.200), pelvis_pitch=37, chest_pitch=55, chest_yaw=10, head_pitch=14, knee_pole=(0, -.83, -.56),
              foot_L=(.166, .155, .236, 52), foot_R=(-.170, .438, .240, 72), hand_L=(.250, -.660, .980), hand_R=(-.130, -.920, 1.120),
              elbows=((.32, -.25, -.88), (-.40, -.40, -.75)), palms=BALL_OUT)),
    (17, pose(pelvis=(.013, -.350, -.440), pelvis_pitch=66, chest_pitch=76, chest_yaw=16, head_pitch=34, foot_L=(.142, .508, .261, 138),
              foot_R=(-.155, .555, .240, 146), hand_L=(.320, -.880, .540), hand_R=(-.110, -1.430, .690),
              elbows=((.62, -.18, -.68), (-.60, -.30, -.50)), palms=BALL_OUT, **FLAT_BACK)),
    (22, pose(pelvis=(.010, -.390, -.755), pelvis_pitch=79, chest_pitch=86, chest_yaw=14, head_pitch=58, foot_L=(.168, .490, .065, 161),
              foot_R=(-.170, .516, .054, 167), hand_L=(.370, -.960, .224), hand_R=(-.110, -1.470, .290),
              elbows=((.66, .05, .65), (-.70, -.10, .10)), palms=BALL_OUT, knee_pole=(0, -.21, -.98))),
    (36, _settled(chest_yaw=9, hand_R=(-.130, -1.440, .230), elbows=((.73, .15, .67), (-.70, -.10, .30)))),
])

# At the corner: he turns in the air and hangs the ball out toward the pylon while the rest of him goes by it.
clip("DivePylon", 36, DIVE, [
    (0, over(LAUNCH, pelvis=(.012, -.018, -.113), pelvis_pitch=4, chest_pitch=20, right_tuck=1)),
    (4, over(LAUNCH, chest_yaw=8, chest_bank=8)),
    (10, pose(pelvis=(.000, -.180, -.190), pelvis_pitch=33, pelvis_bank=10, chest_pitch=48, chest_bank=17, chest_yaw=20, head_pitch=12,
              head_yaw=-16, knee_pole=(0, -.83, -.56), foot_L=(.190, .190, .260, 56), foot_R=(-.150, .420, .200, 72),
              hand_L=(.360, -.480, 1.080), hand_R=(-.440, -.800, 1.060), elbows=((.60, .05, -.80), (-.60, -.30, -.70)), palms=BALL_OUT)),
    (17, pose(pelvis=(-.010, -.330, -.440), pelvis_pitch=60, pelvis_bank=18, chest_pitch=69, chest_bank=24, chest_yaw=22, head_pitch=30,
              head_yaw=-20, foot_L=(.170, .500, .330, 136), foot_R=(-.130, .560, .210, 146), hand_L=(.440, -.640, .740),
              hand_R=(-.600, -1.180, .600), elbows=((.70, .10, -.60), (-.70, -.30, -.30)), palms=BALL_OUT, **FLAT_BACK)),
    (22, pose(pelvis=(.000, -.370, -.750), pelvis_pitch=76, pelvis_bank=10, chest_pitch=83, chest_bank=12, chest_yaw=14, head_pitch=54,
              head_yaw=-20, foot_L=(.170, .490, .080, 161), foot_R=(-.170, .520, .050, 167), hand_L=(.420, -.880, .230),
              hand_R=(-.560, -1.270, .280), elbows=((.66, .05, .65), (-.80, -.10, .10)), palms=BALL_OUT, knee_pole=(0, -.21, -.98))),
    (36, _settled(hand_R=(-.540, -1.230, .230), elbows=((.73, .15, .67), (-.80, -.05, .30)))),
])

# Under them: no flight to speak of, the ball buried and a shoulder first.
clip("DiveLow", 34, {"Launch": 8, "Land": 16, "Settle": 33}, [
    (0, over(LAUNCH, pelvis=(.012, -.018, -.135), pelvis_pitch=8, chest_pitch=26, right_tuck=1)),
    (5, over(LAUNCH, pelvis=(.010, -.080, -.330), pelvis_pitch=28, chest_pitch=52, right_tuck=1, hand_L=(.110, -.520, .860))),
    (10, pose(pelvis=(.010, -.230, -.530), pelvis_pitch=54, chest_pitch=73, chest_yaw=11, head_pitch=26, foot_L=(.170, .300, .100, 74),
              foot_R=(-.170, .440, .140, 96), hand_L=(.060, -.780, .560), right_tuck=1, elbows=TIGHT, knee_pole=(0, -.60, -.75))),
    (16, pose(pelvis=(.010, -.350, -.790), pelvis_pitch=77, chest_pitch=86, chest_yaw=9, head_pitch=50, foot_L=(.170, .500, .070, 150),
              foot_R=(-.170, .530, .070, 160), hand_L=(.100, -.860, .240), elbows=AROUND, knee_pole=(0, -.21, -.98), **OVER_IT)),
    (34, _settled(hand_L=(.150, -.880, .210), elbows=AROUND, **OVER_IT)),
])

# Through somebody: the free shoulder turns in to take it and he lands half on his side with both arms round the ball.
clip("DiveThroughContact", 38, {"Launch": 9, "Hit": 12, "Land": 22, "Settle": 37}, [
    (0, over(LAUNCH, pelvis=(.012, -.018, -.113), pelvis_pitch=4, chest_pitch=20, right_tuck=1)),
    (5, over(LAUNCH, pelvis=(.010, -.070, -.235), chest_pitch=38, chest_yaw=-14, right_tuck=1)),
    (12, pose(pelvis=(.010, -.230, -.280), pelvis_pitch=42, chest_pitch=57, chest_yaw=-33, chest_bank=-9, head_pitch=12, head_yaw=9,
              foot_L=(.170, .260, .230, 66), foot_R=(-.170, .420, .200, 80), hand_L=(-.020, -.640, .990), right_tuck=1,
              elbows=((.80, -.25, -.50), (-.38, -.12, -.92)), knee_pole=(0, -.83, -.56))),
    (22, pose(pelvis=(.010, -.350, -.750), pelvis_pitch=74, pelvis_bank=-11, chest_pitch=82, chest_yaw=-24, chest_bank=-14, head_pitch=48,
              head_yaw=10, foot_L=(.170, .490, .060, 158), foot_R=(-.170, .520, .110, 164), hand_L=(.130, -.980, .290),
              elbows=AROUND, knee_pole=(0, -.21, -.98), **OVER_IT)),
    (38, _settled(chest_yaw=-9, hand_L=(.190, -.960, .215), elbows=AROUND, **OVER_IT)),
])

# Stopped before he has left: the knees buckle, the chest arrives late and well short.
clip("DiveFailed", 40, {"Launch": 5, "Stopped": 9, "Knees": 18, "Land": 29, "Settle": 39}, [
    (0, over(LAUNCH, pelvis=(.012, -.018, -.113), pelvis_pitch=4, chest_pitch=20, right_tuck=1)),
    (5, over(LAUNCH, right_tuck=1)),
    (9, pose(pelvis=(.010, .010, -.230), pelvis_pitch=6, chest_pitch=17, chest_yaw=-13, chest_bank=-6, head_pitch=-6, right_tuck=1,
             foot_L=(.183, .060, 0, 16), foot_R=(-.175, .280, .040, 42), hand_L=(.330, -.460, 1.140), elbows=WIDE)),
    (18, pose(pelvis=(.010, -.050, -.560), pelvis_pitch=28, chest_pitch=43, chest_bank=-5, head_pitch=14, right_tuck=1,
              foot_L=(.185, .400, .020, 86), foot_R=(-.180, .470, .020, 92), hand_L=(.340, -.560, .520), knee_pole=(0, -.95, -.30))),
    (29, pose(pelvis=(.010, -.280, -.770), pelvis_pitch=70, chest_pitch=80, head_pitch=44, foot_L=(.170, .520, .030, 140),
              foot_R=(-.170, .560, .030, 146), hand_L=(.330, -.880, .230), elbows=AROUND, knee_pole=(0, -.40, -.92), **OVER_IT)),
    (40, _settled(elbows=AROUND, **OVER_IT)),
])

# Up again with the ball still his: he pushes off the empty hand and never lets the other one help.
clip("DiveRecovery", 78, {"Push": 14, "Knee": 36, "Rise": 58, "Stand": 78}, [
    (0, _settled(elbows=AROUND, **OVER_IT)),
    (14, pose(pelvis=(.020, -.260, -.690), pelvis_pitch=64, chest_pitch=62, chest_bank=-5, head_pitch=34, right_tuck=1,
              foot_L=(.170, .540, .010, 150), foot_R=(-.170, .540, .010, 150), hand_L=(.360, -.880, .210), knee_pole=(0, -.45, -.90))),
    (26, pose(pelvis=(.030, -.120, -.560), pelvis_pitch=42, chest_pitch=50, chest_bank=-4, head_pitch=18, right_tuck=1,
              foot_L=(.180, .460, .010, 90), foot_R=(-.200, .160, .080, 40), hand_L=(.370, -.640, .230),
              knee_pole=((0, -.9, -.3), (0, -.9, .3)))),
    (38, pose(pelvis=(.010, -.150, -.470), pelvis_pitch=30, chest_pitch=38, head_pitch=8, right_tuck=1, foot_L=(.190, .330, 0, 78),
              foot_R=(-.200, -.200, 0, -2), foot_yaw=(6, -9), hand_L=(.330, -.520, .330), knee_pole=((0, -.8, -.3), (0, -.9, .4)))),
    (56, pose(pelvis=(.010, -.100, -.290), pelvis_pitch=16, chest_pitch=28, right_tuck=1, foot_L=(.200, .140, 0, 24),
              foot_R=(-.205, -.180, 0, 0), hand_L=(.260, -.340, .820), knee_pole=((0, -.9, 0), (0, -.9, .1)))),
    (78, pose(pelvis=(.010, -.010, -.130), chest_pitch=14, right_tuck=1, foot_L=(.200, -.040, 0, 0), foot_R=(-.200, .040, 0, 0),
              hand_L=(.200, -.200, 1.130))),
])

# The other half of a clip authored in animation.py.
CLIPS["CarrierDiveLeft"] = {"frames": 34, "loop": False, "phases": {"Launch": 10, "Reach": 17, "Land": 22, "Settle": 35}}
