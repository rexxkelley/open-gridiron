"""A back who is kept in to protect, for the M3 library: looking for his man, meeting him, going low, the chip and the lie.

He gives away thirty kilos, so nothing here is a lineman's block made smaller: he gets there with short steps, gets under
the man, gives with his knees and ankles, and is satisfied with being in the way.  Postures (``loop``) are held while the
feet step under them; accents are played from the hips up.  The two-man clips are laid out with ``duet``: the back first,
the rusher second.  In a cut ``Contact`` is the frame he gets to the legs; the client plays the way there over the ticks
the simulation gives it (ContactRuntime.BackBlocks).

Naming: a base name goes to his own right.  ``Left`` is the mirror image; a clip that says its side is mirrored to the other.
"""

from coverage import sided, stand
from line import BREAKDOWN, DOWN, FIGHT, OUT, PUSH, RUNNING, churn, over
from movement import RUN_L, RUN_R, WIDE, run
from paired import CLINGS, FLOWN, INSIDE, ON_HIS_BACK, OVER_HEELS, UNDER, On, duet, settle
from poses import ground_pose, pose
from tackles import FLAT_PALMS, PRONE_ELBOWS, _half_kneel, clip

# --- Looking for him ------------------------------------------------------------------------------------------------

READY = pose(pelvis=(.0, .010, -.235), pelvis_pitch=11, chest_pitch=23, head_pitch=-5, foot_L=(.215, -.060, 0, 2), foot_R=(-.215, .080, 0, 8), foot_yaw=(8, -8),
             hand_L=(.185, -.330, 1.110), hand_R=(-.185, -.310, 1.090), elbows=DOWN, palms=PUSH)
SQUARE = over(READY, pelvis=(.0, .020, -.320), pelvis_pitch=17, chest_pitch=28, head_pitch=-9, foot_L=(.285, -.050, 0, 3), foot_R=(-.285, .090, 0, 8), hand_L=(.170, -.380, 1.080), hand_R=(-.170, -.370, 1.060))
stand("RBProtectReady", READY, 84, hips=.013, twist=2.2, dip=.012, hands=.010)
# Only the eyes and the shoulders leave: he can still go either way.
sided("RBProtectScanRight", 72, {"Look": 14, "Back": 52}, [
    (0, READY), (14, over(READY, pelvis_yaw=-6, chest_yaw=-20, head_yaw=-34, hand_R=(-.250, -.270, 1.080))),
    (30, over(READY, pelvis=(-.016, .010, -.245), pelvis_yaw=-8, chest_yaw=-24, head_yaw=-24, hand_R=(-.260, -.260, 1.070))),
    (42, over(READY, chest_yaw=-14, head_yaw=-40)), (58, over(READY, chest_yaw=-4, head_yaw=8)), (72, READY)])
clip("RBProtectStepUp", 34, {"Step": 6, "Plant": 14, "Set": 24}, [
    (0, READY), (6, over(READY, pelvis=(.020, -.060, -.230), pelvis_pitch=14, chest_pitch=29, chest_yaw=-8, hand_L=(.170, -.390, 1.090), hand_R=(-.220, -.250, 1.040))),
    (14, over(READY, pelvis=(-.010, -.050, -.275), pelvis_pitch=15, chest_pitch=30, chest_yaw=6, hand_R=(-.170, -.400, 1.080))),
    (24, SQUARE), (34, over(SQUARE, pelvis=(.0, .015, -.300)))])
SLIDES = over(READY, pelvis=(-.030, .005, -.265), pelvis_bank=3, chest_bank=-4, chest_yaw=-6, head_yaw=-12, hand_R=(-.235, -.340, 1.100))
sided("RBProtectShuffleRight", 30, {"Load": 3, "Lead": 9, "Replace": 15}, [
    (0, SLIDES), (4, over(SLIDES, pelvis=(-.005, .005, -.290), chest_bank=-6)), (9, over(SLIDES, pelvis=(-.055, .0, -.250), pelvis_bank=6, chest_bank=-2, foot_R=(-.330, .080, .030, 2))),
    (15, over(SLIDES, pelvis=(-.030, .005, -.270))), (20, over(SLIDES, pelvis=(-.008, .005, -.285), chest_bank=-6)), (25, over(SLIDES, pelvis=(-.048, .0, -.252), pelvis_bank=5)), (30, SLIDES)], loop=True)
# The man is on the other side of the quarterback: shoulders first, back foot through.
clip("RBProtectCrossFace", 40, {"Turn": 7, "Cross": 16, "Square": 30}, [
    (0, READY), (7, over(READY, pelvis_yaw=-20, chest_yaw=-34, chest_pitch=28, head_yaw=-26, hand_L=(.030, -.420, 1.100), hand_R=(-.330, -.190, 1.030))),
    (16, over(run("L", .8, pelvis=(-.020, -.030, -.260), pelvis_pitch=14, chest_pitch=31), pelvis_yaw=-26, chest_yaw=-30, head_yaw=-10)),
    (28, over(SQUARE, pelvis_yaw=-8, chest_yaw=-12)), (40, SQUARE)])
clip("RBProtectSquareUp", 34, {"See": 5, "Sink": 12, "Set": 19}, [
    (0, over(READY, chest_yaw=-12, head_yaw=-20)), (5, over(READY, pelvis=(.0, -.020, -.250), chest_yaw=-6, head_yaw=-6, hand_L=(.230, -.300, 1.030), hand_R=(-.230, -.290, 1.010))),
    (12, over(SQUARE, pelvis=(.0, .010, -.350), chest_pitch=33, hand_L=(.215, -.280, .960), hand_R=(-.215, -.270, .940))), (20, SQUARE), (34, over(SQUARE, hand_L=(.160, -.420, 1.100), hand_R=(-.160, -.410, 1.090)))], left=False)
clip("RBProtectAdjust", 30, {"Shift": 8, "Set": 20}, [
    (0, SQUARE), (8, over(SQUARE, pelvis=(-.060, .010, -.300), pelvis_bank=5, chest_yaw=-14, chest_bank=-4, head_yaw=-8, hand_R=(-.260, -.380, 1.080), hand_L=(.100, -.420, 1.080))),
    (18, over(SQUARE, pelvis=(-.020, .020, -.335), chest_yaw=-6)), (30, SQUARE)])
clip("RBProtectRecover", 38, {"Catch": 9, "Set": 26}, [
    (0, over(READY, pelvis=(.0, .110, -.260), pelvis_pitch=-6, chest_pitch=6, head_pitch=4, hand_L=(.420, -.240, 1.150), hand_R=(-.420, -.220, 1.130), elbows=WIDE)),
    (9, over(READY, pelvis=(.010, .080, -.340), pelvis_pitch=4, chest_pitch=20, chest_yaw=10, foot_R=(-.230, .260, 0, 24), hand_L=(.330, -.320, 1.030), hand_R=(-.360, -.200, 1.000), elbows=WIDE)),
    (24, over(SQUARE, pelvis=(.0, .030, -.320))), (38, READY)])

# --- Meeting him ----------------------------------------------------------------------------------------------------

# Under his pads with everything he has; his head is at the rusher's chin.
MEETS = pose(pelvis=(.0, -.040, -.330), pelvis_pitch=20, chest_pitch=33, head_pitch=-12, foot_L=(.270, -.070, 0, 4), foot_R=(-.270, .170, 0, 20), foot_yaw=(12, -12), elbows=DOWN, palms=PUSH,
             hand_L=(.140, -.580, 1.120), hand_R=(-.140, -.580, 1.110))
GIVES = over(MEETS, pelvis=(.0, .090, -.400), pelvis_pitch=8, chest_pitch=20, head_pitch=-4, foot_L=(.300, -.150, 0, -4), foot_R=(-.300, .120, 0, 10))
COMES = over(FIGHT, pelvis=(.0, -.090, -.190), pelvis_pitch=17, chest_pitch=30, head_pitch=-6)
BLOW = {"Contact": 1, "Give": 9, "Set": 26}
duet("RBBlockStrike", "BlitzStruck", 36, BLOW, [
    (0, over(MEETS, pelvis=(.0, -.070, -.310), **INSIDE), over(COMES, **CLINGS), .92, 0),
    # He is a size smaller: the blow stops both of them, and then he is the one who gives.
    (8, over(MEETS, pelvis=(.0, .010, -.370), pelvis_pitch=14, chest_pitch=26, **INSIDE), over(COMES, pelvis=(.0, .030, -.180), pelvis_pitch=6, chest_pitch=14, head_pitch=6, **CLINGS), .90, 0),
    (18, over(MEETS, pelvis=(.0, .040, -.350), pelvis_pitch=14, chest_pitch=26, **INSIDE), over(COMES, pelvis=(.0, -.040, -.210), **CLINGS), .90, 0),
    (36, over(MEETS, pelvis=(.0, .020, -.340), **INSIDE), over(COMES, **CLINGS), .90, 0)], left=False)
duet("RBBlockAbsorb", "BlitzAbsorbed", 44, {"Contact": 1, "Fold": 10, "Set": 32}, [
    (0, over(MEETS, **INSIDE), over(COMES, pelvis=(.0, -.110, -.180), **CLINGS), .90, 0),
    # Folded at every joint: ankles, knees, hips, elbows.
    (10, over(GIVES, pelvis=(.0, .130, -.450), pelvis_pitch=4, chest_pitch=17, foot_R=(-.300, .260, 0, 20), **CLINGS), over(COMES, pelvis=(.0, -.150, -.170), pelvis_pitch=20, chest_pitch=36, head_pitch=-10, **INSIDE), .80, 0),
    (20, over(GIVES, pelvis=(.0, .080, -.430), pelvis_pitch=12, chest_pitch=25, chest_yaw=6, foot_L=(.300, -.020, 0, 4), **INSIDE), over(COMES, pelvis=(.0, -.120, -.190), chest_yaw=-8, **INSIDE), .84, 0),
    (44, over(MEETS, pelvis=(.0, .050, -.370), **INSIDE), over(COMES, **CLINGS), .90, 0)])
for name, base, frames, body in (
        ("RBBlockAnchor", over(MEETS, pelvis=(.0, .060, -.390), pelvis_pitch=15, chest_pitch=24, head_pitch=-10, foot_L=(.310, -.040, 0, 6), foot_R=(-.310, .200, 0, 20)), 58, {"hips": .018, "twist": 5, "dip": .016}),
        ("RBBlockDrive", over(MEETS, pelvis=(.0, -.080, -.310), pelvis_pitch=23, chest_pitch=38), 48, {"hips": .022, "twist": 7, "dip": .018}),
        ("RBBlockLoseGround", over(GIVES, pelvis=(.0, .130, -.340), pelvis_pitch=2, chest_pitch=13, head_pitch=2, hand_L=(.170, -.480, 1.180), hand_R=(-.170, -.470, 1.160)), 40, {"hips": .030, "twist": 9, "dip": .024, "hands": .030})):
    clip(name, frames, {"Set": 1}, churn(base, frames, **body), loop=True, left=False)

def redirect(turn, first, second):
    """Both halves are named for the back's side, so the mirror of one is the other's name too."""
    a = [(at, settle(one, two, gap, aside)) for at, one, two, gap, aside in turn]
    b = [(at, settle(two, one, gap, aside)) for at, one, two, gap, aside in turn]
    marks = {"Contact": 1, "Turn": 12, "By": 28}
    sided(first, 42, marks, a)
    sided(second, 42, marks, b)


# The man wants his right side: hips that way, and he runs him by.
redirect([
    (0, over(MEETS, **INSIDE), over(COMES, **CLINGS), .90, 0),
    (12, over(MEETS, pelvis=(-.040, .010, -.350), pelvis_yaw=-12, chest_yaw=-22, chest_bank=-6, head_yaw=-6, hand_L=On("Chest", -1), hand_R=On("Ribs", 1), elbows=DOWN),
         over(COMES, pelvis=(.060, -.030, -.210), pelvis_bank=8, chest_yaw=14, chest_bank=14, **CLINGS), .84, -.18),
    (26, over(MEETS, pelvis=(-.050, -.020, -.310), pelvis_yaw=-28, chest_yaw=-46, chest_bank=-6, head_yaw=-24, hand_L=On("Ribs", -1), hand_R=(-.420, -.420, 1.040), elbows=OUT),
         over(COMES, pelvis=(.070, -.110, -.240), pelvis_bank=12, chest_pitch=38, chest_yaw=24, chest_bank=18, head_yaw=-16, hand_L=(.440, -.160, 1.040), hand_R=(-.120, -.520, 1.080), elbows=OUT), .62, -.52),
    (42, over(READY, pelvis_yaw=-20, chest_yaw=-30, head_yaw=-24), over(RUNNING, chest_yaw=10), .3, -.8)], "RBBlockRedirectRight", "BlitzRedirectedRight")
# He cannot hold him, so he helps him past the depth of the quarterback.
duet("RBBlockPushPast", "BlitzPushedPast", 40, {"Contact": 1, "Push": 11, "By": 22}, [
    (0, over(MEETS, chest_yaw=-20, hand_L=On("Chest", -1), hand_R=On("Ribs", 1)), over(COMES, chest_yaw=16, **CLINGS), .80, -.24),
    (11, over(MEETS, pelvis=(-.040, -.070, -.270), pelvis_yaw=-24, chest_yaw=-42, head_yaw=-20, hand_L=On("Ribs", -1), hand_R=On("Back", 1), elbows=OUT),
         over(COMES, pelvis=(.060, -.130, -.230), pelvis_pitch=20, chest_pitch=42, chest_bank=12, hand_L=(.460, -.200, 1.020), hand_R=(-.200, -.540, 1.060), elbows=OUT), .50, -.60),
    (22, over(MEETS, pelvis=(-.050, -.110, -.240), pelvis_yaw=-36, chest_yaw=-58, chest_pitch=36, head_yaw=-24, hand_L=(-.260, -.560, 1.160), hand_R=(-.520, -.300, 1.100), elbows=OUT), over(RUN_R, chest_pitch=32, chest_bank=6), .10, -.85),
    (40, over(READY, pelvis_yaw=-24, chest_yaw=-34, head_yaw=-30), RUN_L, -.3, -.9)])
SAT = 26
duet("RBBlockCollapse", "BlitzRunsOver", 66, {"Lift": 8, "LoserOff": 24, "Loss": SAT, "WinnerOff": 29, "Land": 40}, [
    (0, over(GIVES, **CLINGS), over(COMES, **INSIDE), .86, 0),
    (10, over(GIVES, pelvis=(.0, .180, -.380), pelvis_pitch=-6, chest_pitch=4, head_pitch=8, foot_L=(.300, -.200, 0, -8), foot_R=(-.300, .060, 0, 0), **CLINGS), over(COMES, pelvis=(.0, -.200, -.230), pelvis_pitch=20, chest_pitch=35, **UNDER), .86, 0),
    (SAT, over(GIVES, pelvis=(.0, .340, -.560), pelvis_pitch=-32, chest_pitch=-22, head_pitch=14, foot_L=(.290, -.320, .060, -20), foot_R=(-.290, -.120, .010, -8), hand_L=On("Shoulder", -1), hand_R=(-.560, .160, .840), knee_pole=(0, -.85, .50), **FLOWN),
          over(COMES, pelvis=(.0, -.320, -.210), pelvis_pitch=26, chest_pitch=46, head_pitch=4, **INSIDE), .90, 0),
    (40, over(OVER_HEELS, pelvis=(.0, .440, -.800), pelvis_pitch=-56, chest_pitch=-44, hand_L=(.540, .600, .170), hand_R=(-.520, .580, .160)), over(RUNNING, pelvis=(.0, -.150, -.150), pelvis_pitch=14, chest_pitch=34, hand_L=(.300, -.480, 1.000), hand_R=(-.300, -.360, .950), elbows=OUT), 1.1, 0),
    (52, ON_HIS_BACK, RUNNING, 1.1, 0), (66, over(ON_HIS_BACK, chest_yaw=8, head_bank=10), RUNNING, 1.1, 0)], left=False)
# Both hands through the place he was.
clip("RBBlockMiss", 40, {"Swing": 6, "Past": 14, "Look": 24}, [
    (0, over(MEETS, chest_yaw=-6)), (6, over(MEETS, pelvis=(.0, -.150, -.300), pelvis_pitch=26, chest_pitch=46, hand_L=(.120, -.760, 1.050), hand_R=(-.140, -.760, 1.030))),
    (14, over(MEETS, pelvis=(-.020, -.120, -.320), pelvis_pitch=26, chest_pitch=50, chest_yaw=-24, head_yaw=-34, hand_L=(.060, -.640, .820), hand_R=(-.420, -.460, .880), elbows=OUT)),
    (26, over(READY, pelvis_yaw=-24, chest_yaw=-46, chest_pitch=30, head_yaw=-50, hand_L=(.120, -.400, 1.000), hand_R=(-.460, -.060, .960), elbows=WIDE)), (40, over(RUN_R, chest_yaw=-20, head_yaw=-26))])
clip("RBBlockRecover", 40, {"Catch": 8, "Again": 24}, [
    (0, over(GIVES, pelvis=(.0, .160, -.300), hand_L=(.380, -.300, 1.200), hand_R=(-.360, -.260, 1.160), elbows=WIDE)), (8, over(GIVES, pelvis=(.0, .110, -.420), chest_pitch=26, foot_R=(-.280, .300, 0, 26), hand_L=(.260, -.360, 1.040), hand_R=(-.260, -.340, 1.020))),
    (24, over(MEETS, pelvis=(.0, .010, -.350), hand_L=(.170, -.460, 1.090), hand_R=(-.170, -.450, 1.080))), (40, MEETS)])

# --- At his legs ----------------------------------------------------------------------------------------------------

C = 14
CUT = {"Sink": 5, "Contact": C, "Land": 22, "Settle": 40}
GOES = pose(pelvis=(.0, -.080, -.430), pelvis_pitch=36, chest_pitch=58, head_pitch=14, foot_L=(.200, .160, 0, 40), foot_R=(-.200, .300, .040, 60), hand_L=(.260, -.480, .620), hand_R=(-.260, -.460, .600), elbows=OUT, palms=PUSH)


def cut(name, turn, mirror=None):
    """Shoulder across both thighs, body behind it, and then the turf: along his side when he goes at an angle."""
    clip(name, 52, CUT, [
        (0, over(READY, pelvis=(.0, -.030, -.250), chest_pitch=30)), (6, over(GOES, chest_yaw=turn * .5, chest_bank=-turn * .3)),
        (C, pose(pelvis=(.0, -.200, -.620), pelvis_pitch=60, pelvis_yaw=turn * .5, pelvis_bank=-turn * .4, chest_pitch=74, chest_yaw=turn, chest_bank=-turn * .6, head_pitch=34, head_yaw=-turn * .5, foot_L=(.170, .440, .030, 92), foot_R=(-.180, .480, .070, 100),
                 hand_L=(.300, -.640, .420), hand_R=(-.300, -.640, .400), elbows=OUT, palms=FLAT_PALMS, knee_pole=(0, -.60, -.70))),
        (24, over(ground_pose(), pelvis=(.0, -.260, -.800), pelvis_bank=-turn * .5, chest_yaw=turn * .6, chest_bank=-turn * .7, hand_L=(.340, -.760, .170), hand_R=(-.330, -.760, .170))),
        (40, over(ground_pose(), pelvis=(.0, -.260, -.800), chest_pitch=76, head_pitch=26, head_yaw=-24, hand_L=(.330, -.700, .170), hand_R=(-.320, -.690, .170))),
        (52, over(ground_pose(), pelvis=(.0, -.240, -.780), chest_pitch=72, head_pitch=18, head_yaw=-34, hand_L=(.320, -.660, .170), hand_R=(-.310, -.650, .170)))], left=mirror is not None, left_name=mirror)


cut("RBCutBlockFront", 0)
cut("RBCutBlockAngleRight", 26, "RBCutBlockAngleLeft")
clip("RBCutBlockMiss", 50, {"Miss": 1, "Flat": 8, "Look": 20, "Push": 34}, [
    (0, pose(pelvis=(.0, -.200, -.620), pelvis_pitch=60, chest_pitch=74, head_pitch=34, foot_L=(.170, .440, .030, 92), foot_R=(-.180, .480, .070, 100), hand_L=(.300, -.640, .420), hand_R=(-.300, -.640, .400), elbows=OUT, palms=FLAT_PALMS, knee_pole=(0, -.60, -.70))),
    (9, over(ground_pose(), pelvis=(.0, -.290, -.800), hand_L=(.260, -.980, .170), hand_R=(-.280, -.960, .170))), (22, over(ground_pose(), chest_pitch=74, head_pitch=22, head_yaw=-40, hand_L=(.330, -.820, .170), hand_R=(-.320, -.800, .170))),
    (36, over(ground_pose(), pelvis=(.0, -.260, -.740), pelvis_pitch=64, chest_pitch=62, chest_yaw=-12, head_pitch=4, head_yaw=-46, hand_L=(.310, -.640, .170), hand_R=(-.300, -.620, .170), foot_R=(-.200, .360, .020, 112))),
    (50, _half_kneel(pelvis=(.0, -.180, -.510), chest_pitch=44, head_yaw=-40))])
# The man is already by: he turns after him from the ground.
clip("RBCutBlockAvoided", 50, {"Miss": 1, "Turn": 16, "Push": 32}, [
    (0, pose(pelvis=(.0, -.200, -.620), pelvis_pitch=60, chest_pitch=74, head_pitch=34, foot_L=(.170, .440, .030, 92), foot_R=(-.180, .480, .070, 100), hand_L=(.300, -.640, .420), hand_R=(-.300, -.640, .400), elbows=OUT, palms=FLAT_PALMS, knee_pole=(0, -.60, -.70))),
    (8, over(ground_pose(), pelvis=(.0, -.270, -.790), chest_yaw=-18, head_yaw=-20, hand_L=(.300, -.800, .170), hand_R=(-.520, -.560, .560))),
    (18, pose(pelvis=(.110, -.140, -.740), pelvis_pitch=40, pelvis_bank=34, chest_pitch=52, chest_bank=26, chest_yaw=-30, head_pitch=6, head_yaw=-48, foot_L=(.120, .320, .010, 86), foot_R=(-.120, .260, .060, 80), hand_L=(.460, -.560, .160), hand_R=(-.480, -.360, .520),
              elbows=OUT, palms=FLAT_PALMS, knee_pole=(.20, -.80, -.10))), (50, _half_kneel(pelvis=(.0, -.140, -.500), chest_pitch=40, chest_yaw=-18, head_yaw=-46))])
clip("RBCutBlockRecover", 54, {"Push": 10, "Knee": 26, "Up": 44}, [
    (0, over(ground_pose(), pelvis=(.0, -.240, -.780), chest_pitch=72, head_pitch=18, head_yaw=-34, hand_L=(.320, -.660, .170), hand_R=(-.310, -.650, .170))),
    (12, over(ground_pose(), pelvis=(.0, -.200, -.680), pelvis_pitch=56, chest_pitch=58, head_pitch=4, head_yaw=-30, hand_L=(.300, -.560, .170), hand_R=(-.290, -.540, .170), foot_L=(.190, .420, .010, 104), foot_R=(-.200, .260, .030, 80))),
    (27, _half_kneel(pelvis=(.0, -.150, -.480), head_yaw=-26)), (42, over(READY, pelvis=(.0, -.060, -.320), chest_pitch=36, head_yaw=-20)), (54, over(RUN_L, chest_pitch=22, head_yaw=-16))])

# --- The man it is meant for ---------------------------------------------------------------------------------------

clip("DefenderCutAvoid", 38, {"See": 3, "Contact": 6, "By": 20}, [
    (0, over(RUN_R, chest_pitch=22, head_pitch=14)), (6, over(BREAKDOWN, pelvis=(.060, .030, -.260), pelvis_bank=9, chest_pitch=33, chest_bank=-10, head_pitch=26, foot_R=(-.120, .100, .130, 8), hand_L=(.240, -.540, .760), hand_R=(-.190, -.570, .700), palms=FLAT_PALMS)),
    (14, over(BREAKDOWN, pelvis=(.090, .0, -.230), pelvis_bank=6, chest_pitch=28, chest_yaw=-12, head_pitch=14, head_yaw=-8, hand_L=(.360, -.400, .840), hand_R=(-.150, -.560, .720), palms=FLAT_PALMS)), (26, over(RUN_L, chest_pitch=24, chest_bank=-6)), (38, RUN_R)])
# Both feet come up as the shoulder goes under.
clip("DefenderCutHurdle", 44, {"Plant": 2, "Contact": 7, "Top": 13, "Land": 24}, [
    (0, over(RUN_R, pelvis=(.0, -.020, -.210), chest_pitch=22, head_pitch=14)), (4, over(BREAKDOWN, pelvis=(.0, .0, -.300), chest_pitch=32, head_pitch=18, hand_L=(.360, .020, .960), hand_R=(-.360, .040, .950))),
    (13, pose(pelvis=(.0, -.050, .200), pelvis_pitch=6, chest_pitch=30, head_pitch=14, foot_L=(.200, -.190, .560, 6), foot_R=(-.190, .260, .500, 62), hand_L=(.480, -.340, 1.500), hand_R=(-.500, -.180, 1.420), elbows=WIDE, knee_pole=(0, -1, .1))),
    (24, over(BREAKDOWN, pelvis=(.010, -.030, -.270), chest_pitch=32, hand_L=(.440, -.300, 1.060), hand_R=(-.420, -.200, 1.020), elbows=WIDE)), (44, RUN_L)])
clip("DefenderCutStumble", 56, {"Contact": 1, "Trip": 8, "HandDown": 20, "Gather": 38}, [
    (0, over(RUN_R, chest_pitch=22)), (7, pose(pelvis=(.020, -.130, -.250), pelvis_pitch=26, chest_pitch=48, chest_bank=8, head_pitch=6, foot_L=(.210, .260, .060, 50), foot_R=(-.200, .160, .160, 40), hand_L=(.380, -.580, .960), hand_R=(-.360, -.520, .940), elbows=WIDE)),
    (19, pose(pelvis=(.040, -.170, -.480), pelvis_pitch=36, chest_pitch=66, chest_bank=12, head_pitch=6, foot_L=(.220, -.300, 0, 0), foot_R=(-.200, .400, .020, 64), hand_L=(.430, -.700, .150), hand_R=(-.320, -.480, .640), elbows=OUT, palms=FLAT_PALMS)),
    (36, over(BREAKDOWN, pelvis=(.010, -.080, -.350), pelvis_pitch=20, chest_pitch=42, head_pitch=-4, hand_L=(.360, -.480, .720))), (56, over(RUN_L, chest_pitch=24))])
clip("DefenderCutFall", 58, {"Contact": 1, "Over": 9, "Land": 24, "Settle": 44}, [
    (0, over(RUN_R, chest_pitch=22)), (9, pose(pelvis=(.0, -.260, -.300), pelvis_pitch=50, chest_pitch=68, head_pitch=20, foot_L=(.170, .420, .260, 86), foot_R=(-.170, .330, .360, 80), hand_L=(.320, -.880, .760), hand_R=(-.320, -.900, .720), elbows=PRONE_ELBOWS, knee_pole=(0, -.70, -.60))),
    (18, pose(pelvis=(.0, -.340, -.640), pelvis_pitch=72, chest_pitch=82, head_pitch=42, foot_L=(.160, .480, .300, 128), foot_R=(-.160, .440, .340, 120), hand_L=(.330, -1.060, .240), hand_R=(-.320, -1.060, .230), elbows=PRONE_ELBOWS, palms=FLAT_PALMS, knee_pole=(0, -.40, -.92))),
    (30, over(ground_pose(), hand_L=(.360, -.980, .180), hand_R=(-.340, -.960, .180))), (58, over(ground_pose(1), head_pitch=40, head_yaw=20))])
clip("DefenderCutRecover", 48, {"Knee": 14, "Up": 32}, [
    (0, over(ground_pose(), pelvis=(.0, -.260, -.740), pelvis_pitch=62, chest_pitch=64, head_pitch=8, hand_L=(.300, -.660, .170), hand_R=(-.290, -.640, .170), foot_L=(.190, .440, .010, 116), foot_R=(-.200, .260, .030, 84))),
    (15, _half_kneel(pelvis=(.0, -.180, -.460), chest_pitch=40)), (31, over(BREAKDOWN, pelvis=(.0, -.090, -.280), chest_pitch=36)), (48, over(RUN_L, chest_pitch=22))])

# --- One hit and out ------------------------------------------------------------------------------------------------

CHIP = {"Load": 4, "Contact": 8, "Off": 15, "Go": 24}
OUT_R = over(run("L", 1.0, pelvis=(.0, -.040, -.180), pelvis_pitch=10, chest_pitch=24, chest_yaw=-26, head_yaw=-24), pelvis_yaw=-12)
# Two hands into the near ribs of somebody who is looking at the tackle.
sided("RBChipRight", 38, CHIP, [
    (0, over(READY, chest_yaw=-8)), (4, over(SQUARE, chest_yaw=-20, head_yaw=-12, hand_L=(.120, -.330, 1.010), hand_R=(-.260, -.250, .990))),
    (8, over(MEETS, pelvis=(-.030, -.110, -.280), pelvis_yaw=-14, chest_yaw=-28, head_yaw=-14, hand_L=(-.050, -.680, 1.190), hand_R=(-.320, -.580, 1.170))),
    (15, over(READY, pelvis=(-.010, -.030, -.250), pelvis_yaw=-6, chest_yaw=-12, head_yaw=-30, hand_L=(.120, -.460, 1.120), hand_R=(-.330, -.330, 1.060), elbows=OUT)), (24, OUT_R), (38, over(RUN_R, chest_yaw=-4, head_yaw=-16))])
clip("RBChipShoulder", 38, CHIP, [
    (0, READY), (4, over(SQUARE, pelvis=(.0, -.020, -.330), chest_yaw=20, chest_bank=-6, hand_L=(.140, -.260, 1.020), hand_R=(-.130, -.250, 1.000), elbows=OUT)),
    (8, over(MEETS, pelvis=(-.040, -.140, -.250), pelvis_yaw=10, chest_pitch=30, chest_yaw=38, chest_bank=-14, head_yaw=-10, head_bank=10, hand_L=(.170, -.250, 1.140), hand_R=(-.080, -.290, 1.180), elbows=OUT)),
    (15, over(READY, pelvis=(.0, -.040, -.240), chest_yaw=14, head_yaw=-22, hand_L=(.300, -.200, 1.040))), (25, OUT_R), (38, RUN_R)])
clip("RBChipHand", 34, {"Load": 3, "Contact": 7, "Off": 12, "Go": 20}, [
    (0, over(RUN_L, chest_pitch=20)), (3, over(RUN_L, chest_yaw=14, hand_R=(-.250, -.180, 1.100))), (7, over(RUN_R, pelvis=(.0, -.040, -.190), chest_yaw=-24, head_yaw=-20, hand_R=(-.240, -.660, 1.240), hand_L=(.300, -.120, 1.040), elbows=OUT, palms=PUSH)),
    (13, over(RUN_L, chest_yaw=-8, head_yaw=-26, hand_R=(-.380, -.360, 1.100), elbows=OUT)), (22, OUT_R), (34, RUN_R)])
clip("RBChipRedirect", 40, CHIP, [
    (0, READY), (4, over(SQUARE, chest_yaw=-14, hand_L=(.140, -.340, 1.020), hand_R=(-.240, -.280, 1.000))), (8, over(MEETS, pelvis=(-.020, -.110, -.290), chest_yaw=-24, hand_L=(-.030, -.660, 1.180), hand_R=(-.300, -.600, 1.150))),
    # He finishes through the hip: arms long, trunk behind them.
    (16, over(MEETS, pelvis=(-.050, -.160, -.230), pelvis_yaw=-20, chest_pitch=34, chest_yaw=-50, head_yaw=-22, hand_L=(-.260, -.640, 1.200), hand_R=(-.520, -.440, 1.160), elbows=OUT)), (28, OUT_R), (40, RUN_R)])
clip("RBChipMiss", 38, {"Swing": 7, "Go": 22}, [
    (0, READY), (7, over(MEETS, pelvis=(-.030, -.150, -.280), pelvis_pitch=24, chest_pitch=44, chest_yaw=-26, hand_L=(-.060, -.720, 1.060), hand_R=(-.330, -.640, 1.040))),
    (15, over(READY, pelvis=(.020, -.040, -.270), chest_yaw=-30, chest_bank=8, head_yaw=-20, hand_L=(.060, -.520, .960), hand_R=(-.480, -.240, 1.000), elbows=WIDE)), (26, OUT_R), (38, RUN_R)])
# Hands off him, head round for the ball, and out through the flat.
clip("RBChipReleaseFlat", 40, {"Off": 5, "Turn": 14, "Go": 26}, [
    (0, over(READY, hand_L=(.140, -.480, 1.140), hand_R=(-.180, -.460, 1.120))), (6, over(READY, pelvis=(-.020, .0, -.270), pelvis_yaw=-16, chest_yaw=-28, head_yaw=-30, hand_L=(.060, -.400, 1.080), hand_R=(-.360, -.120, 1.020), elbows=OUT)),
    (15, over(run("L", 1.1, pelvis=(.0, -.050, -.210), pelvis_pitch=12, chest_pitch=30, chest_yaw=-30, head_yaw=-20), pelvis_yaw=-18)), (27, over(run("R", 1.0, pelvis=(.0, -.040, -.170), pelvis_pitch=9, chest_pitch=22, chest_yaw=6), head_yaw=44)), (40, over(RUN_L, head_yaw=36))])
clip("RBChipReleaseMiddle", 40, {"Off": 5, "Up": 14, "Go": 26}, [
    (0, over(READY, hand_L=(.140, -.480, 1.140), hand_R=(-.180, -.460, 1.120))), (6, over(READY, pelvis=(.0, -.040, -.290), chest_pitch=34, chest_yaw=18, chest_bank=6, head_yaw=-8, hand_L=(.320, -.140, 1.020), hand_R=(-.080, -.460, 1.060), elbows=OUT)),
    (15, run("R", 1.1, pelvis=(.0, -.080, -.220), pelvis_pitch=15, chest_pitch=36, chest_yaw=12, head_pitch=-10)), (27, over(run("L", 1.0, pelvis=(.0, -.050, -.170), pelvis_pitch=10, chest_pitch=24, chest_yaw=-10), head_yaw=-24)), (40, over(RUN_R, head_yaw=-18))])
# Nobody came.  One more look and he is a receiver.
clip("RBCheckAndRelease", 48, {"Look": 9, "Clear": 18, "Go": 30}, [
    (0, READY), (9, over(READY, chest_yaw=-18, head_yaw=-36)), (18, over(READY, pelvis=(.010, -.010, -.260), chest_yaw=10, head_yaw=20, hand_L=(.240, -.260, 1.050), hand_R=(-.220, -.280, 1.040))),
    (28, over(run("L", 1.0, pelvis=(.0, -.060, -.215), pelvis_pitch=12, chest_pitch=31, chest_yaw=-24, head_yaw=-14), pelvis_yaw=-12)), (48, over(RUN_R, head_yaw=22))])
# What a chip does to the man it lands on: his near side stops, the rest of him does not.
clip("RusherChipped", 40, {"Contact": 1, "Knocked": 7, "Again": 26}, [
    (0, FIGHT), (7, over(FIGHT, pelvis=(.060, .030, -.250), pelvis_bank=12, chest_pitch=16, chest_bank=20, chest_yaw=20, head_bank=-10, hand_L=(.460, -.420, 1.120), hand_R=(-.040, -.560, 1.240))),
    (17, over(FIGHT, pelvis=(.040, .020, -.290), pelvis_bank=5, chest_pitch=28, chest_bank=8, chest_yaw=8, hand_L=(.300, -.480, 1.080), hand_R=(-.140, -.540, 1.140))), (40, FIGHT)])

# --- A draw starts as protection --------------------------------------------------------------------------------------

clip("RBDrawPassSet", 34, {"Step": 7, "Set": 20}, [
    (0, READY), (7, over(READY, pelvis=(.020, -.050, -.230), pelvis_pitch=13, chest_pitch=27, chest_yaw=-7, hand_L=(.175, -.380, 1.100), hand_R=(-.215, -.260, 1.050))), (20, over(SQUARE, pelvis=(.0, .015, -.290))), (34, over(READY, pelvis=(.0, .010, -.255)))])
clip("RBDrawScan", 60, {"Look": 12, "Back": 44}, [
    (0, READY), (12, over(READY, pelvis_yaw=-5, chest_yaw=-17, head_yaw=-30)), (28, over(READY, chest_yaw=-20, head_yaw=-22, pelvis=(-.012, .010, -.245))), (44, over(READY, chest_yaw=6, head_yaw=14)), (60, READY)])
# Hands still up as if to block; the weight is already coming off the outside foot.
clip("RBDrawDelay", 36, {"Shift": 12, "Open": 28}, [
    (0, READY), (12, over(READY, pelvis=(.030, .010, -.250), pelvis_bank=-3, chest_yaw=4, hand_L=(.190, -.320, 1.090))), (26, over(READY, pelvis=(.010, -.030, -.250), chest_pitch=26, chest_yaw=10, head_yaw=8, hand_L=(.130, -.360, 1.170), hand_R=(-.140, -.330, 1.040))),
    (36, over(READY, pelvis=(.0, -.050, -.240), chest_pitch=28, chest_yaw=12, hand_L=(.120, -.370, 1.200), hand_R=(-.120, -.330, 1.010)))])
clip("RBDrawAccelerate", 42, {"Read": 6, "Punch": 14, "Drive": 26}, [
    (0, over(RUN_R, pelvis=(.0, -.030, -.250), pelvis_pitch=13, chest_pitch=32, right_tuck=1.0, hand_R=(-.170, -.300, 1.120), hand_L=(.080, -.330, 1.100))),
    (7, over(RUN_L, pelvis=(.0, -.030, -.280), pelvis_pitch=14, chest_pitch=34, chest_yaw=10, head_yaw=12, right_tuck=1.0, hand_R=(-.170, -.300, 1.120), hand_L=(.220, -.350, 1.060))),
    (16, over(run("L", 1.2, pelvis=(.0, -.080, -.230), pelvis_pitch=16, chest_pitch=38, chest_yaw=-13, head_pitch=-12), right_tuck=1.0, hand_R=(-.170, -.300, 1.120))),
    (28, over(run("R", 1.1, pelvis=(.0, -.060, -.180), pelvis_pitch=11, chest_pitch=28, chest_yaw=12, head_pitch=-7), right_tuck=1.0, hand_R=(-.170, -.300, 1.120))), (42, over(RUN_L, right_tuck=1.0, hand_R=(-.170, -.300, 1.120)))])
