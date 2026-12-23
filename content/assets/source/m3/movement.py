"""Running accents for the M3 library: get-off, stops, cuts, hip turns and the little lies a receiver tells.

These are played from the hips up over legs that are really stepping.  The client leans the body and puts the feet out
from under it for the acceleration the simulation commits (StrideModifier), so what is drawn here is only what a lean
cannot say: how the arms throw a turn, which shoulder goes first, where the eyes are, and when he sinks.

Naming: a base name goes to his right, off his left foot.  ``Left`` is the mirror image.
"""

from math import cos, radians, sin

from poses import pose
from tackles import clip

WIDE = ((.72, .20, -.66), (-.72, .20, -.66))


def over(base, **changes):
    return dict(base, **changes)


def run(lead, swing=1.0, **body):
    """A running trunk with the arms pumping from wherever its shoulders are: ``lead`` is the side whose hand is forward."""
    values = pose(**body)
    lean = radians(values["chest_pitch"])
    x, y, z = values["pelvis"]
    shoulder_y, shoulder_z = y - .47 * sin(lean), 1.021 + z + .47 * cos(lean)
    front = (.165, shoulder_y - .27 * swing, shoulder_z - .05)
    rear = (.300, shoulder_y + .17 * swing, shoulder_z - .33)
    ahead, behind = (.58, .10, -.81), (.44, .62, -.65)
    if lead == "L":
        return over(values, hand_L=front, hand_R=(-rear[0], *rear[1:]), elbows=(ahead, (-behind[0], *behind[1:])))
    return over(values, hand_L=rear, hand_R=(-front[0], *front[1:]), elbows=(behind, (-ahead[0], *ahead[1:])))


# Full stride, one arm through: the ends of every accent, so it comes out of the run and goes back into it.
RUN_R = run("R", pelvis=(.0, -.020, -.130), pelvis_pitch=6, chest_pitch=15, chest_yaw=9, head_yaw=-5)
RUN_L = run("L", pelvis=(.0, -.020, -.130), pelvis_pitch=6, chest_pitch=15, chest_yaw=-9, head_yaw=5)

# Off the line: the back foot is already pushing, so the left arm punches first and he stays under his own pads.
clip("RunRelease", 42, {"Punch": 7, "Drive": 17, "Rise": 30}, [
    (0, run("R", .5, pelvis=(.0, -.030, -.250), pelvis_pitch=12, chest_pitch=36, head_pitch=-10)),
    (7, run("L", 1.1, pelvis=(.0, -.080, -.240), pelvis_pitch=14, chest_pitch=39, chest_yaw=-14, head_pitch=-13, head_yaw=9)),
    (17, run("R", 1.1, pelvis=(.0, -.070, -.205), pelvis_pitch=12, chest_pitch=34, chest_yaw=14, head_pitch=-10, head_yaw=-9)),
    (28, run("L", pelvis=(.0, -.050, -.165), pelvis_pitch=9, chest_pitch=26, chest_yaw=-12, head_pitch=-6, head_yaw=7)),
    (42, over(RUN_R, chest_pitch=18)),
])

# Stopping: he sits into it and the arms go out to keep him over his feet.
clip("StopSink", 36, {"Brake": 6, "Sink": 16, "Set": 27}, [
    (0, RUN_L),
    (6, pose(pelvis=(.0, .020, -.185), pelvis_pitch=2, chest_pitch=11, head_pitch=-2,
             hand_L=(.310, -.400, 1.190), hand_R=(-.340, -.160, 1.120), elbows=WIDE)),
    (16, pose(pelvis=(.0, .040, -.235), pelvis_pitch=4, chest_pitch=17, chest_yaw=4, head_pitch=-5,
              hand_L=(.430, -.300, 1.110), hand_R=(-.420, -.280, 1.080), elbows=WIDE,
              palms=((-.20, -.50, -.84), (.20, -.50, -.84)))),
    (27, pose(pelvis=(.0, .020, -.210), pelvis_pitch=5, chest_pitch=18, head_pitch=-4,
              hand_L=(.300, -.350, 1.110), hand_R=(-.290, -.330, 1.100), elbows=WIDE)),
    (36, pose(pelvis=(.0, .010, -.170), pelvis_pitch=5, chest_pitch=16, head_pitch=-2,
              hand_L=(.240, -.330, 1.140), hand_R=(-.240, -.310, 1.130), elbows=WIDE)),
])

# A break he does not have to slow much for: outside arm across, inside elbow back, eyes there first.
clip("CutPlant", 27, {"Plant": 6, "Drive": 14}, [
    (0, RUN_R),
    (6, over(run("R", .7, pelvis=(.010, -.010, -.180), pelvis_pitch=6, pelvis_yaw=3, chest_pitch=17, chest_yaw=5, chest_bank=2,
                 head_yaw=-22, head_pitch=-3), hand_L=(.370, -.150, 1.110))),
    (14, over(run("L", pelvis=(-.015, -.030, -.175), pelvis_pitch=8, pelvis_yaw=-10, chest_pitch=19, chest_yaw=-20, chest_bank=4,
                  head_yaw=-14, head_pitch=-4), hand_L=(.020, -.500, 1.260))),
    (27, over(RUN_R, chest_pitch=16)),
])

# Sixty to a hundred degrees: gather over the outside foot, hips round, shoulders after them, then out of it low.
clip("CutSharp", 36, {"Gather": 5, "Plant": 11, "Drive": 20}, [
    (0, RUN_R),
    (5, pose(pelvis=(.015, .010, -.195), pelvis_pitch=4, chest_pitch=16, chest_yaw=10, head_yaw=-16, head_pitch=-2,
             hand_L=(.340, -.260, 1.130), hand_R=(-.250, -.380, 1.170), elbows=WIDE)),
    (11, pose(pelvis=(.025, .010, -.245), pelvis_pitch=5, pelvis_yaw=-4, pelvis_bank=3, chest_pitch=22, chest_yaw=9,
              chest_bank=2, head_yaw=-34, head_pitch=-6, hand_L=(.440, -.200, 1.100), hand_R=(-.260, -.390, 1.110),
              elbows=((.84, .20, -.50), (-.66, .15, -.74)))),
    (20, over(run("L", 1.1, pelvis=(-.020, -.040, -.225), pelvis_pitch=10, pelvis_yaw=-18, pelvis_bank=3, chest_pitch=27,
                  chest_yaw=-24, chest_bank=5, head_yaw=-16, head_pitch=-8), hand_L=(.010, -.560, 1.220))),
    (28, run("R", pelvis=(-.010, -.050, -.180), pelvis_pitch=10, pelvis_yaw=-7, chest_pitch=25, chest_yaw=11, head_yaw=-9,
             head_pitch=-6)),
    (36, over(RUN_L, chest_pitch=19)),
])

# Back the way he came: two or three braking steps, all the way down, and the head has already gone.
clip("CutReturn", 50, {"Brake": 7, "Bottom": 19, "Turn": 28, "Drive": 37}, [
    (0, RUN_R),
    (7, pose(pelvis=(.010, .030, -.205), pelvis_pitch=1, chest_pitch=12, chest_yaw=5, head_pitch=-2,
             hand_L=(.390, -.340, 1.170), hand_R=(-.350, -.200, 1.100), elbows=WIDE)),
    (19, pose(pelvis=(.030, .035, -.290), pelvis_pitch=6, pelvis_yaw=-6, pelvis_bank=3, chest_pitch=25, chest_yaw=8,
              chest_bank=3, head_yaw=-42, head_pitch=-8, hand_L=(.470, -.250, 1.030), hand_R=(-.330, -.350, 1.040),
              elbows=WIDE, palms=((-.20, -.40, -.89), (.20, -.50, -.84)))),
    (28, over(run("L", pelvis=(-.010, -.020, -.270), pelvis_pitch=10, pelvis_yaw=-26, pelvis_bank=4, chest_pitch=29,
                  chest_yaw=-32, chest_bank=5, head_yaw=-24, head_pitch=-9), hand_L=(.050, -.530, 1.150))),
    (38, run("R", 1.1, pelvis=(-.010, -.070, -.215), pelvis_pitch=12, pelvis_yaw=-8, chest_pitch=31, chest_yaw=13, head_yaw=-9,
             head_pitch=-9)),
    (50, over(RUN_L, chest_pitch=20)),
])

# Turning round on the spot, or close to it: elbows in, chin over the shoulder, and out.
clip("Pivot", 38, {"Load": 6, "Round": 17, "Out": 28}, [
    (0, pose(pelvis=(.0, .0, -.150), chest_pitch=15, hand_L=(.250, -.260, 1.120), hand_R=(-.250, -.240, 1.120), elbows=WIDE)),
    (6, pose(pelvis=(.025, .010, -.220), pelvis_pitch=4, chest_pitch=19, chest_yaw=16, head_yaw=-32, head_pitch=-4,
             hand_L=(.330, -.230, 1.110), hand_R=(-.120, -.370, 1.170), elbows=((.80, .20, -.56), (-.64, -.05, -.76)))),
    (17, over(run("L", .7, pelvis=(-.010, -.010, -.235), pelvis_pitch=7, pelvis_yaw=-20, chest_pitch=21, chest_yaw=-30,
                  chest_bank=3, head_yaw=-26, head_pitch=-4), hand_L=(.080, -.430, 1.150))),
    (28, run("R", pelvis=(.0, -.050, -.190), pelvis_pitch=11, pelvis_yaw=-6, chest_pitch=27, chest_yaw=11, head_yaw=-7,
             head_pitch=-7)),
    (38, over(RUN_L, chest_pitch=18)),
])

# Out of a backpedal into a run to his right: sink, throw the right elbow, hips round first, eyes stay on the ball.
clip("HipOpen", 35, {"Sink": 5, "Open": 13, "Run": 23}, [
    (0, pose(pelvis=(.0, -.010, -.190), pelvis_pitch=7, chest_pitch=21, head_pitch=-6,
             hand_L=(.250, -.360, 1.120), hand_R=(-.250, -.350, 1.120), elbows=WIDE)),
    (5, pose(pelvis=(.015, .0, -.245), pelvis_pitch=7, pelvis_yaw=-6, chest_pitch=22, chest_yaw=4, head_yaw=4, head_pitch=-6,
             hand_L=(.270, -.370, 1.100), hand_R=(-.270, -.310, 1.110), elbows=WIDE)),
    (13, over(run("L", pelvis=(-.010, -.010, -.225), pelvis_pitch=7, pelvis_yaw=-28, chest_pitch=19, chest_yaw=-19, chest_bank=4,
                  head_yaw=26, head_pitch=-4), hand_R=(-.450, .000, 1.120))),
    (23, run("R", pelvis=(.0, -.030, -.170), pelvis_pitch=8, pelvis_yaw=-12, chest_pitch=19, chest_yaw=8, head_yaw=20,
             head_pitch=-3)),
    (35, RUN_L),
])

# Reading it and coming downhill: the back foot sticks in the ground and he goes from low to lower.
clip("BreakForward", 38, {"Plant": 6, "Fire": 13, "Close": 26}, [
    (0, pose(pelvis=(.0, .010, -.200), pelvis_pitch=6, chest_pitch=20, head_pitch=-5,
             hand_L=(.260, -.350, 1.110), hand_R=(-.260, -.330, 1.100), elbows=WIDE)),
    (6, run("R", .7, pelvis=(.0, .020, -.255), pelvis_pitch=8, chest_pitch=28, chest_yaw=9, head_pitch=-10, head_yaw=-5)),
    (13, run("L", 1.1, pelvis=(.0, -.080, -.230), pelvis_pitch=14, chest_pitch=37, chest_yaw=-13, head_pitch=-13, head_yaw=8)),
    (25, run("R", pelvis=(.0, -.060, -.180), pelvis_pitch=11, chest_pitch=27, chest_yaw=12, head_pitch=-8, head_yaw=-8)),
    (38, over(RUN_L, chest_pitch=18)),
])

# Selling one side before breaking to the other: shoulder and helmet to his right, nothing below the waist believes it.
clip("RouteNod", 24, {"Sell": 9}, [
    (0, RUN_L),
    (9, run("L", .5, pelvis=(-.015, -.010, -.155), pelvis_pitch=6, pelvis_yaw=-5, chest_pitch=17, chest_yaw=-15, chest_bank=9,
            head_yaw=-21, head_bank=6, head_pitch=-2)),
    (24, RUN_R),
])
