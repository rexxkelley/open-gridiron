"""The quarterback for the M3 library: stances, signals, taking the snap, the drop, the pocket, throws and pump fakes.

He stands side-on to the line, so a pose is written in his own frame, facing the way his chest does, and ``turn`` swings
the whole of him round to the field.  ``field`` converts a point given in field terms (across to the left of the line he
throws on, ahead towards the target, up) into that frame, which is how hands, hips and strides are placed.

In the pocket and between steps FootworkModifier puts the feet down under him; a throw, a drop step or a snap owns its
legs.  A throw has the ball leave the hand on its ``Release`` frame and part from the off hand on ``Separate``; the client
starts it so that Release falls on the committed tick.

Naming: the base name throws with the right arm.  ``Left`` is the mirror image, for a left-handed passer.
"""

from math import cos, pi, radians, sin

from moves import clip, travel
from line import DOWN
from poses import pose

EASY = ((.46, .10, -.88), (-.46, .10, -.88))
FLARED = ((.74, .02, -.67), (-.74, .02, -.67))
# Palms on either side of the ball.
HOLD = ((-.92, -.18, -.35), (.90, -.22, -.38))
CLOSED = -64.0


def over(base, **changes):
    return dict(base, **changes)


def field(turn, across, ahead, up=0.0):
    """A point in field terms, seen from a body turned by ``turn`` degrees."""
    a = radians(-turn)
    x, y = across, -ahead
    return (x * cos(a) - y * sin(a), x * sin(a) + y * cos(a), up)


# --- The pocket ---------------------------------------------------------------------------------------------------

# Side-on, weight on the insides of both feet, ball up by the back shoulder, eyes downfield over the front one.
POCKET = pose(turn=CLOSED, pelvis=(-.012, .012, -.140), pelvis_pitch=3, chest_pitch=9, chest_yaw=-4, chest_bank=-1,
              head_yaw=60, head_pitch=-3, foot_L=(.235, -.020, 0, 0), foot_R=(-.235, .030, 0, 3), foot_yaw=(12, -10),
              hand_L=(.020, -.275, 1.330), hand_R=(-.130, -.250, 1.310), elbows=EASY, palms=HOLD)
# Somebody is close: lower, elbows in, the ball tight against the breastbone.
ALERT = over(POCKET, pelvis=(-.005, .020, -.215), pelvis_pitch=7, chest_pitch=17, chest_yaw=0, head_yaw=57, head_pitch=-6,
             hand_L=(.045, -.235, 1.200), hand_R=(-.105, -.225, 1.190))
# Going up into the pocket: opened a little, still able to throw off either step.
CLIMB = over(POCKET, turn=-48, pelvis=(.030, -.005, -.185), pelvis_pitch=7, chest_pitch=15, chest_yaw=-9, head_yaw=45,
             hand_L=(.030, -.265, 1.290), hand_R=(-.120, -.240, 1.275))


def alive(base, frames, sway=.010, dip=.008, ball=.012, look=5.0, beats=2, count=8):
    """Standing still the way a passer does: the weight rocks, the ball is patted, the eyes travel."""
    keys = []
    for i in range(count + 1):
        t = 2 * pi * i / count
        slow, fast = sin(t), sin(beats * t + .6)
        x, y, z = base["pelvis"]
        left, right = base["hand_L"], base["hand_R"]
        keys.append((round(frames * i / count), over(
            base, pelvis=(x + sway * slow, y, z + dip * fast), pelvis_bank=base["pelvis_bank"] + 1.2 * slow,
            chest_yaw=base["chest_yaw"] + 2.0 * slow, chest_pitch=base["chest_pitch"] + 1.0 * fast,
            head_yaw=base["head_yaw"] + look * sin(t + 1.1), head_pitch=base["head_pitch"] + .8 * cos(t),
            hand_L=(left[0], left[1] - .3 * ball * fast, left[2] + ball * fast),
            hand_R=(right[0], right[1] - .3 * ball * fast, right[2] + ball * fast))))
    keys[-1] = (frames, keys[0][1])
    return keys


clip("QBPocketIdle", 104, {"Set": 1}, alive(POCKET, 104, beats=3), loop=True)
clip("QBPocketAlert", 66, {"Set": 1}, alive(ALERT, 66, sway=.016, dip=.014, ball=.008, look=8, beats=3), loop=True)
clip("QBPocketClimb", 48, {"Set": 1}, alive(CLIMB, 48, sway=.012, dip=.016, ball=.008, look=4), loop=True)

# --- Throwing -----------------------------------------------------------------------------------------------------

# Where the pocket base has its boots, in field terms.
FRONT, BACK = (.080, .225), (-.075, -.225)


def throw(name, release=20, separate=6, frames=48, start=POCKET, stride=.27, load=.050, drive=.105, sink=-.175,
          cock=(-.300, -.330, 1.640), cock_elbow=(-.55, .62, .55), lay=(-.400, -.200, 1.700), slot=(-.300, .330, 1.840),
          finish=(.060, .520, 1.080), across=(.230, .190, .920), hips=(-68, -52, -20, 4, 16), lag=(-8, -20, -14, 10, 24),
          lean=(8, 4, 10, 22, 30), tilt=(0, -5, -8, -9, -5), follow=True, look=0.0, end=None, off=(.250, .300, 1.330), **timing):
    """One delivery: hands part, weight goes back, front foot goes out, hips lead, chest follows, arm comes last.

    ``hips`` and ``lag`` are the turn of the body and how far the shoulders are behind (or past) it at the load, the
    stride, the whip, the release and the follow-through; positions of the ball hand are in field terms.
    """
    plant = timing.get("plant", max(separate + 3, release - 8))
    whip = timing.get("whip", release - 4)
    loaded = timing.get("loaded", max(separate + 1, plant - 4))
    out, down = release + 6, release + 13
    if follow:
        # Time for two short steps back under himself: the body the ball came from has not gone anywhere.
        frames = max(frames, down + 25)

    def body(turn_, twist, pitch_, bank_, back, height, hand, elbow, palm, front, front_elbow, bend=3):
        x, y, _ = field(turn_, .0, back)
        return pose(pelvis=(x, y, height), pelvis_pitch=bend, chest_pitch=pitch_, chest_bank=bank_, chest_yaw=twist,
                    head_yaw=max(-20, min(66, -turn_ + look)), head_pitch=-4,
                    hand_R=field(turn_, *hand), hand_L=field(turn_, *front),
                    elbows=(front_elbow, elbow), palms=((-.70, -.40, -.60), palm))

    a, b, c, d, e = hips
    keys = [
        (0, start),
        (separate, body(a, lag[0] * .5, lean[0], tilt[0] * .5, -load * .7, sink + .015, (-.210, -.180, 1.430),
                        (-.70, .30, -.45), (.55, -.60, .10), (.110, .110, 1.380), (.62, .05, -.75))),
        (loaded, body(a, lag[0], lean[0], tilt[0], -load, sink, cock, cock_elbow, (.10, -.30, .60), off, (.70, .20, -.45))),
        (plant, body(b, lag[1], lean[1], tilt[1], drive * .45, sink - .010, lay, (-.75, .30, .30), (-.10, -.55, .80),
                     (.230, .250, 1.290), (.75, .35, -.40))),
        (whip, body(c, lag[2], lean[2], tilt[2], drive * .8, sink + .005,
                    (.65 * lay[0] + .35 * slot[0] - .015, .45 * lay[1] + .55 * slot[1] - .10, .45 * lay[2] + .55 * slot[2] + .02),
                    (-.88, -.15, .15), (.05, -.80, .55), (.260, .060, 1.180), (.70, .55, -.35))),
        (release, body(d, lag[3], lean[3], tilt[3], drive, sink + .020, slot, (-.90, -.05, -.10), (.20, -.88, -.30),
                       (.270, -.030, 1.090), (.60, .60, -.45))),
        (out, body(e, lag[4], lean[4], tilt[4], drive * 1.15, sink + .005, finish, (-.80, .10, -.40), (.55, -.30, -.75),
                   (.290, -.060, 1.050), (.58, .60, -.50), bend=6)),
        (down, body(e, lag[4] * .8, lean[4] * .85, tilt[4] * .4, drive * 1.1, sink, across, (-.70, .10, -.70), (.70, .20, -.65),
                    (.300, .000, 1.040), (.60, .50, -.60), bend=6)),
        *([(down + 10, body(e * .4, lag[4] * .3, 17, 0, drive * .8, -.140, (-.200, .250, 1.050), (-.70, .10, -.70), (.70, .20, -.65),
                            (.290, .080, 1.060), (.60, .40, -.68), bend=5))] if follow else []),
        (frames, end or pose(turn=-8, pelvis=field(-8, 0, .055, -.120), pelvis_pitch=3, chest_pitch=11, head_yaw=8,
                             hand_L=(.260, -.200, 1.080), hand_R=(-.230, -.230, 1.090), elbows=FLARED)),
    ]
    left = [(-9, 4 if stride > .08 else separate + 2, *FRONT), (plant, down + 6 if follow else frames + 9, .115, FRONT[1] + stride)]
    back = [(-9, release + 3 if follow else frames + 9, *BACK)]
    if follow:
        left.append((down + 13, frames + 9, .130, .190))
        back += [(down + 3, down + 14, -.150, FRONT[1] + stride - .16), (down + 21, frames + 9, -.150, -.020)]
    turns = [(0, start["turn"]), (separate, a), (loaded, a), (plant, b), (whip, c), (release, d), (out, e), (down, e),
             *([(down + 10, e * .4)] if follow else []), (frames, keys[-1][1]["turn"])]
    clip(name, frames, {"Separate": separate, "Plant": plant, "Release": release, "Follow": out}, travel(
        frames, 0.0, keys, left=left, right=back, turn=turns, lift=.05 + .22 * stride))


# Set in the pocket.  What separates them is how far the arm goes back, how much of the body is in it, where the ball
# comes out and how the arm finishes.
throw("QBThrowQuick", release=13, separate=3, loaded=6, plant=8, whip=10, frames=36, stride=.12, load=.020, drive=.050,
      sink=-.150, cock=(-.300, -.200, 1.600), lay=(-.350, -.110, 1.640), slot=(-.310, .330, 1.740), finish=(-.060, .560, 1.260),
      across=(.080, .360, 1.080), hips=(-58, -42, -22, -8, -2), lag=(-3, -8, -7, 4, 10), lean=(9, 8, 10, 15, 18),
      tilt=(0, -2, -4, -5, -3), follow=False, off=(.190, .200, 1.300),
      end=over(POCKET, turn=-30, head_yaw=28, hand_L=(.200, -.260, 1.150), hand_R=(-.200, -.270, 1.150), elbows=EASY))
throw("QBThrowShort", release=16, separate=4, frames=42, stride=.18, load=.035, drive=.080, sink=-.165,
      cock=(-.300, -.270, 1.620), lay=(-.380, -.160, 1.670), slot=(-.300, .330, 1.800), finish=(.000, .540, 1.150),
      across=(.150, .270, 1.000), hips=(-64, -47, -20, -2, 6), lag=(-5, -14, -10, 6, 16), lean=(8, 6, 10, 18, 23),
      tilt=(0, -4, -6, -7, -4))
throw("QBThrowIntermediate")
throw("QBThrowDeep", release=25, separate=6, loaded=13, plant=17, whip=21, frames=60, stride=.40, load=.095, drive=.160,
      sink=-.215, cock=(-.320, -.400, 1.560), cock_elbow=(-.50, .75, .30), lay=(-.430, -.290, 1.690), slot=(-.270, .260, 1.930),
      finish=(.080, .500, 1.020), across=(.290, .080, .780), hips=(-78, -58, -20, 8, 26), lag=(-14, -28, -18, 14, 32),
      lean=(5, -3, 5, 22, 36), tilt=(3, -4, -11, -14, -8), off=(.300, .340, 1.480))
throw("QBThrowBullet", release=17, separate=4, frames=44, stride=.24, load=.055, drive=.130, sink=-.200,
      cock=(-.300, -.300, 1.580), lay=(-.420, -.200, 1.640), slot=(-.350, .390, 1.760), finish=(.090, .600, 1.020),
      across=(.300, .230, .840), hips=(-68, -44, -10, 8, 22), lag=(-10, -24, -16, 14, 30), lean=(11, 9, 16, 28, 38),
      tilt=(0, -4, -7, -8, -4))
throw("QBThrowTouch", release=19, separate=5, frames=48, stride=.20, load=.040, drive=.075, sink=-.150,
      cock=(-.300, -.260, 1.640), lay=(-.360, -.150, 1.700), slot=(-.260, .290, 1.900), finish=(-.080, .500, 1.420),
      across=(.060, .400, 1.180), hips=(-62, -48, -24, -6, 4), lag=(-5, -12, -9, 3, 10), lean=(6, 2, 5, 11, 15),
      tilt=(1, -3, -6, -8, -5))
throw("QBThrowLob", release=22, separate=6, loaded=11, plant=14, whip=18, frames=54, stride=.24, load=.085, drive=.070,
      sink=-.180, cock=(-.300, -.360, 1.520), cock_elbow=(-.60, .70, .10), lay=(-.360, -.260, 1.650), slot=(-.240, .210, 1.960),
      finish=(-.110, .420, 1.620), across=(.040, .400, 1.250), hips=(-70, -56, -26, -4, 8), lag=(-8, -18, -12, 5, 14),
      lean=(1, -8, -5, 4, 12), tilt=(4, -4, -11, -13, -8), off=(.280, .300, 1.560))
# Turned to the sideline with his feet, not his arm.
throw("QBThrowScreen", release=14, separate=4, loaded=6, plant=9, whip=11, frames=40, stride=.10, load=.025, drive=.030,
      sink=-.130, cock=(-.290, -.180, 1.620), lay=(-.330, -.090, 1.660), slot=(-.250, .280, 1.850), finish=(-.120, .480, 1.420),
      across=(.030, .390, 1.180), hips=(-46, -32, -16, -4, 2), lag=(-3, -8, -6, 2, 6), lean=(5, 3, 5, 9, 12),
      tilt=(0, -2, -4, -5, -3), follow=False, off=(.170, .200, 1.330),
      end=over(POCKET, turn=-20, head_yaw=18, hand_L=(.210, -.250, 1.120), hand_R=(-.210, -.260, 1.120), elbows=EASY))
# Somebody's hands are up in front of him: round the outside, forearm nearly level.
throw("QBThrowSidearm", release=17, separate=4, frames=44, stride=.22, load=.045, drive=.090, sink=-.230,
      cock=(-.400, -.300, 1.360), cock_elbow=(-.60, .70, -.25), lay=(-.520, -.170, 1.330), slot=(-.560, .330, 1.330),
      finish=(.030, .620, 1.130), across=(.280, .270, 1.000), hips=(-66, -44, -14, 6, 20), lag=(-10, -22, -14, 14, 30),
      lean=(14, 14, 18, 22, 26), tilt=(2, 8, 13, 13, 7))
throw("QBThrowLowSlot", release=16, separate=4, frames=42, stride=.16, load=.035, drive=.070, sink=-.180,
      cock=(-.360, -.250, 1.480), cock_elbow=(-.65, .60, .05), lay=(-.460, -.140, 1.500), slot=(-.460, .360, 1.550),
      finish=(.000, .600, 1.200), across=(.200, .290, 1.040), hips=(-62, -42, -16, 0, 12), lag=(-7, -16, -11, 8, 20),
      lean=(10, 9, 13, 18, 23), tilt=(1, 3, 5, 5, 3))
# On his heels: the front foot never gets out, so it is all shoulder and he goes back with it.
throw("QBThrowBackFoot", release=17, separate=4, frames=46, stride=.02, load=.080, drive=-.060, sink=-.150,
      cock=(-.300, -.300, 1.600), lay=(-.380, -.200, 1.690), slot=(-.250, .200, 1.950), finish=(-.050, .430, 1.500),
      across=(.080, .330, 1.180), hips=(-66, -54, -32, -14, -4), lag=(-6, -14, -9, 8, 18), lean=(0, -9, -10, -5, 2),
      tilt=(4, -4, -10, -13, -9), follow=False,
      end=pose(turn=-24, pelvis=field(-24, 0, -.040, -.150), pelvis_pitch=0, chest_pitch=5, head_yaw=22,
               hand_L=(.270, -.250, 1.180), hand_R=(-.230, -.300, 1.170), elbows=FLARED))
# Pulled away to his left as he lets it go, arm coming over the top of a tilted body.
throw("QBThrowFallAway", release=17, separate=4, frames=48, stride=.08, load=.050, drive=-.030, sink=-.170,
      cock=(-.280, -.280, 1.620), lay=(-.320, -.180, 1.720), slot=(-.080, .240, 1.930), finish=(.140, .440, 1.460),
      across=(.240, .260, 1.120), hips=(-60, -46, -22, 2, 16), lag=(-8, -16, -10, 10, 22), lean=(3, -3, -2, 3, 9),
      tilt=(-4, -12, -20, -23, -15), follow=False,
      end=pose(turn=-10, pelvis=field(-10, .050, -.030, -.160), chest_pitch=8, chest_bank=-5, head_yaw=10,
               hand_L=(.360, -.180, 1.150), hand_R=(-.200, -.300, 1.180), elbows=FLARED))
# A man on him: ball never leaves the frame of his body, short push off the ear, already folding round it.
throw("QBThrowPressure", release=12, separate=3, loaded=5, plant=7, whip=9, frames=40, stride=.06, load=.020, drive=.020,
      sink=-.220, cock=(-.250, -.120, 1.500), cock_elbow=(-.70, .30, -.10), lay=(-.290, -.050, 1.520), slot=(-.270, .300, 1.600),
      finish=(-.080, .460, 1.200), across=(.050, .290, 1.020), hips=(-52, -40, -24, -12, -4), lag=(-3, -7, -5, 4, 10),
      lean=(15, 14, 14, 20, 28), tilt=(0, -1, -2, -2, 0), follow=False, off=(.150, .180, 1.250),
      end=over(ALERT, turn=-28, head_yaw=26, hand_L=(.200, -.240, 1.050), hand_R=(-.200, -.250, 1.050), elbows=EASY))
# Out of a back's belly at the last moment: no time to turn, straight up off the hip and gone.
throw("QBThrowPull", release=14, separate=5, loaded=8, plant=10, whip=12, frames=38, stride=.12, load=.020, drive=.055, sink=-.165,
      start=pose(turn=0, pelvis=(.0, -.020, -.165), pelvis_pitch=6, chest_pitch=16, chest_yaw=-20, head_yaw=10, head_pitch=-2,
                 hand_L=(-.060, -.500, 1.110), hand_R=(-.230, -.520, 1.060), elbows=EASY, palms=HOLD),
      cock=(-.300, -.180, 1.590), lay=(-.350, -.090, 1.640), slot=(-.310, .330, 1.750), finish=(-.060, .560, 1.260),
      across=(.080, .360, 1.080), hips=(-46, -40, -22, -8, -2), lag=(-3, -8, -7, 4, 10), lean=(12, 9, 11, 15, 18),
      tilt=(0, -2, -4, -5, -3), follow=False, off=(.190, .200, 1.300),
      end=over(POCKET, turn=-30, head_yaw=28, hand_L=(.200, -.260, 1.150), hand_R=(-.200, -.270, 1.150), elbows=EASY))
# Underhand, a short flip in front of him.
clip("QBThrowShovel", 36, {"Separate": 8, "Release": 13, "Follow": 19}, travel(36, 0.0, [
    (0, POCKET),
    (6, pose(turn=-40, pelvis=(-.010, .000, -.200), pelvis_pitch=8, chest_pitch=20, chest_yaw=-10, head_yaw=38,
             hand_R=(-.200, -.180, 1.020), hand_L=(.030, -.260, 1.080), elbows=EASY, palms=((-.85, -.2, -.4), (.55, -.50, .65)))),
    (13, pose(turn=-14, pelvis=field(-14, 0, .070, -.215), pelvis_pitch=10, chest_pitch=25, chest_yaw=4, head_yaw=12,
              hand_R=(-.130, -.560, 1.090), hand_L=(.200, -.240, 1.080), elbows=EASY, palms=((-.6, -.4, -.6), (.10, -.55, .83)))),
    (19, pose(turn=-8, pelvis=field(-8, 0, .080, -.200), pelvis_pitch=8, chest_pitch=22, chest_yaw=8, head_yaw=8,
              hand_R=(-.100, -.570, 1.280), hand_L=(.250, -.180, 1.080), elbows=EASY, palms=((-.6, -.4, -.6), (.20, -.45, .87)))),
    (36, pose(turn=-8, pelvis=field(-8, 0, .040, -.140), pelvis_pitch=4, chest_pitch=13, head_yaw=8,
              hand_L=(.250, -.220, 1.090), hand_R=(-.230, -.250, 1.100), elbows=EASY)),
], left=[(-9, 3, *FRONT), (10, 45, .110, FRONT[1] + .16)], right=[(-9, 45, *BACK)],
    turn=[(0, CLOSED), (6, -40), (13, -14), (19, -8), (36, -8)]))
# Off a hitch: the back foot comes up under him and he throws as it lands.
throw("QBThrowHitch", release=20, separate=6, frames=50, stride=.32, load=.010, drive=.170, sink=-.175,
      cock=(-.300, -.290, 1.630), slot=(-.300, .380, 1.840), finish=(.070, .580, 1.060), lean=(10, 8, 13, 24, 31))
# Climbing: his weight is already going forward, so it comes out of the legs.
throw("QBThrowStepUp", release=17, separate=4, frames=46, start=CLIMB, stride=.38, load=-.020, drive=.220, sink=-.200,
      cock=(-.290, -.200, 1.620), lay=(-.370, -.080, 1.670), slot=(-.290, .440, 1.790), finish=(.050, .660, 1.080),
      across=(.210, .380, .960), hips=(-50, -36, -12, 6, 14), lag=(-10, -18, -12, 10, 22), lean=(14, 13, 18, 27, 32))

# On the move: played from the ribs up over legs that keep running, so these have no feet of their own.
ROLL = pose(pelvis=(.0, -.030, -.150), pelvis_pitch=7, chest_pitch=16, foot_L=(.190, -.120, 0, 0), foot_R=(-.190, .180, .040, 24),
            hand_L=(.030, -.330, 1.280), hand_R=(-.130, -.300, 1.260), elbows=EASY, palms=HOLD)


def running(name, release, frames, turns, cock, lay, slot, finish, bank=(0, 0, 0, 0), lean=(14, 10, 16, 22), off=(.330, -.300, 1.300),
            separate=4):
    """``turns``: the shoulders at the cock, the lay-back, the release and the follow-through, from the way he runs."""
    whip = release - 4
    clip(name, frames, {"Separate": separate, "Release": release, "Follow": release + 6}, [
        (0, ROLL),
        (separate + 1, over(ROLL, chest_yaw=turns[0] * .7, chest_bank=bank[0], chest_pitch=lean[0], head_yaw=turns[0] * .3,
                            hand_R=cock, hand_L=off, elbows=((.70, .05, -.60), (-.70, .50, .10)), palms=(HOLD[0], (.30, -.40, .60)))),
        (whip, over(ROLL, pelvis_yaw=turns[1] * .2, chest_yaw=turns[1], chest_bank=bank[1], chest_pitch=lean[1], head_yaw=turns[1] * .2,
                    hand_R=lay, hand_L=(off[0] + .05, off[1] + .12, off[2] - .06), elbows=((.75, .30, -.50), (-.85, .35, .25)),
                    palms=(HOLD[0], (-.10, -.50, .80)))),
        (release, over(ROLL, pelvis_yaw=turns[2] * .2, chest_yaw=turns[2], chest_bank=bank[2], chest_pitch=lean[2], head_yaw=turns[2] * .3,
                       hand_R=slot, hand_L=(.330, -.080, 1.120), elbows=((.62, .55, -.50), (-.90, -.05, -.05)),
                       palms=((-.6, -.3, -.7), (.20, -.88, -.30)))),
        (release + 6, over(ROLL, chest_yaw=turns[3], chest_bank=bank[3], chest_pitch=lean[3], head_yaw=turns[3] * .4, hand_R=finish,
                           hand_L=(.330, .020, 1.080), elbows=((.55, .60, -.55), (-.80, .10, -.40)), palms=((-.5, -.3, -.8), (.55, -.30, -.75)))),
        (frames, pose(pelvis=(.0, -.030, -.120), pelvis_pitch=6, chest_pitch=16, foot_L=ROLL["foot_L"], foot_R=ROLL["foot_R"],
                      hand_L=(.270, -.120, 1.080), hand_R=(-.260, -.300, 1.180))),
    ])


# Rolling to his throwing side: shoulders get round to the target and stay there.
running("QBThrowRollout", 17, 42, (-34, -30, 6, 20), (-.360, .020, 1.560), (-.440, .040, 1.640), (-.320, -.420, 1.800), (-.030, -.560, 1.180),
        bank=(0, -3, -6, -4))
# Rolling away from it: he has to turn back over his front shoulder, so the arm works across a body going the other way.
running("QBThrowAcrossBody", 17, 42, (-58, -52, -18, 2), (-.330, .110, 1.540), (-.400, .120, 1.640), (-.260, -.400, 1.840), (.040, -.560, 1.220),
        bank=(3, 1, -8, -6), lean=(10, 4, 10, 17), off=(.360, -.180, 1.340))
# At a sprint: no time to turn, all wrist and forearm.
running("QBThrowOnTheRun", 13, 34, (-18, -16, 8, 14), (-.330, -.060, 1.540), (-.390, -.040, 1.580), (-.330, -.460, 1.690), (-.080, -.560, 1.230),
        bank=(0, -2, -4, -3), lean=(18, 17, 21, 24), separate=3)

# --- Fakes and getting rid of it ------------------------------------------------------------------------------------


def pump(name, frames, stop, cock, lay, checked, stride, hips, lag, lean):
    """The first half of a throw, then the arm is pulled down and the off hand comes back to the ball."""
    plant = stop - 5
    keys = [
        (0, POCKET),
        (4, pose(turn=hips[0], pelvis=field(hips[0], 0, -.030, -.165), pelvis_pitch=3, chest_pitch=lean[0], chest_yaw=lag[0] * .6,
                 head_yaw=min(66, -hips[0]), head_pitch=-4, hand_R=field(hips[0], -.220, -.170, 1.440), hand_L=field(hips[0], .110, .120, 1.360),
                 elbows=((.62, .05, -.75), (-.70, .30, -.45)), palms=((-.70, -.40, -.60), (.50, -.55, .20)))),
        (plant - 3, pose(turn=hips[0], pelvis=field(hips[0], 0, -.045, -.180), pelvis_pitch=3, chest_pitch=lean[0], chest_yaw=lag[0],
                         head_yaw=min(66, -hips[0]), head_pitch=-4, hand_R=field(hips[0], *cock), hand_L=field(hips[0], .210, .270, 1.330),
                         elbows=((.70, .20, -.45), (-.55, .62, .55)), palms=((-.70, -.40, -.60), (.10, -.30, .60)))),
        (plant, pose(turn=hips[1], pelvis=field(hips[1], 0, .030, -.185), pelvis_pitch=3, chest_pitch=lean[1], chest_yaw=lag[1],
                     head_yaw=min(66, -hips[1]), head_pitch=-4, hand_R=field(hips[1], *lay), hand_L=field(hips[1], .230, .220, 1.270),
                     elbows=((.75, .35, -.40), (-.75, .30, .30)), palms=((-.70, -.40, -.60), (-.10, -.55, .80)))),
        (stop, pose(turn=hips[2], pelvis=field(hips[2], 0, .060, -.185), pelvis_pitch=4, chest_pitch=lean[2], chest_yaw=lag[2],
                    head_yaw=min(66, -hips[2]), head_pitch=-4, hand_R=field(hips[2], *checked), hand_L=field(hips[2], .180, .200, 1.220),
                    elbows=((.70, .40, -.45), (-.85, .10, .05)), palms=((-.80, -.40, -.40), (.10, -.80, .40)))),
        (stop + 7, pose(turn=hips[2] - 12, pelvis=field(hips[2] - 12, 0, .020, -.190), pelvis_pitch=5, chest_pitch=13, chest_yaw=-4,
                        head_yaw=min(66, 12 - hips[2]), head_pitch=-5, hand_L=(.030, -.300, 1.290), hand_R=(-.120, -.300, 1.330),
                        elbows=EASY, palms=HOLD)),
        (frames, POCKET),
    ]
    clip(name, frames, {"Separate": 4, "Stop": stop, "Regrip": stop + 7}, travel(
        frames, 0.0, keys, left=[(-9, 4, *FRONT), (plant, stop + 9, .100, FRONT[1] + stride), (frames - 4, frames + 9, *FRONT)],
        right=[(-9, frames + 9, *BACK)], lift=.035 + .12 * stride,
        turn=[(0, CLOSED), (4, hips[0]), (plant - 3, hips[0]), (plant, hips[1]), (stop, hips[2]), (stop + 7, hips[2] - 12), (frames, CLOSED)]))


pump("QBPumpShort", 40, 13, (-.300, -.240, 1.610), (-.370, -.130, 1.660), (-.330, .130, 1.700), .11, (-62, -46, -34), (-5, -13, -6), (9, 7, 12))
pump("QBPumpDeep", 58, 21, (-.310, -.360, 1.590), (-.420, -.260, 1.690), (-.360, .040, 1.830), .26, (-72, -54, -36), (-12, -24, -14), (6, 0, 4))
# Nobody to throw to: up on his toes and it goes high over the man on the sideline.
throw("QBThrowAway", release=15, separate=4, frames=42, stride=.10, load=.030, drive=.040, sink=-.110,
      cock=(-.290, -.200, 1.620), lay=(-.340, -.110, 1.700), slot=(-.300, .270, 1.960), finish=(-.140, .480, 1.560),
      across=(.030, .390, 1.200), hips=(-52, -36, -14, 2, 8), lag=(-4, -10, -8, 4, 10), lean=(4, -2, -1, 4, 9),
      tilt=(0, -3, -7, -8, -5), follow=False, off=(.190, .210, 1.360),
      end=pose(turn=-10, pelvis_pitch=2, chest_pitch=9, head_yaw=10, hand_L=(.250, -.210, 1.090), hand_R=(-.230, -.250, 1.110),
               elbows=FLARED))

# --- The drop ------------------------------------------------------------------------------------------------------

# Hips turned past the sideline and crossing over, shoulders still half round, ball riding by the back shoulder.
RETREAT = pose(turn=-96, pelvis=(-.030, -.010, -.185), pelvis_pitch=6, chest_pitch=12, chest_yaw=20, chest_bank=-2, head_yaw=76,
               head_pitch=-3, hand_L=(.010, -.290, 1.300), hand_R=(-.135, -.250, 1.290), elbows=EASY, palms=HOLD)
clip("QBDropCross", 44, {"Reach": 1, "Cross": 23}, travel(44, -2.4, [
    (0, over(RETREAT, pelvis=(-.030, -.015, -.225), chest_yaw=24)),
    (11, over(RETREAT, pelvis=(-.030, -.005, -.170), chest_yaw=20, hand_L=(.010, -.290, 1.315), hand_R=(-.135, -.250, 1.305))),
    (22, over(RETREAT, pelvis=(-.030, -.010, -.225), pelvis_yaw=-9, chest_yaw=14, chest_bank=1)),
    (33, over(RETREAT, pelvis=(-.030, -.005, -.175), pelvis_yaw=-5, chest_yaw=18, hand_L=(.010, -.290, 1.315), hand_R=(-.135, -.250, 1.305))),
    (44, over(RETREAT, pelvis=(-.030, -.015, -.225), chest_yaw=24)),
], left=[(-22, -4, .075, -.02), (22, 40, .075, -.02), (66, 84, .075, -.02)], right=[(-44, -26, -.075, -.02), (0, 18, -.075, -.02), (44, 62, -.075, -.02)],
    turn=[(0, -96), (44, -96)], lift=.12, clear=.012), loop=True)

# Played from the hips up over feet that FootworkModifier is placing.
# The last step: he sits into the back leg, the ball settles, and he comes back up over the middle ready to go.
clip("QBSet", 24, {"Sit": 8, "Ready": 18}, [
    (0, over(POCKET, pelvis=(-.040, .010, -.170), chest_yaw=-6)),
    (8, over(POCKET, pelvis=(-.080, .015, -.225), pelvis_pitch=5, pelvis_bank=-3, chest_pitch=13, chest_bank=3, chest_yaw=-9,
             hand_L=(-.030, -.275, 1.235), hand_R=(-.180, -.245, 1.225))),
    (17, over(POCKET, pelvis=(.010, .010, -.130), chest_bank=-2, hand_L=(.020, -.285, 1.360), hand_R=(-.130, -.260, 1.345))),
    (24, POCKET),
])
# Up into the throw: weight comes off the back leg and over the front one.
clip("QBHitch", 24, {"Gather": 6, "Up": 13}, [
    (0, POCKET),
    (6, over(POCKET, pelvis=(.010, .005, -.190), pelvis_pitch=5, chest_pitch=12, chest_bank=1, hand_L=(.015, -.280, 1.290), hand_R=(-.135, -.250, 1.275))),
    (13, over(POCKET, pelvis=(.050, -.005, -.115), pelvis_bank=3, chest_pitch=9, chest_yaw=-8, chest_bank=-4, head_yaw=62,
              hand_L=(.025, -.285, 1.385), hand_R=(-.125, -.265, 1.375))),
    (24, POCKET),
])
# Under an arm: straight down, ball covered, and up again looking.
clip("QBDuck", 34, {"Under": 10, "Up": 24}, [
    (0, ALERT),
    (10, pose(turn=-50, pelvis=(-.020, .030, -.420), pelvis_pitch=22, chest_pitch=48, chest_yaw=8, head_yaw=40, head_pitch=14,
              hand_L=(.060, -.330, .900), hand_R=(-.070, -.310, .870), elbows=EASY, palms=HOLD, foot_L=(.300, -.080, 0, 6),
              foot_R=(-.290, .140, 0, 16))),
    (16, pose(turn=-46, pelvis=(.020, .010, -.400), pelvis_pitch=20, chest_pitch=42, chest_yaw=-2, head_yaw=42, head_pitch=6,
              hand_L=(.060, -.340, .920), hand_R=(-.070, -.320, .900), elbows=EASY, palms=HOLD, foot_L=(.300, -.080, 0, 6),
              foot_R=(-.290, .140, 0, 16))),
    (34, ALERT),
])
# A shoulder pulled away from a reaching man on his back side; the front foot is already going the other way.
clip("QBSlip", 30, {"Away": 9}, [
    (0, ALERT),
    (9, over(ALERT, turn=-84, pelvis=(.070, .020, -.270), pelvis_bank=9, chest_pitch=22, chest_bank=16, chest_yaw=14, head_yaw=70,
             hand_L=(.120, -.270, 1.120), hand_R=(-.020, -.290, 1.090))),
    (18, over(ALERT, turn=-52, pelvis=(.050, .000, -.235), pelvis_bank=4, chest_bank=6, chest_yaw=-6, head_yaw=50)),
    (30, ALERT),
])
# Caught: chin down, both arms round it.
clip("QBBrace", 26, {"Cover": 6}, [
    (0, ALERT),
    (6, pose(turn=-46, pelvis=(.000, .010, -.270), pelvis_pitch=14, chest_pitch=36, chest_yaw=4, head_yaw=28, head_pitch=20,
             hand_L=(-.030, -.270, 1.060), hand_R=(-.060, -.240, .960), elbows=((.50, -.10, -.86), (-.50, -.10, -.86)),
             palms=((-.70, .55, -.45), (.45, .80, .40)))),
    (26, pose(turn=-40, pelvis=(.000, .000, -.290), pelvis_pitch=16, chest_pitch=39, chest_yaw=2, head_yaw=24, head_pitch=22,
              hand_L=(-.030, -.270, 1.030), hand_R=(-.060, -.240, .930), elbows=((.50, -.10, -.86), (-.50, -.10, -.86)),
              palms=((-.70, .55, -.45), (.45, .80, .40)))),
])
# Gone: the ball drops out of both hands into the crook of his arm as he turns his shoulders upfield.
clip("QBTuck", 26, {"Down": 8, "Tucked": 16}, [
    (0, over(ROLL, chest_yaw=-20, head_yaw=-4)),
    (8, over(ROLL, pelvis=(.0, -.050, -.170), chest_pitch=22, chest_yaw=-8, hand_L=(.030, -.330, 1.130), hand_R=(-.140, -.300, 1.110))),
    (16, over(ROLL, pelvis=(.0, -.050, -.150), chest_pitch=23, chest_yaw=8, right_tuck=1.0, hand_L=(.200, -.340, 1.120),
              hand_R=(-.170, -.310, 1.120))),
    (26, over(ROLL, pelvis=(.0, -.040, -.130), chest_pitch=20, chest_yaw=-6, right_tuck=1.0, hand_L=(.300, -.130, 1.070),
              hand_R=(-.170, -.310, 1.140))),
])
# Rolling out still a passer: both hands on it, chest open to the field, eyes working.
clip("QBRollLook", 40, {"Set": 1}, [
    (at, over(ROLL, pelvis_yaw=0, chest_yaw=-24 + 4 * sin(2 * pi * at / 40), chest_pitch=14 + 1.5 * sin(4 * pi * at / 40), head_yaw=-6 + 7 * sin(2 * pi * at / 40 + .9),
              hand_L=(-.020, -.330, 1.290 + .012 * sin(4 * pi * at / 40)), hand_R=(-.175, -.285, 1.275 + .012 * sin(4 * pi * at / 40))))
    for at in (0, 5, 10, 15, 20, 25, 30, 35, 40)], loop=True)

# --- Before the snap -----------------------------------------------------------------------------------------------

READY = ((-.62, -.52, .30), (.62, -.52, .30))
GUN = pose(pelvis=(.0, .020, -.165), pelvis_pitch=8, chest_pitch=19, head_pitch=-4, foot_L=(.225, -.075, 0, 0), foot_R=(-.225, .055, 0, 6),
           foot_yaw=(9, -9), hand_L=(.120, -.390, 1.080), hand_R=(-.120, -.385, 1.070), elbows=EASY, palms=READY)
UNDER = pose(pelvis=(.0, .060, -.225), pelvis_pitch=16, chest_pitch=30, head_pitch=-6, foot_L=(.215, -.050, 0, 2), foot_R=(-.215, .100, 0, 10),
             foot_yaw=(8, -8), hand_L=(.030, -.420, .800), hand_R=(-.020, -.415, .885), elbows=DOWN,
             palms=((-.15, .10, .98), (.15, -.05, -.98)))
clip("QBShotgun", 132, {"Set": 1}, alive(GUN, 132, sway=.012, dip=.006, ball=.010, look=16, beats=2, count=10), loop=True, left=False)
clip("QBUnderCenter", 132, {"Set": 1}, alive(UNDER, 132, sway=.004, dip=.004, ball=.002, look=20, beats=2, count=10), loop=True, left=False)


def gesture(name, frames, phases, keys, left=True):
    clip(name, frames, phases, [(0, GUN), *[(at, over(GUN, **change)) for at, change in keys], (frames, GUN)], left=left)


# Walks his eyes across the front, then the safeties, and nods to himself.
gesture("QBSurvey", 150, {"One": 24, "Two": 72, "Deep": 112}, [
    (24, dict(head_yaw=-44, chest_yaw=-9, head_pitch=-2)), (44, dict(head_yaw=-40, chest_yaw=-8, pelvis=(-.015, .020, -.160))),
    (72, dict(head_yaw=46, chest_yaw=9, head_pitch=-2)), (92, dict(head_yaw=42, chest_yaw=8, pelvis=(.015, .020, -.160))),
    (112, dict(head_yaw=4, head_pitch=-12, chest_pitch=15)), (130, dict(head_yaw=0, head_pitch=3))], left=False)
# There is the one: arm straight at him, held, a jab, and back.
gesture("QBPoint", 78, {"Out": 14, "Jab": 38}, [
    (6, dict(hand_R=(-.250, -.330, 1.250), chest_yaw=4, head_yaw=-10)),
    (14, dict(chest_yaw=16, chest_pitch=15, head_yaw=-16, hand_R=(-.330, -.640, 1.420), elbows=((.46, .10, -.88), (-.80, .10, -.50)), palms=(READY[0], (.20, -.20, -.95)))),
    (30, dict(chest_yaw=14, chest_pitch=15, head_yaw=-18, hand_R=(-.330, -.610, 1.400), elbows=((.46, .10, -.88), (-.80, .10, -.50)), palms=(READY[0], (.20, -.20, -.95)))),
    (38, dict(chest_yaw=18, chest_pitch=16, head_yaw=-18, hand_R=(-.340, -.655, 1.400), elbows=((.46, .10, -.88), (-.80, .10, -.50)), palms=(READY[0], (.20, -.20, -.95)))),
    (52, dict(chest_yaw=12, head_yaw=-8, hand_R=(-.320, -.560, 1.360), elbows=((.46, .10, -.88), (-.80, .10, -.50)), palms=(READY[0], (.20, -.20, -.95)))),
    (64, dict(hand_R=(-.200, -.380, 1.150)))])
# Changing the play: hands round his mouth to one side, then the other.
MOUTH = dict(hand_L=(.125, -.215, 1.500), hand_R=(-.125, -.215, 1.500), elbows=((.78, -.15, -.60), (-.78, -.15, -.60)), palms=((-.80, .20, .30), (.80, .20, .30)))
gesture("QBAudible", 126, {"Right": 30, "Left": 76}, [
    (16, dict(MOUTH, chest_yaw=-14, head_yaw=-30, chest_pitch=12)), (30, dict(MOUTH, chest_yaw=-24, head_yaw=-52, chest_pitch=17, head_pitch=2)),
    (48, dict(MOUTH, chest_yaw=-20, head_yaw=-46, chest_pitch=12)), (64, dict(MOUTH, chest_yaw=16, head_yaw=34, chest_pitch=12)),
    (76, dict(MOUTH, chest_yaw=24, head_yaw=52, chest_pitch=17, head_pitch=2)), (98, dict(MOUTH, chest_yaw=18, head_yaw=44, chest_pitch=12)),
    (112, dict(hand_L=(.180, -.330, 1.250), hand_R=(-.180, -.330, 1.250)))], left=False)
# Sliding the line: taps the hip on that side and waves them across.
gesture("QBProtection", 84, {"Tap": 14, "Wave": 36}, [
    (8, dict(hand_R=(-.330, -.190, 1.000), chest_yaw=-4, head_yaw=-14)), (14, dict(hand_R=(-.270, -.090, .960), chest_yaw=-7, head_yaw=-18)),
    (24, dict(hand_R=(-.180, -.480, 1.180), chest_yaw=6, head_yaw=-16)),
    (36, dict(hand_R=(-.620, -.300, 1.260), chest_yaw=-14, head_yaw=-24, elbows=((.46, .10, -.88), (-.60, .45, -.65)), palms=(READY[0], (-.60, -.70, -.20)))),
    (46, dict(hand_R=(-.230, -.480, 1.200), chest_yaw=4, head_yaw=-18)),
    (58, dict(hand_R=(-.600, -.300, 1.240), chest_yaw=-12, head_yaw=-20, elbows=((.46, .10, -.88), (-.60, .45, -.65)), palms=(READY[0], (-.60, -.70, -.20)))),
    (70, dict(hand_R=(-.250, -.370, 1.100)))])
# The silent count: knee up, foot down, and the ball comes.
gesture("QBLegLift", 46, {"Up": 14, "Down": 26}, [
    (14, dict(pelvis=(-.055, .025, -.130), pelvis_bank=-3, foot_L=(.205, -.190, .235, 22), chest_pitch=15)),
    (20, dict(pelvis=(-.050, .025, -.135), pelvis_bank=-3, foot_L=(.210, -.185, .215, 18), chest_pitch=15)),
    (26, dict(pelvis=(.010, .020, -.185), foot_L=(.225, -.085, 0, 0), chest_pitch=21))], left=False)
gesture("QBClap", 34, {"Apart": 8, "Clap": 13}, [
    (8, dict(hand_L=(.250, -.360, 1.160), hand_R=(-.250, -.360, 1.160), chest_pitch=16, palms=((-.98, -.1, 0), (.98, -.1, 0)))),
    (13, dict(hand_L=(.055, -.400, 1.180), hand_R=(-.055, -.400, 1.180), chest_pitch=20, palms=((-.98, -.1, 0), (.98, -.1, 0)))),
    (18, dict(hand_L=(.085, -.400, 1.150), hand_R=(-.085, -.400, 1.140), palms=((-.98, -.1, 0), (.98, -.1, 0))))], left=False)
# Cadence is chest and chin.
gesture("QBCadence", 96, {"One": 10, "Two": 34, "Three": 58}, [
    (10, dict(chest_pitch=15, head_pitch=-11, head_yaw=-6)), (17, dict(chest_pitch=21, head_pitch=0, head_yaw=-6)),
    (34, dict(chest_pitch=14, head_pitch=-12, head_yaw=8)), (41, dict(chest_pitch=21, head_pitch=1, head_yaw=8)),
    (58, dict(chest_pitch=13, head_pitch=-13)), (66, dict(chest_pitch=22, head_pitch=2)), (80, dict(chest_pitch=18))], left=False)

# --- The snap ------------------------------------------------------------------------------------------------------

ARRIVE = 20
GATHERED = pose(pelvis=(.0, .025, -.175), pelvis_pitch=7, chest_pitch=16, head_pitch=-3, foot_L=(.220, -.070, 0, 0), foot_R=(-.220, .090, 0, 6),
                foot_yaw=(4, -16), hand_L=(.055, -.310, 1.260), hand_R=(-.090, -.290, 1.245), elbows=EASY, palms=HOLD)


def snap(name, reach, take, give, frames=38, left=False, extra=(), **phases):
    """Hands are quiet until the ball is on its way, meet it at ARRIVE, go with it, and bring it up by the shoulder."""
    clip(name, frames, {"Reach": 11, "Secure": ARRIVE, **phases}, [
        (0, GUN), (5, over(GUN, pelvis=(.0, .010, -.185), chest_pitch=21, head_pitch=2)),
        (13, over(GUN, **reach)), (ARRIVE, over(GUN, **take)), (ARRIVE + 6, over(GUN, **give)), *extra, (frames, GATHERED)], left=left)


FACE = ((-.30, -.90, .30), (.30, -.90, .30))
UP = ((.80, -.10, -.58), (-.80, -.10, -.58))
snap("QBSnapGun", dict(hand_L=(.105, -.440, 1.130), hand_R=(-.105, -.440, 1.130), palms=FACE),
     dict(hand_L=(.075, -.500, 1.140), hand_R=(-.080, -.500, 1.135), chest_pitch=20, head_pitch=10, palms=FACE),
     dict(hand_L=(.070, -.350, 1.130), hand_R=(-.085, -.340, 1.120), chest_pitch=19, head_pitch=6, palms=HOLD))
snap("QBSnapHigh", dict(pelvis=(.0, .020, -.090), chest_pitch=8, head_pitch=-22, hand_L=(.130, -.360, 1.560), hand_R=(-.130, -.360, 1.560), elbows=UP, palms=FACE),
     dict(pelvis=(.0, .020, -.010), pelvis_pitch=0, chest_pitch=-3, head_pitch=-34, foot_L=(.215, -.060, 0, 32), foot_R=(-.215, .060, 0, 34),
          hand_L=(.080, -.270, 1.960), hand_R=(-.080, -.270, 1.960), elbows=UP, palms=FACE),
     dict(pelvis=(.0, .030, -.110), chest_pitch=5, head_pitch=-8, hand_L=(.080, -.330, 1.600), hand_R=(-.090, -.320, 1.580), elbows=UP, palms=HOLD),
     frames=44, extra=[(34, over(GUN, pelvis=(.0, .040, -.215), chest_pitch=20, hand_L=(.060, -.300, 1.200), hand_R=(-.090, -.290, 1.180), palms=HOLD))])
SCOOP = ((-.15, -.50, .85), (.15, -.50, .85))
snap("QBSnapLow", dict(pelvis=(.0, .040, -.330), pelvis_pitch=26, chest_pitch=46, head_pitch=6, hand_L=(.110, -.520, .720), hand_R=(-.110, -.520, .710), palms=SCOOP),
     dict(pelvis=(.0, .050, -.460), pelvis_pitch=36, chest_pitch=64, head_pitch=14, hand_L=(.075, -.620, .400), hand_R=(-.075, -.620, .390), palms=SCOOP,
          foot_L=(.240, -.110, 0, 0), foot_R=(-.240, .110, 0, 22)),
     dict(pelvis=(.0, .040, -.380), pelvis_pitch=26, chest_pitch=46, head_pitch=2, hand_L=(.070, -.440, .800), hand_R=(-.085, -.430, .780), palms=SCOOP),
     frames=48, extra=[(38, over(GUN, pelvis=(.0, .030, -.220), chest_pitch=22, hand_L=(.060, -.320, 1.150), hand_R=(-.090, -.310, 1.130), palms=HOLD))])
snap("QBSnapWide", dict(pelvis=(-.080, .020, -.200), chest_bank=-10, chest_yaw=-12, head_yaw=-22, hand_L=(-.180, -.440, 1.120), hand_R=(-.360, -.380, 1.120), palms=FACE),
     dict(pelvis=(-.150, .020, -.250), pelvis_bank=-6, chest_bank=-20, chest_yaw=-22, head_yaw=-34, hand_L=(-.440, -.440, 1.070), hand_R=(-.580, -.370, 1.080),
          foot_R=(-.420, .030, 0, 0), foot_L=(.200, -.060, 0, 14), palms=FACE),
     dict(pelvis=(-.110, .025, -.220), chest_bank=-10, chest_yaw=-14, head_yaw=-16, hand_L=(-.180, -.360, 1.130), hand_R=(-.310, -.310, 1.120),
          foot_R=(-.380, .040, 0, 0), foot_L=(.200, -.060, 0, 4), palms=HOLD), frames=44, left=True)
# Through his hands and up; he finds it against his chest.
snap("QBSnapBobble", dict(hand_L=(.105, -.440, 1.130), hand_R=(-.105, -.440, 1.130), palms=FACE),
     dict(hand_L=(.110, -.500, 1.140), hand_R=(-.120, -.480, 1.170), chest_pitch=19, head_pitch=10, palms=FACE),
     dict(pelvis=(.0, .040, -.150), chest_pitch=12, head_pitch=10, hand_L=(.170, -.420, 1.310), hand_R=(-.180, -.400, 1.240), palms=FACE),
     frames=56, Pop=ARRIVE + 2, Caught=40, extra=[(33, over(GUN, pelvis=(.0, .045, -.200), chest_pitch=19, head_pitch=20, hand_L=(.080, -.330, 1.360), hand_R=(-.120, -.360, 1.140), palms=((-.6, .6, -.5), (.4, .3, .85)))),
                       (42, over(GUN, pelvis=(.0, .040, -.220), chest_pitch=24, head_pitch=14, hand_L=(.050, -.270, 1.190), hand_R=(-.080, -.270, 1.120), palms=HOLD))])
# Under center: the ball is slapped up into his hands, he rides it out and opens off the back foot.
clip("QBSnapUnder", 28, {"Secure": 8, "Away": 14}, [
    (0, UNDER), (4, over(UNDER, pelvis=(.0, .055, -.240), chest_pitch=32)),
    (8, over(UNDER, pelvis=(.0, .070, -.235), chest_pitch=30, hand_L=(.045, -.400, .830), hand_R=(-.055, -.390, .870), palms=((-.80, -.20, .50), (.80, -.20, -.40)))),
    (15, over(UNDER, turn=-22, pelvis=(.0, .070, -.210), pelvis_pitch=11, chest_pitch=22, head_yaw=20, hand_L=(.050, -.290, 1.010), hand_R=(-.085, -.270, 1.000), palms=HOLD, elbows=EASY)),
    (28, over(GATHERED, turn=-46, head_yaw=42, hand_L=(.040, -.285, 1.250), hand_R=(-.105, -.265, 1.235)))], left=True)

# The center has the ball under his face: his root is the ball's spot, so everything but his hand is behind it.
OVER = pose(pelvis=(.0, .500, -.310), pelvis_pitch=48, chest_pitch=70, head_pitch=18, foot_L=(.310, .400, 0, 3), foot_R=(-.310, .520, 0, 14),
            foot_yaw=(12, -12), hand_R=(-.020, .050, .235), hand_L=(.250, .160, .560), elbows=((.80, .20, -.55), (-.35, .55, -.75)),
            palms=((-.30, .10, -.95), (.75, .25, -.60)))
RISING = pose(pelvis=(.0, .250, -.270), pelvis_pitch=16, chest_pitch=32, head_pitch=-6, foot_L=(.290, .160, 0, 0), foot_R=(-.290, .330, 0, 16),
              foot_yaw=(14, -14), hand_L=(.190, -.200, 1.080), hand_R=(-.200, -.120, .980), elbows=DOWN, palms=FACE)
UPRIGHT = pose(pelvis=(.0, .085, -.265), pelvis_pitch=2, chest_pitch=13, head_pitch=-2, foot_L=(.300, -.080, 0, 0), foot_R=(-.300, .100, 0, 6),
               foot_yaw=(15, -15), hand_L=(.180, -.390, 1.180), hand_R=(-.190, -.350, 1.150), elbows=DOWN, palms=FACE)
clip("CenterStance", 108, {"Set": 1}, [
    (0, OVER), (27, over(OVER, pelvis=(.006, .500, -.306), chest_pitch=69, head_yaw=10)), (54, over(OVER, pelvis=(.0, .502, -.312), chest_pitch=70.5)),
    (81, over(OVER, pelvis=(-.006, .500, -.306), chest_pitch=69, head_yaw=-10)), (108, OVER)], loop=True, left=False)
clip("CenterSnapGun", 34, {"Release": 5, "Up": 16}, [
    (0, OVER), (3, over(OVER, hand_R=(-.020, .330, .300), pelvis=(.0, .490, -.300))),
    (6, over(OVER, hand_R=(-.020, .620, .480), pelvis=(.0, .470, -.290), chest_pitch=64, head_pitch=8, palms=((-.30, .10, -.95), (.20, .90, .30)))),
    (12, over(RISING, pelvis=(.0, .360, -.300), chest_pitch=46, hand_R=(-.200, .330, .700), hand_L=(.230, -.060, .960))),
    (20, RISING), (34, UPRIGHT)], left=False)
clip("CenterSnapUnder", 34, {"Release": 8, "Up": 18}, [
    (0, OVER), (4, over(OVER, hand_R=(-.020, .380, .420), pelvis=(.0, .490, -.300))),
    (8, over(OVER, hand_R=(-.010, .520, .760), pelvis=(.0, .460, -.295), chest_pitch=62, head_pitch=6, elbows=((.80, .20, -.55), (-.70, .60, -.10)),
             palms=((-.30, .10, -.95), (.10, .30, .95)))),
    (14, over(RISING, pelvis=(.0, .350, -.300), chest_pitch=44, hand_R=(-.220, .280, .800), hand_L=(.220, -.080, .980))),
    (22, RISING), (34, UPRIGHT)], left=False)
