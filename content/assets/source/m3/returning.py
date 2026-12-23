"""Kick returners: watching a kick down, calling it, taking it out of the air or off the turf, and leaving it alone.

The postures are held or looped while he waits; FootworkModifier takes his small steps for him.  Everything else is played
from the hips up over whatever his legs are doing.  A catch has the ball in his hands on its ``Catch`` frame, the same as
receiving.py: the client starts it that much before the tick the simulation gives him the ball.

A kick comes down on him rather than at him, so his palms are up, his elbows are in and it is his body that gives with it.

Naming: a base name works to his right, ``Left`` is the mirror image.
"""

from math import pi, sin

from moves import clip
from movement import RUN_L, RUN_R
from poses import pose

C = 22
WIDE = ((.72, .20, -.66), (-.72, .20, -.66))
IN = ((.40, .16, -.90), (-.40, .16, -.90))
OUT = ((.66, -.06, -.70), (-.66, -.06, -.70))
# Palms up, little fingers together.
BASKET = ((-.22, -.16, .96), (.22, -.16, .96))
FACE = ((-.22, -.95, .20), (.22, -.95, .20))
SCOOP = ((-.15, -.45, .88), (.15, -.45, .88))
HOLD = ((-.92, -.18, -.35), (.90, -.22, -.38))
EASY = ((-.70, -.30, -.60), (.70, -.30, -.60))
DOWNWARD = ((-.10, -.35, -.93), (.10, -.35, -.93))


def over(base, **changes):
    return dict(base, **changes)


def alive(base, frames, sway=.012, dip=.012, look=3.0, arms=.010, beats=2, count=8):
    """Never quite still: weight from foot to foot, hands floating, eyes on the ball."""
    keys = []
    for i in range(count + 1):
        slow, fast = sin(2 * pi * i / count), sin(2 * pi * beats * i / count + .5)
        x, y, z = base["pelvis"]
        left, right = base["hand_L"], base["hand_R"]
        keys.append((round(frames * i / count), over(
            base, pelvis=(x + sway * slow, y, z + dip * fast), pelvis_bank=base["pelvis_bank"] + 1.4 * slow,
            chest_yaw=base["chest_yaw"] + 2.2 * slow, chest_bank=base["chest_bank"] - 1.0 * slow,
            head_yaw=base["head_yaw"] + look * sin(2 * pi * i / count + 1.2),
            hand_L=(left[0] + .4 * sway * slow, left[1], left[2] + arms * fast),
            hand_R=(right[0] + .4 * sway * slow, right[1], right[2] - arms * fast))))
    keys[-1] = (frames, keys[0][1])
    return keys


# --- Watching it --------------------------------------------------------------------------------------------------

# Long before it is there: loose in the knees, arms hanging, bouncing on his toes.
READY = pose(pelvis=(.0, .005, -.150), pelvis_pitch=4, chest_pitch=12, head_pitch=-14, hand_L=(.255, -.270, .965), hand_R=(-.255, -.270, .960),
             elbows=IN, palms=EASY, foot_L=(.215, -.030, 0, 0), foot_R=(-.215, .040, 0, 4), foot_yaw=(10, -10))
# Found it: chin up, chest open, elbows starting to come in.
HIGH = pose(pelvis=(.0, .020, -.160), pelvis_pitch=1, chest_pitch=2, head_pitch=-34, hand_L=(.250, -.330, 1.130), hand_R=(-.250, -.330, 1.125),
            elbows=OUT, palms=((-.60, -.55, .20), (.60, -.55, .20)), foot_L=(.215, -.030, 0, 0), foot_R=(-.215, .040, 0, 4), foot_yaw=(10, -10))
# It is drifting over his right shoulder.
RIGHT = over(HIGH, pelvis_yaw=-12, chest_yaw=-26, chest_bank=2, head_yaw=-46, head_pitch=-30, hand_L=(.120, -.390, 1.150), hand_R=(-.360, -.200, 1.110))
# Over his head: hips open, running back and to the side without taking his eyes off it.
BACK = over(HIGH, pelvis=(.0, .030, -.175), pelvis_yaw=-24, chest_yaw=-32, chest_pitch=4, head_yaw=-14, head_pitch=-36, hand_L=(.180, -.330, 1.150),
            hand_R=(-.340, .020, 1.080), elbows=WIDE)
# Sideways under it, low and square.
SIDE = over(HIGH, pelvis=(-.015, .010, -.205), pelvis_pitch=5, pelvis_bank=-2, chest_pitch=9, chest_bank=3, hand_L=(.330, -.330, 1.110),
            hand_R=(-.350, -.310, 1.090), elbows=WIDE)
# There: weight down, elbows on his ribs, forearms making the basket.
SETTLE = pose(pelvis=(.0, .010, -.205), pelvis_pitch=5, chest_pitch=9, head_pitch=-36, hand_L=(.165, -.390, 1.170), hand_R=(-.165, -.390, 1.165),
              elbows=IN, palms=((-.45, -.40, .75), (.45, -.40, .75)), foot_L=(.235, -.050, 0, 0), foot_R=(-.235, .050, 0, 3), foot_yaw=(12, -12))

clip("ReturnerReady", 78, {"Set": 1}, alive(READY, 78, sway=.016, dip=.020, arms=.016), loop=True, left=False)
clip("ReturnerTrackHigh", 84, {"Set": 1}, alive(HIGH, 84), loop=True, left=False)
clip("ReturnerTrackRight", 84, {"Set": 1}, alive(RIGHT, 84), loop=True, left_name="ReturnerTrackLeft")
clip("ReturnerRetreat", 44, {"Set": 1}, alive(BACK, 44, sway=.022, dip=.020, arms=.030, beats=2), loop=True)
clip("ReturnerShuffleRight", 40, {"Set": 1}, alive(SIDE, 40, sway=.010, dip=.024, arms=.014, beats=2), loop=True, left_name="ReturnerShuffleLeft")
clip("ReturnerSettle", 56, {"Set": 1}, alive(SETTLE, 56, sway=.010, dip=.014, arms=.012, look=1.5), loop=True, left=False)
# Got his hand up and has nothing else to do but catch it: taller, quieter.
clip("ReturnFairCatchSettle", 60, {"Set": 1}, alive(over(SETTLE, pelvis=(.0, .010, -.165), chest_pitch=5), 60, sway=.008, dip=.010, look=1.5), loop=True, left=False)
# It is on the ground and he may not touch it: hands and feet a long way from it, ready to jump either way.
CLEAR = pose(pelvis=(.0, .050, -.215), pelvis_pitch=6, chest_pitch=20, head_pitch=22, hand_L=(.460, -.200, 1.130), hand_R=(-.460, -.180, 1.120), elbows=WIDE,
             palms=DOWNWARD, foot_L=(.250, -.020, 0, 0), foot_R=(-.250, .050, 0, 5), foot_yaw=(14, -14))
clip("ReturnerAvoidBall", 46, {"Set": 1}, alive(CLEAR, 46, sway=.024, dip=.022, arms=.020), loop=True, left=False)

# Mine, mine: both arms sweep the others off it while he looks at nothing but the ball.
clip("ReturnerCallOff", 50, {"Sweep": 12, "Back": 38}, [
    (0, HIGH),
    (7, over(HIGH, pelvis=(.0, .015, -.175), hand_L=(.060, -.400, 1.220), hand_R=(-.060, -.420, 1.190), palms=DOWNWARD)),
    (14, over(HIGH, pelvis=(.0, .010, -.180), chest_pitch=6, hand_L=(.560, -.260, 1.190), hand_R=(-.560, -.250, 1.180), elbows=WIDE, palms=DOWNWARD)),
    (22, over(HIGH, pelvis=(.0, .015, -.175), hand_L=(.120, -.410, 1.170), hand_R=(-.120, -.420, 1.150), palms=DOWNWARD)),
    (30, over(HIGH, pelvis=(.0, .010, -.180), chest_pitch=6, hand_L=(.560, -.240, 1.150), hand_R=(-.560, -.240, 1.140), elbows=WIDE, palms=DOWNWARD)),
    (50, SETTLE)], left=False)

# --- Taking it ----------------------------------------------------------------------------------------------------


def take(name, ready, hands, give, secure, start=SETTLE, frames=52, run=False, left=False, early=14, left_name=None, **marks):
    """Presents his hands late, has it on Catch, gives with it over eight frames, and has it put away by twenty."""
    a, b = (RUN_R, RUN_L) if run else (pose(chest_pitch=15), pose(chest_pitch=17, pelvis=(.0, -.030, -.130)))
    clip(name, frames, {"Show": early, "Catch": C, **marks, "Tucked": C + 20}, [
        (0, start),
        (early, over(start, **ready)),
        (C - 2, over(start, **hands)),
        (C + 1, over(start, **hands)),
        (C + 8, over(start, **give)),
        (C + 20, over(a, **{**dict(right_tuck=1.0, hand_R=(-.170, -.300, 1.120), hand_L=(.080, -.300, 1.130), palms=HOLD), **secure})),
        (frames, over(b, right_tuck=1.0, hand_R=(-.170, -.300, 1.120)))], left=left, left_name=left_name)


# Into his arms: forearms under it, elbows together, then he folds over it.
take("ReturnCatchBasket",
     dict(hand_L=(.135, -.400, 1.190), hand_R=(-.135, -.400, 1.185), palms=BASKET),
     dict(pelvis=(.0, .005, -.215), chest_pitch=8, head_pitch=-16, hand_L=(.100, -.370, 1.125), hand_R=(-.100, -.375, 1.115), palms=BASKET),
     dict(pelvis=(.0, .015, -.285), pelvis_pitch=11, chest_pitch=26, head_pitch=22, hand_L=(.075, -.290, 1.000), hand_R=(-.090, -.300, .965),
          palms=((-.50, .30, .80), (.45, -.10, .88))),
     dict(chest_pitch=21, pelvis=(.0, -.010, -.180), head_pitch=6))
# With his hands, out in front of his numbers.
take("ReturnCatchChest",
     dict(hand_L=(.120, -.460, 1.330), hand_R=(-.120, -.460, 1.330), palms=((-.30, -.70, .64), (.30, -.70, .64))),
     dict(pelvis=(.0, .000, -.190), chest_pitch=7, head_pitch=-10, hand_L=(.085, -.480, 1.300), hand_R=(-.085, -.480, 1.300),
          palms=((-.30, -.62, .72), (.30, -.62, .72))),
     dict(pelvis=(.0, .010, -.240), pelvis_pitch=8, chest_pitch=20, head_pitch=16, hand_L=(.080, -.330, 1.140), hand_R=(-.090, -.320, 1.105),
          palms=((-.60, .10, .70), (.60, -.30, .70))),
     dict(chest_pitch=19, pelvis=(.0, -.010, -.160), head_pitch=2))
# Higher than he wanted it: up on his toes, thumbs together, and it is pulled down to him.
take("ReturnCatchHigh",
     dict(pelvis=(.0, .010, -.140), chest_pitch=0, head_pitch=-40, hand_L=(.140, -.330, 1.680), hand_R=(-.140, -.330, 1.680), elbows=OUT, palms=FACE),
     dict(pelvis=(.0, .000, -.060), pelvis_pitch=0, chest_pitch=-3, head_pitch=-34, hand_L=(.090, -.350, 1.900), hand_R=(-.090, -.350, 1.900),
          elbows=((.80, -.30, .30), (-.80, -.30, .30)), palms=FACE, foot_L=(.215, -.030, 0, 18), foot_R=(-.215, .040, 0, 24)),
     dict(pelvis=(.0, .010, -.190), chest_pitch=12, head_pitch=6, hand_L=(.090, -.330, 1.350), hand_R=(-.100, -.330, 1.310), elbows=IN, palms=FACE),
     dict(chest_pitch=18, pelvis=(.0, -.010, -.150)))
# Short of him: down with his knees, hands under it, eyes all the way into them.
take("ReturnCatchLow",
     dict(pelvis=(.0, -.020, -.290), pelvis_pitch=16, chest_pitch=33, head_pitch=4, hand_L=(.140, -.560, .860), hand_R=(-.140, -.560, .860), elbows=OUT, palms=SCOOP),
     dict(pelvis=(.0, -.040, -.390), pelvis_pitch=24, chest_pitch=49, head_pitch=18, hand_L=(.080, -.640, .640), hand_R=(-.080, -.645, .635), elbows=OUT, palms=SCOOP),
     dict(pelvis=(.0, -.040, -.350), pelvis_pitch=20, chest_pitch=46, head_pitch=26, hand_L=(.080, -.460, .820), hand_R=(-.100, -.450, .790), elbows=IN, palms=SCOOP),
     dict(chest_pitch=29, pelvis=(.0, -.040, -.230), pelvis_pitch=12, head_pitch=-6), frames=56)
# Timed so that he is already going forward: he runs through it and it changes nothing about his stride.
take("ReturnCatchRunning",
     dict(chest_pitch=10, head_pitch=-26, hand_L=(.135, -.440, 1.180), hand_R=(-.135, -.440, 1.175), elbows=IN, palms=BASKET),
     dict(pelvis=(.0, -.020, -.150), pelvis_pitch=7, chest_pitch=14, chest_yaw=-4, head_pitch=-4, hand_L=(.095, -.430, 1.130), hand_R=(-.100, -.430, 1.120), elbows=IN, palms=BASKET),
     dict(pelvis=(.0, -.030, -.175), pelvis_pitch=11, chest_pitch=25, chest_yaw=3, head_pitch=14, hand_L=(.075, -.330, 1.040), hand_R=(-.100, -.320, 1.000), elbows=IN,
          palms=((-.50, .30, .80), (.45, -.10, .88))),
     dict(chest_pitch=20, head_pitch=-2), start=over(RUN_R, chest_pitch=9, head_pitch=-26), run=True, frames=50)
# Turned and going back for it: it drops in over his right shoulder.
take("ReturnCatchOverShoulder",
     dict(chest_yaw=-22, head_yaw=-50, head_pitch=-24, hand_L=(-.010, -.360, 1.300), hand_R=(-.330, -.330, 1.300), elbows=IN, palms=BASKET),
     dict(pelvis=(.0, -.020, -.150), pelvis_yaw=-5, chest_yaw=-26, chest_pitch=12, chest_bank=-3, head_yaw=-42, head_pitch=-8, hand_L=(-.080, -.440, 1.230),
          hand_R=(-.250, -.420, 1.220), elbows=IN, palms=BASKET),
     dict(chest_yaw=-12, chest_pitch=21, head_yaw=-14, head_pitch=12, hand_L=(.000, -.320, 1.120), hand_R=(-.190, -.290, 1.080), elbows=IN, palms=BASKET),
     dict(chest_pitch=19), start=over(RUN_L, chest_yaw=-14, head_yaw=-44, head_pitch=-24), run=True, left=True)
# Off to one side of him: the shoulders go over there and the hips stay under him.
take("ReturnCatchLateralRight",
     dict(chest_yaw=-20, chest_bank=5, head_yaw=-34, hand_L=(-.080, -.400, 1.190), hand_R=(-.360, -.330, 1.200), elbows=IN, palms=BASKET),
     dict(pelvis=(-.050, .005, -.225), pelvis_bank=-4, chest_yaw=-32, chest_bank=9, chest_pitch=12, head_yaw=-36, head_pitch=-8, hand_L=(-.270, -.390, 1.100),
          hand_R=(-.440, -.270, 1.110), elbows=IN, palms=BASKET),
     dict(pelvis=(-.030, .010, -.270), chest_yaw=-18, chest_bank=5, chest_pitch=24, head_yaw=-14, head_pitch=18, hand_L=(-.080, -.330, .980), hand_R=(-.240, -.250, .960),
          elbows=IN, palms=((-.50, .30, .80), (.45, -.10, .88))),
     dict(chest_pitch=20, pelvis=(.0, -.010, -.170)), left=True, left_name="ReturnCatchLateralLeft")

# Off the turf, still going: hips down first, inside hand behind it, up through it.
clip("ReturnScoopGround", 58, {"Show": 10, "Catch": C, "Up": C + 14, "Tucked": C + 24}, [
    (0, over(RUN_R, head_pitch=14)),
    (10, over(RUN_L, pelvis=(.0, -.010, -.330), pelvis_pitch=20, chest_pitch=46, head_pitch=26, hand_L=(.190, -.520, .620), hand_R=(-.170, -.540, .600), elbows=OUT, palms=SCOOP)),
    (C - 2, over(RUN_R, pelvis=(.0, -.020, -.520), pelvis_pitch=36, chest_pitch=74, chest_yaw=-6, head_pitch=40, hand_L=(.085, -.600, .200), hand_R=(-.095, -.590, .165),
                 elbows=OUT, palms=SCOOP)),
    (C + 2, over(RUN_R, pelvis=(.0, -.020, -.510), pelvis_pitch=36, chest_pitch=72, chest_yaw=-6, head_pitch=40, hand_L=(.080, -.570, .235), hand_R=(-.095, -.550, .200),
                 elbows=OUT, palms=SCOOP)),
    (C + 11, over(RUN_L, pelvis=(.0, -.040, -.330), pelvis_pitch=26, chest_pitch=52, head_pitch=14, hand_L=(.075, -.440, .760), hand_R=(-.120, -.420, .720), elbows=IN,
                  palms=((-.50, .30, .80), (.45, -.10, .88)))),
    (C + 24, over(RUN_R, pelvis=(.0, -.050, -.190), pelvis_pitch=13, chest_pitch=31, head_pitch=-8, right_tuck=1.0, hand_R=(-.170, -.300, 1.120), hand_L=(.070, -.310, 1.110), palms=HOLD)),
    (58, over(RUN_L, right_tuck=1.0, hand_R=(-.170, -.300, 1.120)))], left=False)
# A bounce that comes up at him: hands were on the way down and have to come back for it.
clip("ReturnCatchBounce", 58, {"Show": 9, "Catch": C, "Tucked": C + 24}, [
    (0, over(RUN_R, chest_pitch=20, head_pitch=16)),
    (9, over(RUN_L, pelvis=(.0, .010, -.300), pelvis_pitch=16, chest_pitch=36, head_pitch=22, hand_L=(.210, -.500, .700), hand_R=(-.210, -.500, .690), elbows=OUT, palms=SCOOP)),
    (C - 2, over(RUN_R, pelvis=(.0, .010, -.280), pelvis_pitch=13, chest_pitch=31, chest_yaw=-8, head_pitch=14, hand_L=(.095, -.480, .830), hand_R=(-.120, -.460, .800), elbows=OUT,
                 palms=((-.45, -.75, .45), (.35, -.45, .82)))),
    (C + 2, over(RUN_R, pelvis=(.0, .010, -.285), pelvis_pitch=13, chest_pitch=32, chest_yaw=-8, head_pitch=18, hand_L=(.090, -.440, .840), hand_R=(-.115, -.420, .800), elbows=OUT,
                 palms=((-.45, -.75, .45), (.35, -.45, .82)))),
    (C + 11, over(RUN_L, pelvis=(.0, -.010, -.240), pelvis_pitch=14, chest_pitch=34, head_pitch=14, hand_L=(.070, -.310, 1.000), hand_R=(-.100, -.310, .960), elbows=IN,
                  palms=((-.50, .30, .80), (.45, -.10, .88)))),
    (C + 24, over(RUN_R, chest_pitch=24, right_tuck=1.0, hand_R=(-.170, -.300, 1.120), hand_L=(.070, -.310, 1.110), palms=HOLD)),
    (58, over(RUN_L, right_tuck=1.0, hand_R=(-.170, -.300, 1.120)))], left=False)
# It hits his arms and goes through them: he claps shut on nothing, grabs again, and then has to find it.
clip("ReturnCatchMuff", 62, {"Show": 14, "Catch": C, "Clap": C + 4, "Grab": C + 12, "Look": C + 22}, [
    (0, SETTLE),
    (14, over(SETTLE, hand_L=(.135, -.400, 1.190), hand_R=(-.135, -.400, 1.185), palms=BASKET)),
    (C, over(SETTLE, pelvis=(.0, .005, -.215), chest_pitch=8, head_pitch=-12, hand_L=(.120, -.360, 1.125), hand_R=(-.120, -.365, 1.110), palms=BASKET)),
    (C + 4, over(SETTLE, pelvis=(.0, .040, -.225), chest_pitch=4, head_pitch=8, hand_L=(.150, -.300, 1.180), hand_R=(-.060, -.300, 1.090), palms=((-.80, -.20, .50), (.80, -.10, .55)))),
    (C + 12, over(SETTLE, pelvis=(.0, -.020, -.300), pelvis_pitch=16, chest_pitch=36, head_pitch=30, hand_L=(.170, -.560, .960), hand_R=(-.190, -.580, .860), elbows=OUT, palms=DOWNWARD)),
    (C + 24, over(SETTLE, pelvis=(.0, -.030, -.330), pelvis_pitch=20, chest_pitch=42, chest_yaw=-8, head_yaw=-16, head_pitch=34, hand_L=(.250, -.560, .800), hand_R=(-.270, -.540, .780),
                  elbows=OUT, palms=SCOOP)),
    (62, over(RUN_L, chest_pitch=30, pelvis=(.0, -.040, -.210), pelvis_pitch=12, head_pitch=14))], left=False)
# He has it but has not carried it yet: both arms round it while he finds out where to go.
clip("ReturnSecureBall", 40, {"Covered": 6, "Tucked": 28}, [
    (0, over(RUN_R, pelvis=(.0, -.020, -.250), pelvis_pitch=14, chest_pitch=33, head_pitch=6, hand_L=(.055, -.320, 1.020), hand_R=(-.090, -.310, .980), elbows=IN, palms=((-.50, .30, .80), (.45, -.10, .88)))),
    (9, over(RUN_L, pelvis=(.0, -.020, -.210), pelvis_pitch=11, chest_pitch=27, chest_yaw=6, head_yaw=18, head_pitch=-6, hand_L=(-.050, -.300, 1.160), hand_R=(-.140, -.270, 1.060), elbows=IN, palms=HOLD)),
    (18, over(RUN_R, pelvis=(.0, -.020, -.185), pelvis_pitch=9, chest_pitch=23, chest_yaw=-6, head_yaw=-20, head_pitch=-8, hand_L=(-.050, -.300, 1.170), hand_R=(-.150, -.280, 1.080), elbows=IN, palms=HOLD)),
    (28, over(RUN_L, chest_pitch=20, right_tuck=1.0, hand_R=(-.170, -.300, 1.120), hand_L=(.080, -.320, 1.140), palms=HOLD)),
    (40, over(RUN_R, right_tuck=1.0, hand_R=(-.170, -.300, 1.120)))], left=False)

# --- Fair catches and leaving it alone ----------------------------------------------------------------------------


def wave(at, across, height=2.060):
    """His right arm straight up over the helmet and going side to side; the left stays where it can catch."""
    return (at, over(SETTLE, pelvis=(.004 - .1 * across * .1, .010, -.170), chest_pitch=3, chest_bank=-4 - across * 8, chest_yaw=4, head_pitch=-34,
                     hand_L=(.170, -.380, 1.150), hand_R=(-.200 + across, -.110, height), elbows=((.40, .16, -.90), (-.92, .20, .34)),
                     palms=((-.45, -.40, .75), (.05, -.98, .10))))


clip("ReturnFairCatchSignalRight", 74, {"Up": 9, "Down": 62}, [
    (0, HIGH), (5, over(SETTLE, chest_bank=-2, hand_R=(-.330, -.260, 1.640), elbows=((.40, .16, -.90), (-.90, .10, -.10)), palms=((-.45, -.40, .75), (.05, -.98, .10)))),
    wave(10, -.180), wave(18, .170), wave(26, -.190), wave(34, .170), wave(42, -.190), wave(50, .120),
    (58, over(SETTLE, chest_bank=-1, hand_R=(-.300, -.330, 1.560), elbows=((.40, .16, -.90), (-.85, .05, -.40)), palms=((-.45, -.40, .75), (.20, -.90, .30)))),
    (74, SETTLE)], left_name="ReturnFairCatchSignalLeft")
# Nobody may hit him: he can take all the time he wants over it.
take("ReturnFairCatchReceive",
     dict(pelvis=(.0, .010, -.175), hand_L=(.135, -.390, 1.200), hand_R=(-.135, -.390, 1.195), palms=BASKET),
     dict(pelvis=(.0, .005, -.180), chest_pitch=5, head_pitch=-14, hand_L=(.100, -.360, 1.130), hand_R=(-.100, -.365, 1.120), palms=BASKET),
     dict(pelvis=(.0, .015, -.250), pelvis_pitch=8, chest_pitch=21, head_pitch=24, hand_L=(.070, -.270, 1.010), hand_R=(-.090, -.280, .970), palms=((-.50, .30, .80), (.45, -.10, .88))),
     dict(chest_pitch=13, pelvis=(.0, .000, -.135), head_pitch=0), frames=58)
# The whistle has gone: he stands up with it and lets his breath out.
clip("ReturnFairCatchRecovery", 80, {"Stand": 16, "Show": 34}, [
    (0, pose(chest_pitch=15, right_tuck=1.0, hand_R=(-.170, -.300, 1.120), hand_L=(.070, -.310, 1.110), palms=HOLD)),
    (16, pose(pelvis=(.0, .010, -.090), chest_pitch=6, head_pitch=-4, head_yaw=14, right_tuck=1.0, hand_R=(-.170, -.300, 1.120), hand_L=(.220, -.200, 1.010), elbows=IN, palms=EASY)),
    (36, pose(pelvis=(.010, .010, -.085), chest_pitch=4, chest_yaw=6, head_yaw=30, right_tuck=1.0, hand_R=(-.180, -.290, 1.100), hand_L=(.290, -.060, .900), elbows=WIDE, palms=EASY)),
    (58, pose(pelvis=(-.010, .010, -.090), chest_pitch=6, chest_yaw=-4, head_yaw=-16, right_tuck=.96, hand_R=(-.180, -.290, 1.100), hand_L=(.280, -.040, .890), elbows=WIDE, palms=EASY)),
    (80, pose(chest_pitch=9, right_tuck=1.0, hand_R=(-.170, -.300, 1.120), hand_L=(.250, -.100, .950), elbows=WIDE, palms=EASY))], left=False)
# Leave it: arms crossing low and out, telling everybody else, while he drifts away from under it.
clip("ReturnLetBallGo", 66, {"Wave": 10, "Done": 52}, [
    (0, HIGH),
    (8, over(HIGH, pelvis=(.0, .040, -.165), chest_pitch=6, head_pitch=-24, hand_L=(-.060, -.380, 1.030), hand_R=(.060, -.420, 1.000), palms=DOWNWARD)),
    (17, over(HIGH, pelvis=(.0, .045, -.170), chest_pitch=8, head_pitch=-16, hand_L=(.560, -.230, 1.080), hand_R=(-.560, -.220, 1.070), elbows=WIDE, palms=DOWNWARD)),
    (27, over(HIGH, pelvis=(.0, .045, -.170), chest_pitch=8, head_pitch=-6, hand_L=(-.060, -.400, 1.020), hand_R=(.050, -.360, 1.040), palms=DOWNWARD)),
    (37, over(HIGH, pelvis=(.0, .045, -.175), chest_pitch=9, head_pitch=4, hand_L=(.560, -.220, 1.060), hand_R=(-.560, -.210, 1.050), elbows=WIDE, palms=DOWNWARD)),
    (50, over(CLEAR, pelvis=(.0, .040, -.180), head_pitch=12)),
    (66, READY)], left=False)
# It is rolling at his feet from the right: everything he has gets pulled out of its way.
clip("ReturnAvoidRollingBall", 48, {"Pull": 8}, [
    (0, READY),
    (8, pose(pelvis=(.060, .060, -.200), pelvis_bank=5, chest_pitch=20, chest_yaw=-10, chest_bank=-6, head_yaw=-24, head_pitch=26, hand_L=(.480, -.120, 1.260), hand_R=(-.330, -.080, 1.330),
             elbows=WIDE, palms=DOWNWARD)),
    (18, pose(pelvis=(.040, .070, -.170), pelvis_bank=3, chest_pitch=16, chest_yaw=-16, chest_bank=-3, head_yaw=-30, head_pitch=24, hand_L=(.460, -.180, 1.180), hand_R=(-.430, -.140, 1.220),
              elbows=WIDE, palms=DOWNWARD)),
    (32, over(CLEAR, chest_yaw=-8, head_yaw=-18)),
    (48, CLEAR)])
