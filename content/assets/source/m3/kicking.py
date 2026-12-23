"""The kicking game: snapping it, holding it, kicking it off the ground or a tee, and dropping it onto a foot.

A kicker is written round the ball.  Time runs in ticks from the moment his foot meets it, and his boots and his hips are
placed in the field's frame with the ball's spot in the middle: across to the left of the way he is kicking, and ahead
towards the posts.  ``LINES`` is where the simulation (LiveKickPlay.Skilled, .PlaceKick) has his feet at each of those
ticks, so a boot that is planted here is planted on the turf in the game.  ``strike`` turns the lot into poses in his own
frame.  ``Contact`` is the strike; the client starts a clip so that it falls on the committed tick.

The client brings the last few centimetres of the kicking foot to the ball that is really there (KickContactModifier).

Naming: the base name kicks with the right foot.  ``Left`` is the mirror image, for a left-footed kicker.
"""

from math import cos, hypot, pi, radians, sin

from action_curves import sample
from moves import clip
from poses import pose
from quarterback import field

# (tick, across, ahead) of a right-footed kicker.
LINES = {
    "place": [(-42, 1.68, -2.60), (-36, 1.64, -2.54), (-30, 1.51, -2.31), (-24, 1.34, -2.03), (-18, 1.15, -1.71), (-12, .93, -1.34),
              (-6, .68, -.92), (0, .40, -.45), (3, .27, -.22), (6, .15, .00), (9, .05, .19), (12, -.04, .37), (15, -.11, .53),
              (18, -.17, .67), (24, -.23, .88), (30, -.24, 1.02), (36, -.19, 1.08), (48, -.04, 1.10)],
    "kickoff": [(-78, 2.10, -5.60), (-72, 2.09, -5.56), (-66, 2.05, -5.46), (-60, 1.99, -5.29), (-54, 1.91, -5.05), (-48, 1.81, -4.74),
                (-42, 1.68, -4.37), (-36, 1.53, -3.94), (-30, 1.36, -3.44), (-24, 1.17, -2.87), (-18, .97, -2.28), (-12, .76, -1.68),
                (-6, .56, -1.09), (0, .36, -.50), (3, .28, -.20), (6, .21, .09), (9, .18, .39), (12, .17, .68), (18, .17, 1.27),
                (24, .18, 1.86), (30, .18, 2.46), (42, .19, 3.64)],
    "onside": [(-60, .90, -2.40), (-54, .90, -2.38), (-48, .87, -2.30), (-42, .83, -2.15), (-36, .77, -1.93), (-30, .70, -1.69),
               (-24, .63, -1.45), (-18, .56, -1.21), (-12, .49, -.98), (-6, .43, -.74), (0, .36, -.50), (3, .33, -.36), (6, .30, -.20),
               (9, .28, -.02), (12, .26, .19), (15, .24, .42), (18, .23, .68), (24, .21, 1.25), (30, .20, 1.84), (42, .17, 3.02)],
    "punt": [(-66, 0, -3.04), (-60, 0, -3.02), (-54, 0, -2.93), (-48, 0, -2.79), (-42, 0, -2.58), (-36, 0, -2.32), (-30, 0, -2.06),
             (-24, 0, -1.79), (-18, 0, -1.53), (-12, 0, -1.27), (-6, 0, -1.00), (0, 0, -.74), (6, 0, -.46), (12, 0, -.17), (18, 0, .11),
             (24, 0, .43), (30, 0, .81), (36, 0, 1.25), (42, 0, 1.76)],
}
HIP_ACROSS, HIP_HEIGHT, LEG = .115, 1.021, .925


def over(base, **changes):
    return dict(base, **changes)


def curve(points, tick):
    return sample([(at, {"v": tuple(map(float, value if isinstance(value, tuple) else (value,)))}) for at, value in points], tick, False)["v"]


def at(line, tick, ahead=0.0, left=0.0):
    """A spot ``ahead`` of where he is on that tick, along the line he is coming in on, and ``left`` of it."""
    path = [(t, (x, y)) for t, x, y in LINES[line]]
    (x0, y0), (x1, y1) = curve(path, min(tick, -3) - 3), curve(path, min(tick, -3) + 3)
    if hypot(x1 - x0, y1 - y0) < .02:
        (x0, y0), (x1, y1) = path[0][1], path[5][1]
    size = hypot(x1 - x0, y1 - y0)
    dx, dy = (x1 - x0) / size, (y1 - y0) / size
    x, y = curve(path, tick)
    return x + ahead * dx + left * dy, y + ahead * dy - left * dx


def strike(name, line, first, last, body, hips, turn, left, right, swing, lift=.11, marks=(), **options):
    """One kick, from ``first`` to ``last`` ticks round the strike.

    ``body`` is his pose from the pelvis up in his own frame; ``hips`` is where his pelvis is against the simulation's
    point under it (across, ahead, height).  Boots: (down, up, across, ahead, toes out) while planted; ``swing`` is the
    kicking foot's way through the air as {tick: (across, ahead, height, toes down)}.
    """
    path = [(t, (x, y)) for t, x, y in LINES[line]]
    poses = [(t, values) for t, values in body]

    def boot(steps, air, side):
        spots, toes = {}, {}
        for down, up, across, ahead, out in steps:
            for t in range(max(first - 20, down), min(last + 20, up) + 1):
                into = (t - down) / max(1, up - down)
                roll = (-9 * max(0.0, 1 - into * 5) if down > first else 0) + (30 * max(0.0, (into - .62) / .38) if up < last else 0)
                spots[t], toes[t] = (across, ahead, 0.0, roll), out
        planted = sorted(spots)
        for a, b in zip(planted, planted[1:]):
            if b - a > 1 and not any(a < t < b for t in air):
                (ax, ay, *_), (bx, by, *_) = spots[a], spots[b]
                far = hypot(bx - ax, by - ay)
                spots[(a + b) // 2] = ((ax + bx) / 2, (ay + by) / 2, lift * min(1.4, .45 + .6 * far), 24)
        spots.update(air)
        return sorted(spots.items()), sorted(toes.items())

    left_boot, right_boot = boot(left, {}, 1), boot(right, swing, -1)
    keys = []
    for t in range(first, last + 1):
        facing, (rx, ry), (hx, hy, hz) = curve(turn, t)[0], curve(path, t), curve(hips, t)
        values = dict(sample(poses, t, False))
        pelvis = field(facing, hx, hy)
        values["pelvis"] = (pelvis[0], pelvis[1], hz)
        feet, yaws = [], []
        for (track, toes), side in ((left_boot, 1), (right_boot, -1)):
            x, y, up, angle = curve(track, t)
            hip = field(-facing, side * HIP_ACROSS, 0)
            away = (x - rx - hx - hip[0], y - ry - hy + hip[1], max(0.0, up) + .075 + .13 * sin(radians(max(0, angle))) - HIP_HEIGHT - hz)
            size = hypot(*away)
            if up > .001 and size > LEG:
                # A leg is only so long.
                x, y, up = x - away[0] * (1 - LEG / size), y - away[1] * (1 - LEG / size), up - away[2] * (1 - LEG / size)
            fx, fy, _ = field(facing, x - rx, y - ry)
            feet.append((fx, fy, max(0.0, up), angle))
            yaws.append(max(-38, min(38, curve(toes, t)[0] - facing)))
        values.update(foot_L=feet[0], foot_R=feet[1], foot_yaw=tuple(yaws), turn=facing)
        keys.append((t - first, values))
    clip(name, last - first, {"Contact": -first, **{mark: t - first for mark, t in dict(marks).items()}}, keys, **options)


SWING = ((.62, .28, -.70), (-.62, .28, -.70))
OPEN = ((.80, .10, -.45), (-.70, .35, -.60))
LOOSE = ((-.70, -.30, -.60), (.70, -.30, -.60))
DOWNWARD = ((-.25, -.25, -.93), (.25, -.25, -.93))

# --- Waiting --------------------------------------------------------------------------------------------------------

# At the end of his steps: front foot flat, back heel up, arms hanging, eyes on the spot.
SET = pose(turn=-28, pelvis=(.0, -.010, -.075), pelvis_pitch=5, chest_pitch=15, chest_yaw=2, head_pitch=17, head_yaw=8, hand_L=(.285, -.120, .930),
           hand_R=(-.285, -.050, .935), elbows=SWING, palms=LOOSE)


def waiting(base, frames, line, first, left, right, sway=.010, dip=.007, arms=.012, count=8):
    """On the turf where his run-up starts, breathing and rocking onto the front foot and back."""
    rx, ry = at(line, first)
    keys = []
    for i in range(count + 1):
        slow, quick = sin(2 * pi * i / count), sin(4 * pi * i / count + .6)
        x, y, z = base["pelvis"]
        l, r = base["hand_L"], base["hand_R"]
        keys.append((round(frames * i / count), over(
            base, pelvis=(x, y - sway * slow, z + dip * quick), chest_pitch=base["chest_pitch"] + 1.4 * quick,
            head_yaw=base["head_yaw"] + 1.5 * slow, foot_L=(*field(base["turn"], left[0] - rx, left[1] - ry)[:2], 0, 0),
            foot_R=(*field(base["turn"], right[0] - rx, right[1] - ry)[:2], 0, 14 + 3 * slow), foot_yaw=(4, -6),
            hand_L=(l[0], l[1] - arms * slow, l[2]), hand_R=(r[0], r[1] + arms * slow, r[2]))))
    keys[-1] = (frames, keys[0][1])
    return keys


PLACE_L, PLACE_R = at("place", -42, .15, .10), at("place", -42, -.17, -.11)
TEE_L, TEE_R = at("kickoff", -78, .16, .11), at("kickoff", -78, -.18, -.12)
SIDE_L, SIDE_R = at("onside", -60, .14, .10), at("onside", -60, -.16, -.11)
clip("KickerReady", 150, {"Set": 1}, waiting(SET, 150, "place", -42, PLACE_L, PLACE_R), loop=True)
# Tall and still at the top of a long run, weight on the back foot.
TALL = over(SET, turn=-18, pelvis=(.0, .015, -.050), pelvis_pitch=2, chest_pitch=8, head_pitch=6, head_yaw=4, hand_L=(.275, -.070, .915),
            hand_R=(-.275, -.040, .915))
clip("KickoffReady", 140, {"Set": 1}, waiting(TALL, 140, "kickoff", -78, TEE_L, TEE_R, sway=.016), loop=True)


def standing(base, **changes):
    """The same feet as the loop he came out of."""
    first = waiting(TALL if base is TALL else SET, 8, "kickoff" if base is TALL else "place", -78 if base is TALL else -42,
                    TEE_L if base is TALL else PLACE_L, TEE_R if base is TALL else PLACE_R)[0][1]
    return over(first, **changes)


# Ready: the arm goes up to the referee, and comes down when he has been seen.
clip("KickoffSignal", 84, {"Up": 18, "Down": 58}, [
    (0, standing(TALL)),
    (9, standing(TALL, hand_L=(.330, -.330, 1.420), head_pitch=2, head_yaw=10)),
    (18, standing(TALL, hand_L=(.250, -.080, 2.020), chest_pitch=5, chest_bank=3, head_pitch=-3, head_yaw=14, palms=((-.10, -.95, .10), LOOSE[1]))),
    (54, standing(TALL, hand_L=(.245, -.070, 2.030), chest_pitch=5, chest_bank=3, head_pitch=-2, head_yaw=12, palms=((-.10, -.95, .10), LOOSE[1]))),
    (68, standing(TALL, hand_L=(.360, -.260, 1.300), head_pitch=4)),
    (84, standing(TALL))])
# Sizing it up: eyes to the posts, a swing of the leg, back to the spot.
clip("KickerMeasure", 120, {"Look": 24, "Swing": 72}, [
    (0, standing(SET)),
    (20, standing(SET, head_pitch=-12, head_yaw=26, chest_pitch=8, chest_yaw=8, hand_R=(-.200, -.420, 1.260), hand_L=(.300, -.060, .930))),
    (40, standing(SET, head_pitch=-13, head_yaw=27, chest_pitch=7, chest_yaw=9, hand_R=(-.180, -.450, 1.330))),
    (58, standing(SET, chest_pitch=12, foot_R=(*standing(SET)["foot_R"][:2], .06, 40), pelvis=(.03, -.030, -.070), hand_L=(.420, -.100, 1.050))),
    (72, standing(SET, chest_pitch=9, foot_R=(-.120, -.330, .110, -6), pelvis=(.045, -.030, -.060), hand_L=(.460, -.220, 1.100), hand_R=(-.330, .160, 1.000))),
    (88, standing(SET, chest_pitch=13, foot_R=(-.140, .060, .050, 30), pelvis=(.03, -.020, -.070))),
    (104, standing(SET, chest_pitch=16)),
    (120, standing(SET))])

# --- Off the ground -------------------------------------------------------------------------------------------------


def place(name, first=-46, last=42, steps=3, load=1.0, follow=1.0, hop=0.0, lean=0.0, fold=0.0, spin=0.0, rock=0.0, tight=0.0):
    """Soccer style: in along an arc, plant beside it, hips through, up and across his body.

    ``load`` is how far the leg goes back and the arms open, ``follow`` how high it finishes, ``hop`` how far the plant
    foot is pulled off the ground, ``rock`` a step back before he goes, ``spin`` how far round it takes him, ``lean`` how
    far he falls away from it and ``tight`` how little room he has given himself.
    """
    if steps == 3:
        left = [(-90, -36, *PLACE_L, 0), (-26, -16, *at("place", -21, .02, .08), -24)]
        right = [(-90, -29, *PLACE_R, -30), (-17, -9, *at("place", -13, .00, -.08), -32)]
    else:
        # Straight onto his kicking foot, and plant.
        left = [(-90, -26, *PLACE_L, 0)]
        right = [(-90, -34, *PLACE_R, -30), (-21, -9, *at("place", -15, -.02, -.07), -32)]
    if rock:
        # Back onto the rear foot first.
        left[0] = (-90, -40, *PLACE_L, 0)
    plant = (.315, -.24)
    away = 8 if hop else 11
    left += [(-6, away, *plant, 2), (17, 27, -.02 - .10 * spin, .78, 10 + 25 * spin), (35, 90, .06, 1.13, 5)]
    right.append((21, 90, -.19, .98 + .06 * follow, 6))
    back = .32 + .26 * load
    swing = {
        -6: (.80, -1.44 + .06 * tight, back, 88), -4: (.68, -1.28, back + .02, 98), -3: (.55, -1.08, back - .08, 96), -2: (.36, -.80, back * .52, 84),
        -1: (.10, -.46, .07, 58), 0: (-.007, -.134, .037, 44), 1: (-.055, .18, .06, 38), 2: (-.075, .43, .13 + .05 * follow, 36),
        4: (.00, .72, .20 + .32 * follow, 24), 7: (.13, .92, .22 + .74 * follow, 12), 10: (.24, .96, .20 + .80 * follow, 8),
        14: (.17, .98, .12 + .50 * follow, 14), 18: (-.05, 1.02, .16, 18)}
    drop, wide = -.02 * load, .10 * load
    hips = [(first, (.0, .0, -.075)), (-39, (.0, -.10 * rock + .02, -.080)), (-34, (-.03, .05 - .08 * rock, -.120)), (-24, (-.02, .03, -.105)),
            (-16, (-.01, .02, -.130)), (-10, (.01, .02, -.120)), (-6, (.05, -.01, -.150 + drop)), (-3, (.06, -.03, -.165 + drop)),
            (0, (.055, -.05 - .02 * lean, -.158)), (3, (.13, -.14 - .03 * lean, -.085 + .05 * hop)), (7, (.16, -.20, -.060 + .10 * hop)),
            (12, (.10, -.10, -.075 + .05 * hop)), (18, (.06, -.02, -.140)), (26, (.02, .0, -.110)), (last, (.0, .0, -.080))]
    turn = [(first, -28), (-30, -31), (-16, -33), (-9, -44 - 6 * load), (-5, -42 - 6 * load), (-3, -30), (-1, -14), (0, -7), (3, 8), (7, 16 + 14 * spin),
            (12, 14 + 26 * spin), (20, 8 + 26 * spin), (30, 2 + 8 * spin), (last, 0)]
    run = dict(elbows=SWING, palms=LOOSE)
    body = [
        (first, over(SET)),
        (-39, over(SET, chest_pitch=12 - 6 * rock, chest_yaw=2, head_pitch=18, hand_L=(.300, -.060, .950), hand_R=(-.300, -.100, .960))),
        (-31, pose(pelvis_pitch=8, chest_pitch=19, chest_yaw=-8, head_pitch=16, head_yaw=6, hand_L=(.260, -.330, 1.090), hand_R=(-.330, .160, 1.010), **run)),
        (-21, pose(pelvis_pitch=8, chest_pitch=18, chest_yaw=9, head_pitch=17, head_yaw=6, hand_L=(.340, .170, 1.030), hand_R=(-.230, -.350, 1.120), **run)),
        (-12, pose(pelvis_pitch=8, chest_pitch=12, chest_yaw=12, chest_bank=-3, head_pitch=18, head_yaw=10,
                   hand_L=(.520 + wide * .4, -.020, 1.240), hand_R=(-.330, -.080, 1.020), elbows=OPEN, palms=LOOSE)),
        (-6, pose(pelvis_pitch=12, pelvis_yaw=-10 * load, pelvis_bank=-5, chest_pitch=3 + 4 * tight - 3 * load, chest_yaw=20 * load, chest_bank=-11 - 5 * lean,
                  head_pitch=22, head_yaw=16, hand_L=(.620 + wide * .6, .080 * load, 1.360 + .10 * load), hand_R=(-.360, .130, 1.020), elbows=OPEN, palms=DOWNWARD)),
        (-2, pose(pelvis_pitch=6, pelvis_yaw=2, pelvis_bank=-6, chest_pitch=7, chest_yaw=10, chest_bank=-14 - 5 * lean, head_pitch=26, head_yaw=4,
                  hand_L=(.640, -.140, 1.380), hand_R=(-.440, .190, 1.050), elbows=OPEN, palms=DOWNWARD)),
        (0, pose(pelvis_pitch=0, pelvis_yaw=8, pelvis_bank=-6, chest_pitch=12, chest_yaw=0, chest_bank=-14 - 5 * lean, head_pitch=28, head_yaw=-2,
                 hand_L=(.560, -.300, 1.330), hand_R=(-.480, .220, 1.090), elbows=OPEN, palms=DOWNWARD)),
        (3, pose(pelvis_pitch=-7, pelvis_yaw=13, pelvis_bank=-4, chest_pitch=20 + 5 * fold, chest_yaw=-13, chest_bank=-11 - 4 * lean, head_pitch=27, head_yaw=-10,
                 hand_L=(.360, -.450, 1.270), hand_R=(-.520, .240, 1.140), elbows=OPEN, palms=DOWNWARD)),
        (8, pose(pelvis_pitch=-11 * follow, pelvis_yaw=13, chest_pitch=22 + 12 * fold, chest_yaw=-22, chest_bank=-5 - 3 * lean, head_pitch=14, head_yaw=-12,
                 hand_L=(.150, -.480, 1.230), hand_R=(-.540, .200, 1.190), elbows=OPEN, palms=DOWNWARD)),
        (14, pose(pelvis_pitch=-2, pelvis_yaw=6, chest_pitch=16 + 6 * fold, chest_yaw=-12, chest_bank=-2, head_pitch=-4, head_yaw=-8,
                  hand_L=(.270, -.380, 1.120), hand_R=(-.460, .080, 1.110), **run)),
        (22, pose(pelvis_pitch=5, chest_pitch=17, chest_yaw=2, head_pitch=-13, head_yaw=-4, hand_L=(.340, -.200, 1.010), hand_R=(-.350, -.190, 1.030), **run)),
        (last, pose(pelvis_pitch=3, chest_pitch=8, head_pitch=-16, hand_L=(.285, -.100, .930), hand_R=(-.285, -.090, .930), **run))]
    strike(name, "place", first, last, body, hips, turn, left, right, swing, marks=dict(Go=-38, Plant=-6, Follow=8, Recover=21))


# A tap: two steps, short swing, he is standing again before it is over the bar.
place("KickFieldGoalShort", steps=2, load=.55, follow=.52, fold=-.4)
place("KickFieldGoalStandard")
# From way back: rocks onto his back foot, longer in the leg, and it pulls his plant foot off the turf.
place("KickFieldGoalLong", first=-48, load=1.25, follow=1.18, hop=.55, fold=.5, rock=1.0)
# Everything he has: he falls away from it and it takes him right round.
place("KickFieldGoalMax", first=-48, last=46, load=1.55, follow=1.30, hop=1.0, lean=1.0, fold=1.0, spin=1.0, rock=1.0)
# The hold was late or somebody is coming: no rhythm to it, leg barely back, leaning out of the way of the rush.
place("KickFieldGoalRushed", first=-40, last=40, steps=2, load=.35, follow=.70, lean=.8, tight=1.0, fold=.3)

# --- Off the tee ----------------------------------------------------------------------------------------------------


def kickoff(name, load=1.0, follow=1.0, hop=1.0, fold=0.0, open=0.0, low=0.0, last=33, left_name=None):
    """A run of five strides, the last one a leap; he goes up with it, comes down on the foot he planted and keeps going."""
    left = [(-90, -66, *TEE_L, 0), (-55, -42, *at("kickoff", -48, .02, .08), -14), (-32, -21, *at("kickoff", -26, .02, .08), -16),
            (-6, 5, .325, -.33, open * .5), (15, 24, .20, 1.32, 4), (37, 60, .24, 3.10, 0)]
    right = [(-90, -72, *TEE_R, -20), (-61, -53, *at("kickoff", -57, .02, -.08), -16), (-43, -32, *at("kickoff", -37, .02, -.08), -18),
             (-20, -11, *at("kickoff", -15, .02, -.08), -22), (27, 34, .06, 2.28, -4)]
    back = .40 + .30 * load
    aim = .10 * open / 20
    swing = {
        -8: (.80, -1.72, back - .10, 74), -6: (.70, -1.58, back + .02, 94), -4: (.58, -1.40, back + .04, 100), -3: (.46, -1.18, back - .06, 96), -2: (.30, -.86, back * .55 + .04, 84),
        -1: (.08, -.46, .14, 58), 0: (-.010, -.131, .120, 42), 1: (-.045 + aim, .19, .150 - .02 * low, 36), 2: (-.045 + aim, .46, .20 + .06 * follow, 32),
        4: (.02 + aim, .82, .26 + .40 * follow, 20), 7: (.17 + aim, 1.16, .26 + .92 * follow, 6), 10: (.28 + aim, 1.36, .24 + .96 * follow, 0),
        14: (.20, 1.55, .16 + .62 * follow, 4), 19: (.03, 1.82, .22, 6), 23: (.03, 2.10, .12, 0)}
    hips = [(-82, (.0, -.015, -.050)), (-74, (.01, -.05, -.060)), (-64, (.0, .04, -.120)), (-50, (.0, .03, -.110)), (-37, (.0, .03, -.125)), (-26, (.0, .03, -.115)),
            (-15, (.0, .03, -.135)), (-9, (.02, .01, -.090)), (-6, (.05, -.02, -.130)), (-3, (.04, -.05, -.165)), (0, (.030, -.09, -.150)), (3, (.09, -.20, -.060)),
            (7, (.09, -.25, .000 + .060 * hop)), (11, (.05, -.16, .010 + .060 * hop)), (15, (.02, -.06, -.090)), (19, (.0, .0, -.170)), (26, (.0, .03, -.130)), (last, (.0, .03, -.120))]
    turn = [(-82, -18), (-60, -20), (-20, -22), (-9, -40 - 6 * load), (-5, -42 - 6 * load), (-3, -30), (-1, -12 + .5 * open), (0, -5 + .7 * open), (3, 9 + open), (7, 18 + open),
            (12, 14 + .8 * open), (20, 5 + .4 * open), (last, 0)]
    run = dict(elbows=SWING, palms=LOOSE)

    def stride(lean, side, reach):
        """Arms against legs: ``side`` 1 as his left foot takes him."""
        front, behind = (-.250, -.300 - .10 * reach, 1.080 + .10 * reach), (.330, .120 + .10 * reach, 1.000)
        pumped = dict(hand_L=behind, hand_R=front) if side > 0 else dict(hand_L=(-front[0], *front[1:]), hand_R=(-behind[0], *behind[1:]))
        return pose(pelvis_pitch=7, chest_pitch=lean, chest_yaw=9 * side * reach, head_pitch=8, head_yaw=4, **pumped, **run)

    body = [
        (-82, over(TALL)), (-75, over(TALL, chest_pitch=6, hand_L=(.300, -.010, .930), hand_R=(-.300, -.080, .940))), (-66, stride(19, -1, .5)), (-57, stride(20, -1, .7)),
        (-48, stride(18, 1, .9)), (-37, stride(17, -1, 1.0)), (-26, stride(16, 1, 1.0)),
        (-15, pose(pelvis_pitch=8, chest_pitch=12, chest_yaw=4, chest_bank=-2, head_pitch=14, head_yaw=8, hand_L=(.460, -.160, 1.230), hand_R=(-.330, .000, 1.020), elbows=OPEN, palms=LOOSE)),
        (-7, pose(pelvis_pitch=13, pelvis_yaw=-12 * load, pelvis_bank=-5, chest_pitch=1 - 3 * load, chest_yaw=23 * load, chest_bank=-11, head_pitch=20, head_yaw=18,
                  hand_L=(.720, .100 * load, 1.480), hand_R=(-.370, .150, 1.030), elbows=OPEN, palms=DOWNWARD)),
        (-2, pose(pelvis_pitch=6, pelvis_yaw=2, pelvis_bank=-6, chest_pitch=6, chest_yaw=11, chest_bank=-15, head_pitch=25, head_yaw=6,
                  hand_L=(.680, -.160, 1.430), hand_R=(-.460, .210, 1.070), elbows=OPEN, palms=DOWNWARD)),
        (0, pose(pelvis_pitch=-1, pelvis_yaw=9, pelvis_bank=-6, chest_pitch=12, chest_yaw=-1, chest_bank=-15, head_pitch=26, head_yaw=-2,
                 hand_L=(.560, -.330, 1.360), hand_R=(-.500, .240, 1.110), elbows=OPEN, palms=DOWNWARD)),
        (3, pose(pelvis_pitch=-9, pelvis_yaw=14, pelvis_bank=-3, chest_pitch=22 + 5 * fold, chest_yaw=-16, chest_bank=-11, head_pitch=22, head_yaw=-10,
                 hand_L=(.320, -.480, 1.290), hand_R=(-.540, .260, 1.180), elbows=OPEN, palms=DOWNWARD)),
        (8, pose(pelvis_pitch=-14 * follow, pelvis_yaw=14, chest_pitch=26 + 9 * fold, chest_yaw=-26, chest_bank=-4, head_pitch=8, head_yaw=-12,
                 hand_L=(.080, -.500, 1.250), hand_R=(-.560, .220, 1.240), elbows=OPEN, palms=DOWNWARD)),
        (14, pose(pelvis_pitch=0, pelvis_yaw=6, chest_pitch=20, chest_yaw=-12, head_pitch=-4, head_yaw=-6, hand_L=(.240, -.400, 1.180), hand_R=(-.440, .120, 1.120), **run)),
        (20, over(stride(19, 1, .7), head_pitch=-8)), (last, over(stride(17, -1, .9), head_pitch=-6))]
    strike(name, "kickoff", -82, last, body, hips, turn, left, right, swing, lift=.19, marks=dict(Go=-78, Plant=-6, Follow=8, Run=26), left_name=left_name)


kickoff("KickoffStandard", load=.85, follow=.85, hop=.6)
kickoff("KickoffDeep", load=1.2, follow=1.12, hop=1.3, fold=1.0)
# Hips held open, or thrown further round, so it goes where nobody was looking.
kickoff("KickoffCornerRight", load=.85, follow=.80, hop=.5, open=-24, left_name="KickoffCornerLeftLeft")
kickoff("KickoffCornerLeft", load=.85, follow=.90, hop=.6, open=24, left_name="KickoffCornerRightLeft")
# Punched along the ground: over the ball, short back, leg never gets above his waist.
kickoff("KickoffSquib", load=.45, follow=.34, hop=.0, fold=1.4, low=1.0)

# Two little steps and a jab at the top of it: it has to go ten yards, not sixty.
strike("KickoffOnside", "onside", -62, 30, [
    (-62, over(SET, turn=0, chest_pitch=14)),
    (-54, over(SET, chest_pitch=20, hand_L=(.300, -.110, 1.000), hand_R=(-.300, -.120, 1.000))),
    (-38, pose(pelvis_pitch=8, chest_pitch=22, chest_yaw=-5, head_pitch=18, hand_L=(.280, -.300, 1.080), hand_R=(-.330, .080, 1.020), elbows=SWING, palms=LOOSE)),
    (-22, pose(pelvis_pitch=9, chest_pitch=23, chest_yaw=6, head_pitch=22, hand_L=(.380, .040, 1.080), hand_R=(-.270, -.260, 1.080), elbows=SWING, palms=LOOSE)),
    (-7, pose(pelvis_pitch=11, pelvis_yaw=-6, chest_pitch=18, chest_yaw=11, chest_bank=-7, head_pitch=30, head_yaw=8, hand_L=(.540, .020, 1.200), hand_R=(-.350, .060, 1.020), elbows=OPEN, palms=DOWNWARD)),
    (0, pose(pelvis_pitch=6, pelvis_yaw=5, chest_pitch=24, chest_yaw=1, chest_bank=-9, head_pitch=34, head_yaw=-2, hand_L=(.500, -.260, 1.180), hand_R=(-.430, .130, 1.060), elbows=OPEN, palms=DOWNWARD)),
    (5, pose(pelvis_pitch=4, pelvis_yaw=8, chest_pitch=27, chest_yaw=-9, chest_bank=-5, head_pitch=20, hand_L=(.330, -.400, 1.150), hand_R=(-.450, .110, 1.080), elbows=OPEN, palms=DOWNWARD)),
    (13, pose(pelvis_pitch=9, chest_pitch=26, chest_yaw=-6, head_pitch=0, hand_L=(.250, -.340, 1.130), hand_R=(-.340, .120, 1.020), elbows=SWING, palms=LOOSE)),
    (30, pose(pelvis_pitch=8, chest_pitch=20, chest_yaw=8, head_pitch=-4, hand_L=(.330, .140, 1.000), hand_R=(-.250, -.340, 1.120), elbows=SWING, palms=LOOSE))],
    [(-62, (.0, .0, -.090)), (-50, (.0, .03, -.130)), (-30, (.0, .03, -.145)), (-12, (.01, .02, -.155)), (-6, (.04, -.01, -.180)), (0, (.06, -.08, -.150)),
     (6, (.07, -.10, -.140)), (13, (.02, .0, -.160)), (30, (.0, .03, -.130))],
    [(-62, -22), (-30, -24), (-9, -32), (-4, -28), (0, -10), (5, 2), (14, 0), (30, 0)],
    [(-90, -44, *SIDE_L, 0), (-33, -20, *at("onside", -26, .02, .08), -16), (-7, 8, .32, -.34, 0), (21, 28, .30, 1.30, 0)],
    [(-90, -52, *SIDE_R, -24), (-43, -31, *at("onside", -37, .02, -.08), -18), (-20, -10, *at("onside", -15, .0, -.08), -20), (12, 19, .10, .48, 0)],
    {-6: (.52, -1.12, .30, 74), -4: (.44, -.98, .32, 82), -2: (.26, -.66, .24, 70), -1: (.08, -.36, .15, 54), 0: (-.014, -.139, .125, 40), 1: (-.03, .07, .145, 32), 3: (-.01, .26, .20, 22),
     6: (.03, .44, .28, 12), 9: (.08, .50, .16, 4)}, lift=.13, marks=dict(Go=-58, Plant=-7, Follow=6, Run=24))

# --- Punting --------------------------------------------------------------------------------------------------------

HOLD = ((-.88, -.30, .38), (.88, -.30, .38))
CRADLE = ((-.55, -.25, .80), (.30, -.30, .90))
TARGET = ((-.25, -.95, .15), (.25, -.95, .15))
IN = ((.42, .14, -.90), (-.42, .14, -.90))
PUNT_L, PUNT_R = (.150, -.080), (-.170, .110)
SQUARE = pose(pelvis=(.0, .010, -.120), pelvis_pitch=8, chest_pitch=20, head_pitch=2, foot_L=(*PUNT_L, 0, 0), foot_R=(*PUNT_R, 0, 6), foot_yaw=(4, -5),
              hand_L=(.125, -.440, 1.150), hand_R=(-.125, -.440, 1.150), elbows=IN, palms=TARGET)


def ready_hands(frames=120, count=8):
    keys = []
    for i in range(count + 1):
        slow, quick = sin(2 * pi * i / count), sin(4 * pi * i / count)
        keys.append((round(frames * i / count), over(
            SQUARE, pelvis=(.007 * slow, .010, -.120 + .006 * quick), chest_pitch=20 + 1.2 * quick, head_yaw=1.5 * slow,
            hand_L=(.125, -.440, 1.150 + .012 * quick), hand_R=(-.125, -.440, 1.150 + .012 * quick))))
    keys[-1] = (frames, keys[0][1])
    return keys


clip("PunterReady", 120, {"Set": 1}, ready_hands(), loop=True, left=False)
# In his hands, laces found, held out in front of his kicking hip.
CARRY = over(SQUARE, pelvis=(.0, -.010, -.110), chest_pitch=17, head_pitch=16, hand_L=(.055, -.430, 1.130), hand_R=(-.105, -.445, 1.105), elbows=IN, palms=HOLD)


def receive(name, frames, show, caught, give, left=False, left_name=None, extra=(), feet=None, **marks):
    """Tracks it in, has it on 44, gives with it and turns it in his hands; he is stepping as this ends."""
    track = over(SQUARE, **{k: v for k, v in show.items()})
    clip(name, frames, {"Catch": 44, **marks}, [
        (0, SQUARE), (16, over(SQUARE, chest_pitch=22, pelvis=(.0, .005, -.135))), (32, track), (42, over(track, **caught)), (45, over(track, **caught)),
        (51, over(track, **{**caught, **give})), *extra, (frames - 6, CARRY), (frames, CARRY)], left=left, left_name=left_name)


receive("PunterReceive", 66, dict(hand_L=(.100, -.470, 1.170), hand_R=(-.100, -.470, 1.170)),
        dict(hand_L=(.085, -.470, 1.150), hand_R=(-.085, -.470, 1.150), palms=((-.80, -.55, .10), (.80, -.55, .10))),
        dict(hand_L=(.080, -.350, 1.080), hand_R=(-.085, -.355, 1.070), chest_pitch=23, head_pitch=18, palms=HOLD))
# Over his head: up on his toes, both hands, and he has to bring it all the way down again.
receive("PunterReceiveHigh", 76, dict(hand_L=(.120, -.300, 1.800), hand_R=(-.120, -.300, 1.800), pelvis=(.0, .010, -.130), chest_pitch=6, head_pitch=-20),
        dict(hand_L=(.085, -.330, 2.040), hand_R=(-.085, -.330, 2.040), pelvis=(.0, .000, .010), chest_pitch=-3, head_pitch=-34, palms=((-.60, -.78, .10), (.60, -.78, .10)),
             foot_L=(*PUNT_L, 0, 34), foot_R=(*PUNT_R, 0, 38), elbows=((.75, -.25, .20), (-.75, -.25, .20))),
        dict(hand_L=(.080, -.360, 1.560), hand_R=(-.085, -.360, 1.550), pelvis=(.0, .010, -.120), chest_pitch=8, head_pitch=-4, foot_L=(*PUNT_L, 0, 0), foot_R=(*PUNT_R, 0, 6)),
        extra=[(60, over(CARRY, hand_L=(.075, -.350, 1.180), hand_R=(-.090, -.350, 1.165), chest_pitch=20))])
# At his shins: down with his knees and in under it.
receive("PunterReceiveLow", 76, dict(hand_L=(.110, -.500, .720), hand_R=(-.110, -.500, .720), pelvis=(.0, .000, -.260), pelvis_pitch=14, chest_pitch=34, head_pitch=22, palms=CRADLE),
        dict(hand_L=(.080, -.520, .400), hand_R=(-.080, -.525, .395), pelvis=(.0, .020, -.430), pelvis_pitch=24, chest_pitch=54, head_pitch=34,
             palms=((-.20, -.45, .87), (.20, -.45, .87)), elbows=((.66, -.06, -.70), (-.66, -.06, -.70))),
        dict(hand_L=(.080, -.440, .560), hand_R=(-.085, -.445, .550), pelvis=(.0, .020, -.390), chest_pitch=46),
        extra=[(60, over(CARRY, pelvis=(.0, .0, -.210), chest_pitch=30, hand_L=(.075, -.400, .960), hand_R=(-.090, -.405, .945)))])
# Out past his hip: a step across, both hands go, and back under himself.
receive("PunterReceiveRight", 76, dict(hand_L=(-.020, -.460, 1.170), hand_R=(-.330, -.420, 1.170), pelvis=(-.060, .010, -.160), chest_yaw=-16, chest_bank=6, head_yaw=-16,
                                       foot_R=(-.330, .040, 0, 0)),
        dict(hand_L=(-.260, -.400, 1.150), hand_R=(-.480, -.340, 1.140), pelvis=(-.170, .010, -.215), chest_yaw=-30, chest_bank=13, head_yaw=-34, head_pitch=6,
             foot_R=(-.460, .010, 0, 0), foot_L=(.130, -.080, 0, 12), palms=((-.60, -.70, .30), (.60, -.70, .30))),
        dict(hand_L=(-.110, -.370, 1.090), hand_R=(-.290, -.350, 1.080), pelvis=(-.130, .010, -.200), chest_yaw=-18, chest_bank=6, palms=HOLD),
        extra=[(62, over(CARRY, pelvis=(-.040, .0, -.140), foot_R=(-.260, .060, .030, 12)))], left=True, left_name="PunterReceiveLeft")
# Off his palms, up, and he smothers it against his chest.
receive("PunterReceiveBobble", 82, dict(hand_L=(.100, -.470, 1.170), hand_R=(-.100, -.470, 1.170)),
        dict(hand_L=(.090, -.470, 1.150), hand_R=(-.090, -.470, 1.150), palms=((-.45, -.70, .55), (.45, -.70, .55))),
        dict(hand_L=(.190, -.480, 1.170), hand_R=(-.170, -.500, 1.180), chest_pitch=16, head_pitch=4),
        extra=[(57, over(SQUARE, hand_L=(.130, -.500, 1.330), hand_R=(-.120, -.500, 1.320), chest_pitch=13, head_pitch=-4, palms=((-.45, -.60, .66), (.45, -.60, .66)))),
               (64, over(SQUARE, hand_L=(.070, -.330, 1.180), hand_R=(-.080, -.320, 1.160), chest_pitch=25, pelvis=(.0, .010, -.165), head_pitch=22, palms=HOLD))],
        Pop=47, Caught=62)


def punt(name, first=-62, last=30, load=1.0, follow=1.0, hop=0.0, open=0.0, crouch=0.0, short=False, back=0.0, fold=0.0, left_name=None):
    """Steps, holds it out over where his foot is going to be, lets it fall, and swings through it.

    The hand comes off the bottom of the ball on ``Release``; the guide hand has gone at ``Separate``.  ``open`` turns
    him the way it is going, ``back`` leans him away from the rush, ``short`` is a leg that stops at his waist.
    """
    def spot(t, x, y):
        return x, curve([(a, c) for a, _, c in LINES["punt"]], t)[0] + y

    left = [(-90, -53, *spot(-66, PUNT_L[0], -PUNT_L[1]), 4), (-43, -31, *spot(-37, .10, .02), 3 + .3 * open), (-14, 10 if hop else 60, .105, -.90 - .02 * back, .6 * open)]
    right = [(-90, -58, *spot(-66, PUNT_R[0], -PUNT_R[1]), -5), (-49, -43, *spot(-46, -.11, -.02), -4), (-29, -16, *spot(-22, -.10, .0), -3 + .4 * open)]
    if hop:
        left.append((15, 25, .10, .14, 0))
    else:
        left[-1] = (-14, 15, .105, -.90, .6 * open)
        left.append((21, 28, .10, .30, 0))
    left.append((37, 60, .12, 1.36, 0))
    right.append((24, 35, -.13, .66, -2))
    aim = .10 * open / 18
    height = .20 + .22 * load
    top = .42 if short else 1.0
    swing = {
        -13: (-.13, -1.78, .16, 52), -10: (-.14, -1.70, height, 78), -7: (-.13, -1.52, height + .02, 84), -5: (-.11, -1.28, height, 76), -3: (-.08, -.86, .34, 60), -2: (-.06, -.62, .295, 48),
        -1: (-.03, -.29, .345, 36), 0: (.006, -.036, .430, 24), 1: (.01 + aim, .13, .59, 14), 2: (.02 + aim, .24, .74, 4), 4: (.04 + aim, .30, .62 + .42 * follow * top, -10),
        7: (.09 + aim, .22, .60 + .92 * follow * top, -26), 10: (.11 + aim, .20, .58 + .96 * follow * top, -28), 14: (.05, .36, .42 + .60 * follow * top, -14), 18: (-.08, .44, .26, 4)}
    hips = [(first, (.0, .01, -.110)), (-52, (.0, .05, -.140)), (-40, (.0, .03, -.130)), (-26, (.0, .02, -.135)), (-16, (.0, .02, -.130 - .05 * crouch)), (-10, (.03, .0, -.125 - .06 * crouch)),
            (-4, (.05, -.05 - .06 * back, -.120 - .04 * crouch)), (0, (.055, -.07 - .03 * back, -.125 - .02 * crouch)), (4, (.06, -.17 - .08 * back, -.050 + .06 * hop)), (8, (.05, -.20 - .06 * back, -.045 + .11 * hop)),
            (14, (.03, -.11, -.060 + .03 * hop)), (20, (.0, -.03, -.130)), (last, (.0, .02, -.120))]
    turn = [(first, 0), (-20, .3 * open), (-10, -7 + .8 * open), (-4, -5 + open), (0, 2 + open), (6, 9 + open), (14, 6 + .6 * open), (last, 0)]
    ball = dict(palms=HOLD, elbows=IN)
    # Right hand under the back half of it, over the foot that is going to kick it.
    out = (-.120, -.560 - .02 * load, 1.090)
    body = [
        (first, CARRY),
        (-50, over(CARRY, pelvis_pitch=7, chest_pitch=19, chest_yaw=3, head_pitch=20, hand_L=(.050, -.440, 1.120), hand_R=(-.110, -.450, 1.100))),
        (-37, over(CARRY, pelvis_pitch=7, chest_pitch=18, chest_yaw=-4, head_pitch=20, hand_L=(.030, -.480, 1.130), hand_R=(-.120, -.490, 1.105))),
        (-27, over(CARRY, pelvis_pitch=6, chest_pitch=17, chest_yaw=4, head_pitch=22, hand_L=(.030, -.560, 1.130), hand_R=(-.120, -.550, 1.100), palms=((-.80, -.50, .30), (.55, -.15, .82)))),
        (-23, over(CARRY, pelvis_pitch=6, chest_pitch=16, chest_yaw=7, head_pitch=23, hand_L=(.220, -.500, 1.260), hand_R=out, elbows=((.72, .0, -.55), IN[1]), palms=(DOWNWARD[0], (.40, -.15, .90)))),
        (-19, over(CARRY, pelvis_pitch=6, chest_pitch=15, chest_yaw=9, head_pitch=24, hand_L=(.430, -.330, 1.370), hand_R=out, elbows=(OPEN[0], IN[1]), palms=(DOWNWARD[0], (.45, -.15, .88)))),
        (-15, over(CARRY, pelvis_pitch=7, chest_pitch=13, chest_yaw=11, head_pitch=26, hand_L=(.580, -.160, 1.420), hand_R=(-.260, -.560, 1.150), elbows=(OPEN[0], SWING[1]), palms=(DOWNWARD[0], (.80, -.30, -.50)))),
        (-8, pose(pelvis_pitch=10, pelvis_yaw=-7, chest_pitch=10 + 6 * crouch, chest_yaw=13 * load, chest_bank=-4, head_pitch=28, head_yaw=-4, hand_L=(.660, -.040, 1.430), hand_R=(-.430, -.230, 1.090),
                  elbows=OPEN, palms=DOWNWARD)),
        (-3, pose(pelvis_pitch=3, pelvis_yaw=0, chest_pitch=9 - 7 * back, chest_yaw=7, chest_bank=-6, head_pitch=26, head_yaw=-4, hand_L=(.650, -.180, 1.410), hand_R=(-.480, .040, 1.080),
                  elbows=OPEN, palms=DOWNWARD)),
        (0, pose(pelvis_pitch=-7, pelvis_yaw=5, chest_pitch=9 - 9 * back, chest_yaw=0, chest_bank=-6, head_pitch=22, head_yaw=-4, hand_L=(.580, -.320, 1.390), hand_R=(-.510, .130, 1.110),
                 elbows=OPEN, palms=DOWNWARD)),
        (4, pose(pelvis_pitch=-17 * top, pelvis_yaw=9, chest_pitch=12 - 8 * back + 6 * fold, chest_yaw=-10, chest_bank=-4, head_pitch=6, head_yaw=-3, hand_L=(.420, -.450, 1.390), hand_R=(-.560, .170, 1.190),
                 elbows=OPEN, palms=DOWNWARD)),
        (8, pose(pelvis_pitch=-23 * top, pelvis_yaw=10, chest_pitch=16 - 6 * back + 6 * fold, chest_yaw=-15, chest_bank=-2, head_pitch=-10, head_yaw=-2, hand_L=(.300, -.510, 1.370), hand_R=(-.580, .150, 1.250),
                 elbows=OPEN, palms=DOWNWARD)),
        (14, pose(pelvis_pitch=-9 * top, pelvis_yaw=5, chest_pitch=14, chest_yaw=-8, head_pitch=-17, hand_L=(.340, -.400, 1.220), hand_R=(-.480, .060, 1.150), elbows=SWING, palms=LOOSE)),
        (22, pose(pelvis_pitch=5, chest_pitch=16, head_pitch=-17, hand_L=(.340, -.220, 1.040), hand_R=(-.340, -.180, 1.050), elbows=SWING, palms=LOOSE)),
        (last, pose(pelvis_pitch=5, chest_pitch=15, chest_yaw=5, head_pitch=-13, hand_L=(.320, .020, 1.010), hand_R=(-.270, -.290, 1.090), elbows=SWING, palms=LOOSE))]
    strike(name, "punt", first, last, body, hips, turn, left, right, swing, lift=.10,
           marks=dict(Separate=-24, Release=-19, Plant=-14, Follow=8, Recover=22), left_name=left_name)


punt("PuntStandard", hop=.6)
# Short of the goal line: less leg, and it stops at his waist.
punt("PuntPooch", load=.55, follow=.8, short=True, fold=.8)
# Opened to the sideline before he drops it.
punt("PuntCornerRight", load=.9, follow=.9, hop=.3, open=-20, left_name="PuntCornerLeftLeft")
punt("PuntCornerLeft", load=.9, follow=.95, hop=.3, open=18, left_name="PuntCornerRightLeft")
# Somebody is there: low, leg hardly back, kicked over a man leaning away from him.
punt("PuntPressure", load=.25, follow=.70, crouch=1.0, back=1.0)

# He sees he is not going to get it off: pulls it back in, turns his shoulder and goes down behind it.
clip("PuntAborted", 40, {"See": 5, "Tucked": 16}, [
    (0, CARRY),
    (6, over(CARRY, pelvis=(.0, .030, -.190), chest_pitch=22, chest_yaw=-8, head_pitch=-4, hand_L=(.030, -.370, 1.150), hand_R=(-.120, -.360, 1.130))),
    (16, over(CARRY, pelvis=(-.020, .050, -.290), pelvis_pitch=16, chest_pitch=38, chest_yaw=-26, head_pitch=14, head_yaw=-10, hand_L=(-.040, -.290, 1.080), hand_R=(-.180, -.290, 1.050), right_tuck=1.0,
              foot_L=(.200, -.120, 0, 0), foot_R=(-.200, .150, 0, 14))),
    (40, over(CARRY, pelvis=(-.020, .050, -.330), pelvis_pitch=18, chest_pitch=43, chest_yaw=-28, head_pitch=18, head_yaw=-12, hand_L=(-.040, -.290, 1.040), hand_R=(-.180, -.290, 1.020), right_tuck=1.0,
              foot_L=(.200, -.120, 0, 0), foot_R=(-.200, .150, 0, 16)))])

# --- Snapping it ----------------------------------------------------------------------------------------------------

# Wide, hips up, looking back between his own legs with both hands on the ball.
OVER = pose(pelvis=(.0, .100, -.350), pelvis_pitch=56, chest_pitch=84, head_pitch=124, foot_L=(.340, -.010, 0, 4), foot_R=(-.340, .020, 0, 5), foot_yaw=(12, -12),
            hand_L=(.070, -.390, .235), hand_R=(-.055, -.330, .165), elbows=((.55, .20, .55), (-.55, .20, .55)), palms=((-.90, .10, -.40), (.80, -.10, .55)), knee_pole=(0, -1, 0))
clip("SnapperStance", 120, {"Set": 1}, [(0, OVER), (30, over(OVER, pelvis=(.004, .100, -.343), chest_pitch=85)), (60, over(OVER, head_pitch=121)),
                                       (90, over(OVER, pelvis=(-.004, .100, -.356), chest_pitch=83)), (120, OVER)], loop=True, left=False)
BLOCK = pose(pelvis=(.0, .000, -.260), pelvis_pitch=16, chest_pitch=33, head_pitch=-4, foot_L=(.280, -.060, 0, 0), foot_R=(-.280, .080, 0, 4), foot_yaw=(9, -9),
             hand_L=(.170, -.500, 1.030), hand_R=(-.170, -.500, 1.025), elbows=((.62, .10, -.72), (-.62, .10, -.72)), palms=((-.25, -.90, .35), (.25, -.90, .35)))


def snap(name, frames, through, up, end, hurry=0):
    """Out of his hands on 5: arms through his legs until the fingers point where it went, then his head comes up."""
    clip(name, frames, {"Release": 5, "Up": 18 - hurry}, [
        (0, OVER),
        (2, over(OVER, hand_L=(.066, -.250, .290), hand_R=(-.056, -.200, .225), pelvis=(.0, .105, -.335))),
        (5, over(OVER, hand_L=(.080, .060, .440), hand_R=(-.080, .080, .420), pelvis=(.0, .110, -.300), pelvis_pitch=60, chest_pitch=86)),
        (8, over(OVER, pelvis_pitch=62, chest_pitch=88, **through)),
        (13 - hurry // 2, over(OVER, hand_L=(.170, .020, .520), hand_R=(-.170, .030, .510), pelvis=(.0, .075, -.300), pelvis_pitch=48, chest_pitch=72, head_pitch=70)),
        (20 - hurry, over(BLOCK, **up)), (frames, end)], left=False)


# He is hit as soon as he has let go of it, so it goes straight into a short, wide base.
snap("LongSnapFieldGoal", 40, dict(hand_L=(.090, .200, .520), hand_R=(-.090, .220, .500), pelvis=(.0, .110, -.290)),
     dict(pelvis=(.0, .030, -.300), pelvis_pitch=26, chest_pitch=48, head_pitch=8, hand_L=(.170, -.400, 1.000), hand_R=(-.170, -.400, 1.000)), BLOCK)
# Fifteen yards of it: the whole back goes into the throw, it shifts him back onto his heels, and he comes out of it running.
snap("LongSnapPunt", 44, dict(hand_L=(.095, .290, .640), hand_R=(-.095, .310, .620), pelvis=(.0, .160, -.255), foot_L=(.335, .010, 0, -4), foot_R=(-.335, .040, 0, -3)),
     dict(pelvis=(.0, .040, -.260), pelvis_pitch=22, chest_pitch=42, head_pitch=2, hand_L=(.200, -.380, 1.050), hand_R=(-.200, -.370, 1.040)),
     over(BLOCK, pelvis=(.0, -.020, -.190), chest_pitch=25, hand_L=(.190, -.400, 1.180), hand_R=(-.190, -.390, 1.170)), hurry=2)

# --- Holding it -----------------------------------------------------------------------------------------------------

# He is 0.70 m to the right of the spot and 0.15 behind it, square to the line, so the spot is at his left knee.
SPOT = (.700, -.150)
FINGER = (SPOT[0] - .125, SPOT[1] + .015, .330)
KNEEL = pose(pelvis=(.150, -.060, -.490), pelvis_pitch=8, pelvis_bank=7, pelvis_yaw=14, chest_pitch=27, chest_bank=12, chest_yaw=20, head_pitch=4, head_yaw=6,
             foot_L=(.300, -.330, 0, 0), foot_R=(-.080, .380, 0, 72), foot_yaw=(-8, 6), hand_L=(FINGER[0] - .015, FINGER[1] - .030, .300), hand_R=(.350, -.500, .760),
             elbows=((.55, .55, -.25), (-.55, .30, -.65)), palms=((-.20, .20, -.95), (.55, -.80, .20)), knee_pole=(0, -.85, -.53))


def kneeling(frames=120, count=6):
    keys = []
    for i in range(count + 1):
        slow, quick = sin(2 * pi * i / count), sin(4 * pi * i / count)
        keys.append((round(frames * i / count), over(KNEEL, chest_pitch=27 + 1.2 * quick, head_yaw=6 + 5 * slow, head_pitch=4 + 2 * max(0.0, -slow),
                                                    hand_R=(.350, -.500 - .008 * slow, .760 + .010 * quick))))
    keys[-1] = (frames, keys[0][1])
    return keys


clip("HolderKneel", 120, {"Set": 1}, kneeling(), loop=True)
# Down: left fingertip on the point of it, the other hand gone, head over it.
SPOTTED = over(KNEEL, pelvis=(.185, -.055, -.500), chest_pitch=35, chest_bank=20, chest_yaw=28, head_pitch=28, head_yaw=24, hand_L=FINGER, hand_R=(.240, -.340, .610),
               elbows=((.45, .70, .10), (-.55, .30, -.65)), palms=((-.10, .10, -.98), (.60, -.30, -.60)))
BOTH = ((-.70, -.20, .30), (.80, -.20, .20))


def hold(name, reach, caught, frames=92, late=0, extra=(), left_name=None, **marks):
    """In his hands on 23, on the spot by 39 with the laces turned away on the way down, and nothing moves until it is gone."""
    down = 39 + late
    clip(name, frames + late, {"Catch": 23, "Down": down, "Set": down + 6, **marks}, [
        (0, KNEEL),
        (12, over(KNEEL, chest_yaw=24, head_yaw=10, **reach)),
        (21, over(KNEEL, **caught)), (24, over(KNEEL, **caught)), *extra,
        # Right hand on the back of it turns the laces out as the left goes to the top.
        (down - 8, over(KNEEL, pelvis=(.175, -.055, -.495), chest_pitch=33, chest_bank=18, chest_yaw=27, head_pitch=20, head_yaw=22, hand_L=(.600, -.180, .430), hand_R=(.590, -.080, .330), palms=BOTH)),
        (down, over(SPOTTED, hand_R=(.575, -.060, .240), palms=((-.10, .10, -.98), (.85, -.35, .10)))),
        (down + 6, over(SPOTTED, hand_R=(.420, -.200, .400))),
        (down + 14, SPOTTED), (frames + late, over(SPOTTED, chest_pitch=36))], left_name=left_name)


hold("HolderReceive", dict(hand_L=(.560, -.330, .620), hand_R=(.450, -.420, .690)),
     dict(chest_yaw=26, chest_bank=14, chest_pitch=29, head_pitch=10, head_yaw=18, hand_L=(.610, -.210, .580), hand_R=(.545, -.230, .570), palms=BOTH))
hold("HolderReceiveHigh", dict(hand_L=(.560, -.330, 1.000), hand_R=(.450, -.400, 1.020)),
     dict(pelvis=(.190, -.090, -.330), pelvis_pitch=3, chest_yaw=26, chest_bank=10, chest_pitch=6, head_pitch=-20, head_yaw=18, hand_L=(.640, -.200, 1.370), hand_R=(.560, -.220, 1.370),
          palms=((-.60, -.75, .15), (.60, -.75, .15)), elbows=((.70, -.10, -.30), (-.40, -.30, -.60))), late=9,
     extra=[(32, over(KNEEL, pelvis=(.180, -.070, -.420), chest_yaw=26, chest_bank=14, chest_pitch=20, head_pitch=6, head_yaw=20, hand_L=(.620, -.200, .920), hand_R=(.560, -.200, .900), palms=BOTH))])
hold("HolderReceiveLow", dict(hand_L=(.560, -.360, .330), hand_R=(.460, -.420, .360), chest_pitch=36),
     dict(pelvis=(.190, -.070, -.520), chest_yaw=28, chest_bank=21, chest_pitch=44, head_pitch=34, head_yaw=18, hand_L=(.620, -.230, .170), hand_R=(.550, -.260, .160),
          palms=((-.30, -.40, .85), (.30, -.40, .85))), late=9,
     extra=[(32, over(KNEEL, pelvis=(.180, -.060, -.505), chest_yaw=28, chest_bank=19, chest_pitch=38, head_pitch=28, head_yaw=20, hand_L=(.610, -.200, .400), hand_R=(.560, -.190, .360), palms=BOTH))])
# Away from him, on the kicker's side: he has to go and get it.
hold("HolderReceiveWide", dict(hand_L=(.760, -.340, .600), hand_R=(.560, -.420, .640)),
     dict(pelvis=(.330, -.090, -.450), pelvis_bank=14, chest_yaw=38, chest_bank=30, chest_pitch=30, head_pitch=8, head_yaw=34, hand_L=(1.060, -.200, .600), hand_R=(.960, -.240, .580), palms=BOTH,
          foot_L=(.560, -.330, 0, 0)), late=9,
     extra=[(33, over(KNEEL, pelvis=(.250, -.060, -.475), chest_yaw=32, chest_bank=22, chest_pitch=32, head_pitch=18, head_yaw=26, hand_L=(.830, -.180, .500), hand_R=(.760, -.170, .470), palms=BOTH,
                      foot_L=(.440, -.330, .02, 0)))])
# Into his chest: elbows out of the way, and back out to the spot.
hold("HolderReceiveTight", dict(hand_L=(.360, -.440, .640), hand_R=(.200, -.460, .660)),
     dict(pelvis=(.080, .000, -.480), chest_yaw=4, chest_bank=-2, chest_pitch=20, head_pitch=16, head_yaw=4, hand_L=(.230, -.350, .620), hand_R=(.060, -.360, .620), palms=BOTH), late=9,
     extra=[(33, over(KNEEL, pelvis=(.140, -.040, -.490), chest_yaw=18, chest_bank=10, chest_pitch=28, head_pitch=20, head_yaw=18, hand_L=(.480, -.240, .520), hand_R=(.390, -.230, .500), palms=BOTH))])
# Through his hands, off his knee, and he grabs it on the way back up.
hold("HolderBobble", dict(hand_L=(.560, -.330, .620), hand_R=(.450, -.420, .690)),
     dict(chest_yaw=26, chest_bank=14, chest_pitch=29, head_pitch=10, head_yaw=18, hand_L=(.620, -.210, .580), hand_R=(.530, -.230, .570), palms=BOTH), late=16,
     extra=[(29, over(KNEEL, chest_yaw=26, chest_bank=16, chest_pitch=32, head_pitch=22, head_yaw=18, hand_L=(.700, -.260, .480), hand_R=(.440, -.300, .460), palms=((-.60, .0, .60), (.60, .0, .60)))),
            (36, over(KNEEL, chest_yaw=27, chest_bank=18, chest_pitch=35, head_pitch=24, head_yaw=20, hand_L=(.630, -.200, .560), hand_R=(.550, -.210, .530), palms=BOTH))], Fumble=26)
# Gone: the finger comes up off it, he sits back out of the leg's way and turns to watch.
clip("HolderRelease", 66, {"Clear": 4, "Watch": 20, "Up": 52}, [
    (0, SPOTTED),
    (4, over(SPOTTED, hand_L=(.430, -.030, .560), chest_bank=12, chest_yaw=20, head_pitch=14, head_yaw=14)),
    (12, over(KNEEL, chest_bank=2, chest_yaw=6, chest_pitch=20, head_pitch=-6, head_yaw=2, hand_L=(.360, -.150, .800), hand_R=(-.060, -.420, .760))),
    (24, over(KNEEL, pelvis=(.110, -.030, -.460), chest_bank=0, chest_yaw=2, chest_pitch=13, head_pitch=-18, head_yaw=0, hand_L=(.320, -.300, .800), hand_R=(-.080, -.420, .780))),
    (40, pose(pelvis=(.090, -.110, -.300), pelvis_pitch=16, chest_pitch=28, head_pitch=-10, foot_L=(.300, -.330, 0, 0), foot_R=(-.060, .280, 0, 48), hand_L=(.330, -.440, .860), hand_R=(-.180, -.330, .900),
              knee_pole=(0, -.95, -.30))),
    (54, pose(pelvis=(.060, -.080, -.140), pelvis_pitch=8, chest_pitch=17, head_pitch=-13, foot_L=(.300, -.330, 0, 4), foot_R=(-.050, .110, .040, 20), hand_L=(.300, -.230, .990), hand_R=(-.260, -.200, .990))),
    (66, pose(pelvis=(.050, -.100, -.085), pelvis_pitch=4, chest_pitch=11, head_pitch=-12, foot_L=(.250, -.230, 0, 0), foot_R=(-.120, -.030, 0, 0), hand_L=(.285, -.170, .950), hand_R=(-.250, -.160, .955)))])

# --- Getting a hand on it -------------------------------------------------------------------------------------------

LOAD = pose(pelvis=(.0, .020, -.330), pelvis_pitch=18, chest_pitch=34, head_pitch=-10, foot_L=(.210, -.050, 0, 6), foot_R=(-.210, .070, 0, 8), hand_L=(.330, .080, .960), hand_R=(-.330, .080, .960),
            elbows=SWING, palms=LOOSE)
# Thirty-four ticks off the ground, both arms straight up through the lane, and it lands him where he took off.
clip("KickBlockJump", 44, {"Off": 3, "Top": 17, "Down": 34}, [
    (0, LOAD),
    (4, pose(pelvis=(.0, -.030, .060), pelvis_pitch=2, chest_pitch=6, head_pitch=-22, foot_L=(.170, .060, .080, 40), foot_R=(-.170, .110, .070, 44), hand_L=(.240, -.330, 1.800), hand_R=(-.240, -.330, 1.800),
             elbows=((.70, -.20, .20), (-.70, -.20, .20)), palms=TARGET)),
    (10, pose(pelvis=(.0, -.040, .330), pelvis_pitch=-2, chest_pitch=0, head_pitch=-18, foot_L=(.160, .130, .330, 44), foot_R=(-.160, .200, .300, 50), hand_L=(.190, -.230, 2.350), hand_R=(-.190, -.230, 2.350),
              elbows=((.60, -.20, .50), (-.60, -.20, .50)), palms=TARGET)),
    (17, pose(pelvis=(.0, -.040, .420), pelvis_pitch=-3, chest_pitch=-2, head_pitch=-14, foot_L=(.160, .150, .420, 42), foot_R=(-.160, .220, .390, 48), hand_L=(.170, -.210, 2.440), hand_R=(-.170, -.210, 2.440),
              elbows=((.60, -.20, .50), (-.60, -.20, .50)), palms=TARGET)),
    (25, pose(pelvis=(.0, -.030, .260), pelvis_pitch=2, chest_pitch=6, head_pitch=-10, foot_L=(.180, .040, .250, 26), foot_R=(-.180, .110, .230, 30), hand_L=(.270, -.300, 2.080), hand_R=(-.270, -.300, 2.080),
              elbows=((.70, -.10, .10), (-.70, -.10, .10)), palms=TARGET)),
    (34, pose(pelvis=(.0, .000, -.120), pelvis_pitch=9, chest_pitch=18, head_pitch=-10, foot_L=(.200, -.040, 0, 10), foot_R=(-.200, .060, 0, 12), hand_L=(.380, -.250, 1.500), hand_R=(-.380, -.250, 1.500), elbows=OPEN, palms=DOWNWARD)),
    (38, pose(pelvis=(.0, .010, -.240), pelvis_pitch=14, chest_pitch=26, head_pitch=-12, foot_L=(.200, -.040, 0, 0), foot_R=(-.200, .060, 0, 0), hand_L=(.370, -.200, 1.190), hand_R=(-.370, -.200, 1.190), elbows=SWING, palms=DOWNWARD)),
    (44, pose(pelvis=(.0, .0, -.150), pelvis_pitch=8, chest_pitch=18, head_pitch=-12, hand_L=(.310, -.210, 1.050), hand_R=(-.310, -.210, 1.050), foot_L=(.200, -.040, 0, 0), foot_R=(-.200, .060, 0, 0)))], left=False)
# Laid out across the front of the punter, hands to where it leaves the foot.
clip("PuntBlockReach", 34, {"Reach": 6, "Block": 11}, [
    (0, pose(pelvis_pitch=9, chest_pitch=20, hand_L=(.300, -.200, 1.050), hand_R=(-.300, -.200, 1.050), elbows=SWING)),
    (6, pose(pelvis=(.0, -.060, -.150), pelvis_pitch=14, chest_pitch=30, head_pitch=6, hand_L=(.200, -.560, 1.420), hand_R=(-.200, -.560, 1.400), elbows=((.62, -.10, -.40), (-.62, -.10, -.40)), palms=TARGET)),
    (12, pose(pelvis=(.0, -.110, -.150), pelvis_pitch=20, chest_pitch=43, head_pitch=22, hand_L=(.090, -.760, 1.190), hand_R=(-.090, -.760, 1.180), elbows=((.62, -.10, -.40), (-.62, -.10, -.40)), palms=TARGET)),
    (20, pose(pelvis=(.0, -.060, -.190), pelvis_pitch=18, chest_pitch=40, head_pitch=16, hand_L=(.300, -.620, 1.040), hand_R=(-.300, -.610, 1.030), elbows=OPEN, palms=DOWNWARD)),
    (34, pose(pelvis_pitch=9, chest_pitch=22, hand_L=(.300, -.260, 1.050), hand_R=(-.300, -.200, 1.050), elbows=SWING))], left=False)
