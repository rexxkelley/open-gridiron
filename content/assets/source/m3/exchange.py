"""Two men and one ball: handoffs, the fakes that copy them, pitches, and the backs who take them.

A give and its take are written on one clock and in one place.  Both reach ``Exchange`` on the same frame, with the back
MEET ahead of the quarterback's belt and still a stride short of it, which is where the simulation changes the owner.  The
client starts both so that frame falls on the tick it happens and closes the last few centimetres with the hands.

Everything here is played from the hips up (ActionLayerModifier): the quarterback's feet are placed under him, the back's
are running.

Naming: in a base clip the back comes from the quarterback's right and goes to his left, so the quarterback is on the
back's left.  He takes it in the arm away from him, the right.  ``Left`` is the mirror image of both.

A fake or a pull is written by the same function as its give and is the same clip until two frames before ``Exchange``.
"""

from math import pi, sin

from moves import clip
from movement import RUN_L, RUN_R, run
from poses import pose

E = 24
# Where the back's belt buckle is in the quarterback's frame on the frame the ball changes hands.
MEET = (-.300, -.640)
EASY = ((.46, .10, -.88), (-.46, .10, -.88))
OUT = ((.62, .02, -.78), (-.62, .02, -.78))
HOLD = ((-.92, -.18, -.35), (.90, -.22, -.38))
# The ball laid in with the palm under and behind it; the off hand open where it came away.
LAY = ((-.75, -.50, -.40), (.40, -.35, .85))


def over(base, **changes):
    return dict(base, **changes)


# --- The quarterback --------------------------------------------------------------------------------------------------

# With it, on his way to the back: both hands, at the belt, shoulders square to where he is going.
CARRYING = pose(pelvis=(.0, .000, -.160), pelvis_pitch=6, chest_pitch=16, head_yaw=-16, head_pitch=0,
                hand_L=(.060, -.300, 1.110), hand_R=(-.105, -.290, 1.095), elbows=EASY, palms=HOLD,
                foot_L=(.200, -.070, 0, 0), foot_R=(-.200, .080, 0, 4))
clip("QBMeshReady", 60, {"Set": 1}, [
    (at, over(CARRYING, pelvis=(.006 * sin(2 * pi * at / 60), .0, -.160 + .006 * sin(4 * pi * at / 60)), chest_pitch=16 + .8 * sin(4 * pi * at / 60), head_yaw=-16 + 2 * sin(2 * pi * at / 60),
              hand_L=(.060, -.300, 1.110 + .008 * sin(4 * pi * at / 60)), hand_R=(-.105, -.290, 1.095 + .008 * sin(4 * pi * at / 60))))
    for at in (0, 8, 15, 23, 30, 38, 45, 53, 60)], loop=True, left=True)


def mesh(name, what, start=CARRYING, sink=-.190, lean=19, reach=(-.330, -.560, 1.060), lay=(-.150, -.600, 1.060), early=11,
         away=(.120, -.470, 1.040), turn=(-18, -32, -20, 6), hide=(-.235, .010, .960), look=-26, first=(), after=24, apart=5,
         stand=0.0, exit_yaw=30, bank=0, finish=None):
    """One exchange.  ``what`` is ``give``, ``fake`` (hides it on his hip and comes back up with it) or ``keep`` (tucks it).

    ``reach`` is where he shows the ball ``early`` frames ahead of the back, ``lay`` where he leaves it; ``turn`` is the chest
    on the way out, at the reach, at the exchange and after it.
    """
    out = E - early
    body = lambda at, yaw, pitch_, **more: pose(**{**dict(
        pelvis=(.0, -.010 - .02 * at, sink + stand * at), pelvis_pitch=pitch_ * .42, pelvis_yaw=yaw * .35, chest_pitch=pitch_, chest_yaw=yaw,
        chest_bank=bank * at, head_yaw=look + yaw * .2, head_pitch=6, elbows=OUT, foot_L=CARRYING["foot_L"], foot_R=CARRYING["foot_R"]), **more})
    x, y, z = reach
    lx, ly, lz = lay
    keys = [
        (0, start), *first,
        (out - 5, body(.4, turn[0], lean - 4, hand_L=((x + .10) * .5, -.36, 1.110), hand_R=(x * .62, -.33, 1.090), elbows=EASY, palms=HOLD)),
        (out, body(1, turn[1], lean, hand_L=(x + .115, y + .010, z + .015), hand_R=(x - .055, y + .035, z - .010), palms=HOLD)),
        (E - 2, body(1, turn[2] - 3, lean + 2, hand_L=(lx + .150, ly + .070, lz + .045), hand_R=(lx - .075, ly + .030, lz - .020), palms=LAY)),
    ]
    marks = {"Show": out, "Separate": E - apart, "Exchange": E}
    if what == "give":
        ax, ay, az = away
        keys += [
            (E, body(1, turn[2], lean + 2, hand_L=(lx + .190, ly + .130, lz + .060), hand_R=(lx - .045, ly + .010, lz - .025), palms=LAY)),
            (E + 5, body(.9, turn[3], lean, hand_L=(.290, -.300, 1.090), hand_R=(ax, ay, az), palms=((-.70, -.45, -.50), (.35, -.60, .70)))),
            # He has nothing, and goes on looking as if he had.
            (E + 13, body(.6, turn[3] * .5 - 6, lean - 3, hand_L=(.030, -.240, 1.010), hand_R=(-.120, -.190, .990), elbows=EASY, palms=HOLD,
                          head_yaw=exit_yaw)),
            (E + after, finish or body(.3, -10, lean - 6, hand_L=(-.060, -.170, .975), hand_R=(-.205, -.060, .955), elbows=EASY, palms=HOLD,
                                       head_yaw=exit_yaw)),
        ]
        marks["Released"] = E + 3
        # From here there is nothing in his hands.
        marks["Tucked"] = E + 1
        length = E + after
    else:
        hx, hy, hz = hide
        keys += [
            (E + 1, body(1, turn[2], lean + 2, hand_L=(lx + .175, ly + .110, lz + .050), hand_R=(lx - .060, ly + .060, lz - .020), palms=LAY)),
            # The ball comes back; the empty hand is what they see go with him.
            (E + 6, body(.9, turn[3] - 4, lean, hand_L=(.170, -.500, 1.060), hand_R=(-.120, -.270, 1.030), palms=((-.70, -.45, -.50), (.80, -.35, .10)))),
        ]
        if what == "fake":
            keys += [
                (E + 12, body(.7, -14, lean - 2, hand_L=(.180, -.330, 1.040), hand_R=(hx, hy, hz), elbows=((.62, .02, -.78), (-.55, .55, -.62)),
                              palms=((-.60, -.45, -.65), (.92, -.10, .20)), head_yaw=exit_yaw * .4)),
                (E + 21, body(.5, -10, lean - 4, hand_L=(-.050, -.200, 1.040), hand_R=(-.200, -.120, 1.030), elbows=EASY, palms=HOLD, head_yaw=exit_yaw)),
                (E + 30, body(.2, -6, lean - 8, hand_L=(.000, -.280, 1.240), hand_R=(-.150, -.250, 1.225), elbows=EASY, palms=HOLD, head_yaw=exit_yaw * .7,
                              head_pitch=-2)),
            ]
            marks["Regrip"], length = E + 19, E + 30
        else:
            keys += [
                (E + 12, body(.8, -18, lean, hand_L=(.060, -.340, 1.060), hand_R=(-.170, -.230, 1.060), elbows=EASY, palms=HOLD, head_yaw=-24)),
                (E + 20, over(RUN_L, chest_yaw=4, right_tuck=1.0, hand_R=(-.170, -.300, 1.120), head_yaw=-6)),
                (E + 28, over(RUN_R, right_tuck=1.0, hand_R=(-.170, -.300, 1.120))),
            ]
            marks["Regrip"], marks["Tucked"], length = E + 10, E + 19, E + 28
    clip(name, length, marks, keys)


# Under center, deep in the knees: the ball is low, firm and early, because he has his back to half of it.
INSIDE = dict(sink=-.225, lean=24, reach=(-.340, -.545, 1.010), lay=(-.155, -.590, 1.020), early=12)
# Reaching for a back who is going wide: arm long, trunk going round with him.
OUTSIDE = dict(sink=-.195, lean=21, reach=(-.430, -.560, 1.060), lay=(-.120, -.625, 1.060), away=(.230, -.500, 1.060), turn=(-24, -42, -16, 22), early=12)
# Stretch: he is running to the spot himself and carries it out with him.
STRETCH = dict(sink=-.180, lean=25, reach=(-.420, -.590, 1.070), lay=(-.080, -.640, 1.070), away=(.300, -.520, 1.080), turn=(-28, -44, -12, 30), early=14, bank=4)
# Out of the gun there is no hurry and nothing to hide his eyes for: tall, soft, the ball simply held out.
SHOTGUN = dict(sink=-.150, lean=15, reach=(-.310, -.520, 1.090), lay=(-.150, -.580, 1.075), early=13, turn=(-14, -26, -16, 4), look=-20)
PISTOL = dict(sink=-.170, lean=18, reach=(-.350, -.540, 1.060), lay=(-.150, -.590, 1.050), early=11, turn=(-22, -36, -20, 10))
# Goes the other way with it first, ball in his belly, and comes round late.
WRONG_WAY = [(6, over(CARRYING, pelvis=(.0, .0, -.200), chest_yaw=24, chest_pitch=20, head_yaw=30, hand_L=(.140, -.260, 1.040), hand_R=(-.010, -.300, 1.030)))]
COUNTER = dict(sink=-.215, lean=23, reach=(-.340, -.545, 1.020), lay=(-.150, -.590, 1.025), early=9, first=WRONG_WAY)
# Up by his shoulder like a man about to throw until the back is nearly on him.
THROWING = pose(pelvis=(-.010, .010, -.140), pelvis_pitch=3, chest_pitch=9, chest_yaw=-26, head_yaw=0, head_pitch=-3, hand_L=(-.060, -.270, 1.330),
                hand_R=(-.205, -.200, 1.310), elbows=EASY, palms=HOLD, foot_L=(.215, -.060, 0, 0), foot_R=(-.215, .080, 0, 3))
DRAW = dict(start=THROWING, first=[(7, over(THROWING, pelvis=(.0, .010, -.165), hand_L=(-.040, -.280, 1.270), hand_R=(-.185, -.220, 1.250)))],
            sink=-.170, lean=17, reach=(-.290, -.500, 1.050), lay=(-.150, -.585, 1.050), early=8, look=-14)
# A man at a dead run: the ball is out there waiting, flat, and he takes it off the hands as he goes by.
JET = dict(sink=-.165, lean=17, reach=(-.170, -.560, 1.040), lay=(-.120, -.620, 1.045), early=15, turn=(-8, -14, -10, 8), away=(.060, -.480, 1.060), look=-34)
# The ball stays in his belly and goes along with him while the quarterback looks at somebody else.
READ = dict(sink=-.165, lean=18, reach=(-.470, -.500, 1.070), lay=(-.090, -.630, 1.060), early=10, turn=(-26, -46, -12, 24), look=12, away=(.260, -.480, 1.070))

for title, style in (("Inside", INSIDE), ("Outside", OUTSIDE), ("Stretch", STRETCH), ("Shotgun", SHOTGUN), ("Pistol", PISTOL), ("Counter", COUNTER),
                     ("Draw", DRAW), ("Jet", JET), ("Read", READ)):
    mesh("QBGive" + title, "give", **style)
for title, style in (("Inside", INSIDE), ("Outside", OUTSIDE), ("Stretch", STRETCH), ("Shotgun", SHOTGUN), ("Pistol", PISTOL), ("Jet", JET)):
    mesh("QBFake" + title, "fake", **style)
mesh("QBPullRead", "keep", **READ)
mesh("QBPullShotgun", "keep", **SHOTGUN)

# The ball was knocked down between them: he looks, and goes for it.
clip("QBGiveDropped", 34, {"Lost": 3, "Look": 9}, [
    (0, pose(pelvis=(.0, -.030, -.200), pelvis_pitch=8, chest_pitch=21, chest_yaw=-18, head_yaw=-24, head_pitch=6, elbows=OUT,
             hand_L=(.040, -.470, 1.120), hand_R=(-.200, -.590, 1.040), palms=LAY)),
    (5, pose(pelvis=(.0, -.020, -.230), pelvis_pitch=10, chest_pitch=30, chest_yaw=-10, head_yaw=-14, head_pitch=26, elbows=OUT,
             hand_L=(.170, -.520, .980), hand_R=(-.250, -.560, .900), palms=((-.5, -.4, .75), (.5, -.4, .75)))),
    (16, pose(pelvis=(.0, -.040, -.340), pelvis_pitch=22, chest_pitch=50, chest_yaw=0, head_yaw=-4, head_pitch=26, elbows=OUT,
              hand_L=(.250, -.640, .620), hand_R=(-.260, -.640, .600), palms=((-.6, -.3, -.7), (.6, -.3, -.7)))),
    (34, over(RUN_L, chest_pitch=30, pelvis=(.0, -.040, -.200)))])

# --- Pitches ----------------------------------------------------------------------------------------------------------

UNDER = ((-.45, -.40, .80), (.45, -.40, .80))
# Facing the man: back past the hip and through with both hands, no spin on it, so it is easy to catch.
clip("QBPitchToss", 34, {"Back": 5, "Release": 11, "Follow": 16}, [
    (0, over(CARRYING, pelvis=(.0, .0, -.185))),
    (5, pose(pelvis=(-.020, .010, -.215), pelvis_pitch=7, pelvis_yaw=-14, chest_pitch=20, chest_yaw=-40, head_yaw=-6, elbows=EASY, palms=HOLD,
             hand_L=(-.170, -.230, .960), hand_R=(-.330, -.110, .930))),
    (11, pose(pelvis=(.010, -.060, -.200), pelvis_pitch=9, pelvis_yaw=4, chest_pitch=22, chest_yaw=0, head_yaw=0, elbows=OUT, palms=UNDER,
              hand_L=(.070, -.610, 1.030), hand_R=(-.085, -.610, 1.020))),
    (16, pose(pelvis=(.010, -.070, -.165), pelvis_pitch=6, chest_pitch=16, chest_yaw=10, head_yaw=-4, elbows=OUT, palms=UNDER,
              hand_L=(.130, -.600, 1.330), hand_R=(-.080, -.620, 1.340))),
    (34, pose(pelvis=(.0, -.020, -.140), pelvis_pitch=4, chest_pitch=14, chest_yaw=4, hand_L=(.220, -.260, 1.080), hand_R=(-.220, -.260, 1.080), elbows=EASY))])
# One hand, soft, when he is close.
clip("QBPitchUnder", 30, {"Separate": 3, "Back": 4, "Release": 10, "Follow": 15}, [
    (0, over(CARRYING, pelvis=(.0, .0, -.175))),
    (4, pose(pelvis=(-.010, .010, -.200), pelvis_pitch=6, chest_pitch=18, chest_yaw=-28, head_yaw=-4, elbows=EASY, palms=((-.6, -.4, -.7), (.75, -.30, .55)),
             hand_L=(-.020, -.290, 1.060), hand_R=(-.290, -.150, .960))),
    (10, pose(pelvis=(.0, -.050, -.190), pelvis_pitch=8, chest_pitch=20, chest_yaw=4, head_yaw=0, elbows=OUT, palms=((-.6, -.4, -.7), (.20, -.45, .87)),
              hand_L=(.230, -.300, 1.080), hand_R=(-.110, -.620, 1.040))),
    (15, pose(pelvis=(.0, -.050, -.165), pelvis_pitch=6, chest_pitch=16, chest_yaw=8, elbows=OUT, palms=((-.6, -.4, -.7), (.20, -.45, .87)),
              hand_L=(.250, -.260, 1.080), hand_R=(-.090, -.620, 1.300))),
    (30, pose(pelvis=(.0, -.020, -.140), pelvis_pitch=4, chest_pitch=14, hand_L=(.220, -.260, 1.080), hand_R=(-.220, -.260, 1.080), elbows=EASY))])
# Running at a defender: off the chest and out to his right with the thumb turned under, and he braces for the man.
clip("QBPitchOption", 32, {"Separate": 6, "Release": 10, "Follow": 14}, [
    (0, over(RUN_L, hand_L=(.030, -.330, 1.230), hand_R=(-.130, -.310, 1.215), palms=HOLD, elbows=EASY)),
    (5, over(RUN_R, pelvis=(.0, -.020, -.170), chest_yaw=-12, head_yaw=-38, hand_L=(-.070, -.330, 1.240), hand_R=(-.240, -.270, 1.240), palms=HOLD, elbows=OUT)),
    (10, over(RUN_R, pelvis=(.0, -.010, -.175), chest_yaw=-30, chest_bank=5, chest_pitch=17, head_yaw=-52, hand_L=(.120, -.380, 1.200),
              hand_R=(-.640, -.230, 1.270), palms=((-.6, -.4, -.7), (-.30, .10, -.95)), elbows=((.62, .02, -.78), (-.70, .30, -.60)))),
    (15, over(RUN_L, pelvis=(.0, .000, -.190), chest_yaw=-22, chest_bank=4, chest_pitch=20, head_yaw=-34, hand_L=(.170, -.430, 1.220),
              hand_R=(-.660, -.190, 1.190), palms=((-.6, -.6, -.5), (-.45, .40, -.80)), elbows=((.62, .02, -.78), (-.70, .30, -.60)))),
    (32, RUN_R)])
# Already hit, going down backward: a flip of the wrist while he still has one free.
clip("QBPitchEmergency", 34, {"Separate": 3, "Release": 7, "Follow": 11}, [
    (0, over(RUN_L, pelvis=(.0, .010, -.200), hand_L=(.030, -.310, 1.150), hand_R=(-.130, -.290, 1.130), palms=HOLD, elbows=EASY)),
    (4, pose(pelvis=(.030, .040, -.250), pelvis_bank=-6, chest_pitch=20, chest_yaw=-24, chest_bank=-14, head_yaw=-40, hand_L=(.100, -.330, 1.110),
             hand_R=(-.330, -.230, 1.060), palms=((-.6, -.4, -.7), (.10, -.40, .90)), elbows=OUT)),
    (7, pose(pelvis=(.040, .050, -.270), pelvis_bank=-9, chest_pitch=16, chest_yaw=-36, chest_bank=-20, head_yaw=-50, hand_L=(.260, -.260, 1.120),
             hand_R=(-.620, -.270, 1.100), palms=((-.6, -.4, -.7), (-.10, -.40, .90)), elbows=OUT)),
    (12, pose(pelvis=(.040, .060, -.300), pelvis_bank=-8, chest_pitch=20, chest_yaw=-28, chest_bank=-18, head_yaw=-40, hand_L=(.330, -.230, 1.040),
              hand_R=(-.600, -.220, 1.210), palms=((-.6, -.4, -.7), (-.10, -.40, .90)), elbows=OUT)),
    (34, over(RUN_R, pelvis=(.0, .0, -.220), chest_pitch=24))])

# --- The back ---------------------------------------------------------------------------------------------------------

# Inside arm high across his chest, palm down; outside arm under, palm up: a pocket with the front open to the quarterback.
POCKET = ((.92, .10, .10), (-.52, .10, -.84))
JAWS = ((-.10, -.10, -.99), (.10, -.10, .99))
SHUT = ((-.20, .55, -.81), (.10, .55, .83))


def take(name, lead="R", low=-.175, lean=21, early=11, gap=.300, height=1.085, yaw=(10, 4, -8), look=(20, 10, 0), start=None, tuck=18, first=(),
         depth=-.330, bob=0.0, length=44, fake=False):
    """Runs through it.  ``early`` frames ahead his arms are open, ``gap`` apart; he shuts on it and it goes to his outside arm."""
    open_ = E - early
    stride = [RUN_R, RUN_L] if lead == "R" else [RUN_L, RUN_R]
    body = lambda run_, pitch_, chest_yaw, head_yaw, **more: over(run_, pelvis=(.0, -.030, low + bob), pelvis_pitch=pitch_ * .42, chest_pitch=pitch_,
                                                                 chest_yaw=chest_yaw, head_yaw=head_yaw, head_pitch=-pitch_ * .2, **more)
    keys = [
        (0, start or stride[0]), *first,
        (open_ - 4, body(stride[1], lean - 4, yaw[0] * .6, look[0], hand_L=(.020, depth + .020, height + gap * .42), hand_R=(-.090, depth + .050, height - .02),
                         elbows=((.86, .10, -.30), (-.56, .10, -.80)), palms=((-.40, -.30, -.85), (.70, -.30, .30)))),
        (open_, body(stride[1], lean, yaw[0], look[0], hand_L=(-.050, depth, height + gap * .56), hand_R=(.070, depth - .010, height - gap * .52),
                     elbows=POCKET, palms=JAWS)),
        (E - 2, body(stride[0], lean + 1, yaw[1], look[1], hand_L=(-.055, depth, height + gap * .50), hand_R=(.075, depth - .010, height - gap * .48),
                     elbows=POCKET, palms=JAWS)),
        # Down on it, over the top and under the nose.
        (E + 3, body(stride[0], lean + 5, yaw[1] * .5, look[1] * .5, hand_L=(-.060, depth + .050, height + .085), hand_R=(.060, depth + .030, height - .105),
                     elbows=((.80, .05, -.40), (-.50, .10, -.86)), palms=SHUT)),
        (E + 9, body(stride[1], lean + 5, yaw[2] * .5, look[2], hand_L=(-.060, depth + .080, height + .070), hand_R=(-.010, depth + .070, height - .100),
                     elbows=((.74, .05, -.55), (-.46, .15, -.87)), palms=SHUT)),
    ]
    marks = {"Open": open_, "Exchange": E, "Shut": E + 3}
    if fake:
        # There is nothing in there, and he runs as though there were.
        keys += [
            (E + 18, body(stride[0], lean + 6, 5, 0, hand_L=(-.040, depth + .090, height + .040), hand_R=(-.020, depth + .080, height - .080), elbows=((.70, .05, -.60), (-.46, .15, -.87)), palms=SHUT)),
            (E + 28, body(stride[1], lean + 4, -5, 0, hand_L=(-.030, depth + .090, height + .035), hand_R=(-.030, depth + .080, height - .080), elbows=((.70, .05, -.60), (-.46, .15, -.87)), palms=SHUT)),
            (E + 38, body(stride[0], lean + 2, 5, 0, hand_L=(-.020, depth + .080, height + .040), hand_R=(-.040, depth + .070, height - .080), elbows=((.70, .05, -.60), (-.46, .15, -.87)), palms=SHUT)),
            (E + 50, stride[1])]
        clip(name, E + 50, marks, keys)
        return
    keys += [
        (E + tuck - 2, body(stride[0], lean + 2, yaw[2], look[2], right_tuck=1.0, hand_L=(.060, depth + .030, height + .060), hand_R=(-.150, -.300, 1.110), palms=HOLD)),
        (length, over(stride[1], chest_pitch=max(17, lean - 3), right_tuck=1.0, hand_R=(-.170, -.300, 1.120)))]
    marks["Tucked"] = E + tuck - 2
    clip(name, length, marks, keys)


# Downhill: low, everything clamped, and he does not look at it.
take("RBTakeInside", low=-.215, lean=29, yaw=(8, 3, -4), look=(6, 0, 0), height=1.020, tuck=20, length=48)
# Going wide he is upright, and it is in the far arm in three steps.
take("RBTakeOutside", low=-.160, lean=18, yaw=(14, 8, -14), look=(26, 10, -16), tuck=14, length=42)
# Across the quarterback's face out of the gun: his shoulders have to turn to the ball.
take("RBTakeShotgun", low=-.170, lean=19, yaw=(24, 16, -4), look=(30, 14, 6), early=13, tuck=17)
take("RBTakeCounter", low=-.230, lean=27, yaw=(14, 8, -12), look=(18, 6, -14), early=8, height=1.020, tuck=17,
     first=[(7, over(RUN_L, pelvis=(.030, .0, -.200), chest_yaw=-18, chest_bank=-6, head_yaw=-16))])
# He has been standing there pretending to look for somebody to block.
SETTLED = pose(pelvis=(.0, .015, -.200), pelvis_pitch=6, chest_pitch=17, hand_L=(.190, -.360, 1.190), hand_R=(-.190, -.360, 1.180), elbows=OUT,
               palms=((-.3, -.9, .3), (.3, -.9, .3)))
take("RBTakeDraw", start=SETTLED, low=-.205, lean=22, yaw=(16, 10, 0), look=(22, 8, 0), early=8, tuck=18)
# At full speed: arms barely open, hands take it off his palms.
take("RBTakeJet", low=-.150, lean=16, yaw=(18, 12, -10), look=(26, 12, -8), early=9, gap=.240, height=1.060, tuck=14, length=42)
take("RBFakeInside", low=-.215, lean=29, yaw=(8, 3, -4), look=(6, 0, 0), height=1.020, fake=True)
take("RBFakeOutside", low=-.165, lean=20, yaw=(16, 10, -10), look=(26, 10, -6), fake=True)
take("RBFakeShotgun", low=-.170, lean=19, yaw=(24, 16, -4), look=(30, 14, 6), early=13, fake=True)
take("RBFakeJet", low=-.150, lean=16, yaw=(18, 12, -10), look=(26, 12, -8), early=9, gap=.240, height=1.060, fake=True)

# It is not in there right: it squirts up off his forearm and he runs three steps with it on his fingertips.
clip("RBTakeBobble", 70, {"Open": 13, "Exchange": E, "Pop": E + 3, "Caught": E + 22, "Tucked": E + 38}, [
    (0, RUN_R),
    (13, over(RUN_L, pelvis=(.0, -.030, -.180), chest_pitch=20, chest_yaw=14, head_yaw=18, hand_L=(-.050, -.330, 1.240), hand_R=(.070, -.340, .940), elbows=POCKET, palms=JAWS)),
    (E, over(RUN_R, pelvis=(.0, -.030, -.180), chest_pitch=21, chest_yaw=8, head_yaw=8, hand_L=(-.055, -.330, 1.215), hand_R=(.075, -.340, .960), elbows=POCKET, palms=JAWS)),
    (E + 6, over(RUN_R, pelvis=(.0, -.010, -.150), chest_pitch=12, chest_yaw=0, head_pitch=24, hand_L=(.120, -.380, 1.190), hand_R=(-.050, -.400, 1.020), elbows=OUT, palms=((-.5, -.3, .8), (.4, -.3, .85)))),
    (E + 14, over(RUN_L, pelvis=(.0, -.010, -.165), chest_pitch=14, head_pitch=22, hand_L=(.070, -.410, 1.250), hand_R=(-.120, -.360, 1.080), elbows=OUT, palms=((-.6, -.2, .75), (.6, -.2, .75)))),
    (E + 22, over(RUN_R, pelvis=(.0, -.030, -.195), chest_pitch=25, head_pitch=16, hand_L=(.000, -.300, 1.180), hand_R=(-.060, -.320, 1.000), elbows=EASY, palms=SHUT)),
    (E + 38, over(RUN_L, chest_pitch=23, right_tuck=1.0, hand_L=(.040, -.310, 1.140), hand_R=(-.160, -.300, 1.110), palms=HOLD)),
    (70, over(RUN_R, right_tuck=1.0, hand_R=(-.170, -.300, 1.120)))])

# --- Catching a pitch -------------------------------------------------------------------------------------------------

C = 20
PALMS_UP = ((-.35, -.45, .82), (.35, -.45, .82))


def pitched(name, spot, reach, hands, low, lean, tuck=17, length=52, extra=(), bank=0, **marks):
    """Runs on, looks it all the way in over his left shoulder and puts it away in his far arm.  ``spot`` is where it gets to him."""
    x, y, z = spot
    clip(name, length, {"Reach": 9, "Catch": C, **(marks or {}), "Tucked": C + tuck}, [
        (0, over(RUN_R, chest_yaw=12, head_yaw=34)),
        (9, over(RUN_L, pelvis=(.0, -.020, low * .5 - .080), chest_pitch=lean * .6 + 6, chest_yaw=20, head_yaw=42, hand_L=(x * .7 + .14, y + .08, z * .6 + .46),
                 hand_R=(x * .7 - .12, y + .10, z * .6 + .44), elbows=OUT, palms=hands)),
        (C - 2, over(RUN_R, pelvis=(.020, -.030, low), chest_pitch=lean, chest_yaw=reach, chest_bank=bank, head_yaw=40, head_pitch=6 if z < 1.3 else -12,
                     hand_L=(x + .115, y, z), hand_R=(x - .105, y + .010, z - .005), elbows=OUT, palms=hands)),
        # Gives with it.
        (C + 4, over(RUN_R, pelvis=(.010, -.020, low * .7 - .050), chest_pitch=lean * .7 + 7, chest_yaw=reach * .4, head_yaw=20, head_pitch=14,
                     hand_L=(x * .5 + .070, y * .55 - .130, z * .5 + .56), hand_R=(x * .5 - .110, y * .55 - .125, z * .5 + .53), elbows=EASY, palms=HOLD)),
        *extra,
        (C + tuck, over(RUN_L, chest_pitch=20, chest_yaw=-8, head_yaw=-4, right_tuck=1.0, hand_L=(.060, -.300, 1.130), hand_R=(-.160, -.300, 1.110), palms=HOLD)),
        (length, over(RUN_R, right_tuck=1.0, hand_R=(-.170, -.300, 1.120)))])


pitched("RBPitchCatch", (.200, -.430, 1.130), 26, PALMS_UP, -.150, 17)
pitched("RBPitchLow", (.200, -.500, .760), 24, PALMS_UP, -.290, 42, tuck=20, length=56)
pitched("RBPitchHigh", (.220, -.340, 1.640), 24, ((-.40, -.86, .30), (.40, -.86, .30)), -.080, 5, tuck=19, length=54)
# Behind him: he has to turn his shoulders back for it and it costs him a step.
pitched("RBPitchBehind", (.420, -.220, 1.120), 58, PALMS_UP, -.170, 13, tuck=20, length=58, bank=-6)
pitched("RBPitchBobble", (.200, -.430, 1.130), 26, PALMS_UP, -.150, 17, tuck=34, length=70, Pop=C + 2, Caught=C + 20, extra=[
    (C + 11, over(RUN_L, pelvis=(.0, -.010, -.160), chest_pitch=13, chest_yaw=8, head_yaw=8, head_pitch=20, hand_L=(.130, -.400, 1.260), hand_R=(-.090, -.420, 1.180), elbows=OUT, palms=PALMS_UP)),
    (C + 20, over(RUN_R, pelvis=(.0, -.020, -.185), chest_pitch=22, head_pitch=16, hand_L=(.040, -.310, 1.170), hand_R=(-.110, -.310, 1.120), elbows=EASY, palms=HOLD))])
# Off his hands and gone.
clip("RBPitchDrop", 44, {"Reach": 9, "Catch": C}, [
    (0, over(RUN_R, chest_yaw=12, head_yaw=34)),
    (9, over(RUN_L, chest_pitch=16, chest_yaw=20, head_yaw=42, hand_L=(.280, -.350, 1.140), hand_R=(.020, -.330, 1.120), elbows=OUT, palms=PALMS_UP)),
    (C - 2, over(RUN_R, pelvis=(.0, -.030, -.150), chest_pitch=17, chest_yaw=26, head_yaw=40, hand_L=(.315, -.430, 1.130), hand_R=(.095, -.420, 1.125), elbows=OUT, palms=PALMS_UP)),
    (C + 4, over(RUN_L, pelvis=(.0, .000, -.170), chest_pitch=20, chest_yaw=20, head_yaw=24, head_pitch=26, hand_L=(.330, -.420, 1.030), hand_R=(-.050, -.420, 1.020), elbows=OUT, palms=((-.8, -.3, .5), (.8, -.3, .5)))),
    (C + 12, pose(pelvis=(.0, .010, -.260), pelvis_pitch=14, chest_pitch=34, chest_yaw=16, head_yaw=14, head_pitch=24, hand_L=(.300, -.460, .820), hand_R=(-.200, -.460, .800), elbows=OUT)),
    (44, over(RUN_L, chest_pitch=24))])
