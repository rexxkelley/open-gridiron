"""Author the M3 contact action library on the unchanged M1 practice rig.

Every clip is in place: Root stays at the ground origin and only the pelvis and
deform joints move.  The pelvis carries crouch, weight transfer and the body
line of a fall; it is a pose offset, not ground-root motion.  Feet are solved
against the real cleat geometry and the arms use a two-bone solve, so the
contact poses survive the existing 1.912 m reference height.

Paired contact is cosmetic.  No clip assumes an opponent transform: the client
aligns a partner from committed contact orientation, facing and fraction, then
plays the matching clip.  All samples are baked at 60 FPS with one key per
frame.  Phase markers are stored as action pose markers and in CLIPS below.
"""

from math import radians, sqrt

from pathlib import Path
import sys

import bpy
from mathutils import Quaternion, Vector

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from action_curves import elbow_plane, sample, smooth_band

SIDES = (("L", 1), ("R", -1))
SOCKETS = ("HelmetSocket", "ShoulderSocket.L", "ShoulderSocket.R",
           "HandSocket.L", "HandSocket.R")
FPS = 60

DEFAULT_POSE = {
    "pelvis": (0.012, 0.0, -0.107),
    "pelvis_pitch": 0.0,
    "pelvis_bank": 0.0,
    "pelvis_yaw": 0.0,
    "chest_pitch": 12.0,
    "chest_bank": 0.0,
    "chest_yaw": 0.0,
    "head_pitch": 0.0,
    "head_bank": 0.0,
    "head_yaw": 0.0,
    "foot_L": (0.195, -0.064, 0.0, 0.0),
    "foot_R": (-0.195, 0.064, 0.0, 0.0),
    "hand_L": (0.058, -0.228, 1.232),
    "hand_R": (-0.058, -0.162, 1.242),
    # Knees bend toward this armature-space direction.  Upright poses bend
    # forward; lying poses lift the knees clear of the floor.
    "knee_pole": (0.0, -1.0, 0.0),
}

# frames = sampled intervals; the action spans frames 1..frames+1.  Phase
# markers are 1-based frame indices at 60 FPS.  Durations exclude the duplicated
# end sample and equal frames / FPS.
CLIPS = {
    "TackleWrap": {
        "frames": 48, "loop": False,
        "phases": {"Engage": 7, "Impact": 16, "Settle": 40},
        "speed": 1.0, "blend_in": 0.10, "blend_out": 0.20,
    },
    "TackleDive": {
        "frames": 60, "loop": False,
        "phases": {"Engage": 10, "Impact": 30, "Settle": 54},
        "speed": 1.0, "blend_in": 0.10, "blend_out": 0.25,
    },
    "WrapDriveFinish": {
        "frames": 51, "loop": False,
        "phases": {"Shoulder": 8, "Drive": 18, "KneeDown": 33, "Settle": 51},
        "speed": 1.0, "blend_in": 0.07, "blend_out": 0.12,
    },
    "WrapDrivenDown": {
        "frames": 51, "loop": False,
        "phases": {"Brace": 8, "Plant": 18, "HipDown": 33, "Settle": 51},
        "speed": 1.0, "blend_in": 0.07, "blend_out": 0.12,
    },
    "WrapDrivenDownRight": {
        "frames": 51, "loop": False,
        "phases": {"Brace": 8, "Plant": 18, "HipDown": 33, "Settle": 51},
        "speed": 1.0, "blend_in": 0.07, "blend_out": 0.12,
    },
    "Stumble": {
        "frames": 42, "loop": False,
        "phases": {"Impact": 6, "Stagger": 18, "Recover": 36},
        "speed": 1.0, "blend_in": 0.08, "blend_out": 0.20,
    },
    "BrokenTackle": {
        "frames": 48, "loop": False,
        "phases": {"Engage": 8, "Break": 26, "Drive": 42},
        "speed": 1.0, "blend_in": 0.10, "blend_out": 0.15,
    },
    "FallForward": {
        "frames": 45, "loop": False,
        "phases": {"Loss": 6, "Fall": 24, "Impact": 34, "Settle": 45},
        "speed": 1.0, "blend_in": 0.10, "blend_out": 0.20,
    },
    "Grounded": {
        "frames": 72, "loop": True,
        "phases": {"Settle": 1, "BreathIn": 24, "BreathOut": 48},
        "speed": 1.0, "blend_in": 0.15, "blend_out": 0.20,
    },
    "GetUp": {
        "frames": 78, "loop": False,
        "phases": {"Push": 12, "Knee": 36, "Rise": 60, "Stand": 78},
        "speed": 1.0, "blend_in": 0.15, "blend_out": 0.15,
    },
    "OLStance": {
        "frames": 60, "loop": True,
        "phases": {"Set": 1, "SwayLeft": 16, "SwayRight": 46},
        "speed": 1.0, "blend_in": 0.15, "blend_out": 0.12,
    },
    "DLStance": {
        "frames": 60, "loop": True,
        "phases": {"Set": 1, "SwayLeft": 16, "SwayRight": 46},
        "speed": 1.0, "blend_in": 0.15, "blend_out": 0.12,
    },
    "BlockEngage": {
        "frames": 36, "loop": False,
        "phases": {"Engage": 8, "Impact": 16, "Lock": 30},
        "speed": 1.0, "blend_in": 0.10, "blend_out": 0.12,
    },
    "BlockDrive": {
        "frames": 48, "loop": True,
        "phases": {"Load": 8, "Drive": 20, "Plant": 40},
        "speed": 1.0, "blend_in": 0.10, "blend_out": 0.15,
    },
    "BullRush": {
        "frames": 48, "loop": False,
        "phases": {"Burst": 8, "Contact": 20, "Drive": 40},
        "speed": 1.0, "blend_in": 0.10, "blend_out": 0.15,
    },
    "BullRushDrive": {
        "frames": 48, "loop": True,
        "phases": {"LeftStep": 13, "RightStep": 37},
        "speed": 1.0, "blend_in": 0.12, "blend_out": 0.15,
    },
    "BlockShed": {
        "frames": 42, "loop": False,
        "phases": {"Engage": 6, "Swipe": 18, "Shed": 30, "Settle": 42},
        "speed": 1.0, "blend_in": 0.08, "blend_out": 0.15,
    },
    "CatchElevated": {
        "frames": 54, "loop": False,
        "phases": {"Plant": 8, "Jump": 20, "Catch": 30, "Land": 46},
        "speed": 1.0, "blend_in": 0.10, "blend_out": 0.15,
    },
    "PassBreakup": {
        "frames": 48, "loop": False,
        "phases": {"Shuffle": 8, "Plant": 18, "Swat": 28, "Land": 40},
        "speed": 1.0, "blend_in": 0.08, "blend_out": 0.15,
    },
    "CarryProtect": {
        "frames": 48, "loop": True,
        "phases": {"Set": 1, "StepLeft": 12, "Contact": 24, "StepRight": 36},
        "speed": 1.0, "blend_in": 0.15, "blend_out": 0.12,
    },
}


def pose(**overrides):
    values = dict(DEFAULT_POSE)
    values.update(overrides)
    return values


def pitch(degrees):
    return Quaternion((1, 0, 0), radians(degrees))


def bank(degrees):
    return Quaternion((0, 1, 0), radians(degrees))


def yaw(degrees):
    return Quaternion((0, 0, 1), radians(degrees))


def world_rotation(rig, name, delta):
    """Set the current bone orientation relative to its armature-space rest orientation."""
    bone = rig.pose.bones[name]
    rest = bone.bone.matrix_local.to_quaternion()
    parent = bone.parent
    parent_delta = parent.matrix.to_quaternion() @ parent.bone.matrix_local.to_quaternion().inverted()
    bone.rotation_quaternion = rest.inverted() @ parent_delta.inverted() @ delta @ rest
    bpy.context.view_layer.update()


def leg(rig, side, target, foot_delta, pole):
    names = [f"{part}.{side}" for part in ("Thigh", "Shin", "Foot")]
    thigh, shin, foot = (rig.pose.bones[name] for name in names)
    hip = thigh.head.copy()
    upper, lower = thigh.bone.length, shin.bone.length
    direction = target - hip
    length = min(upper + lower - .0001, direction.length)
    direction.normalize()
    along = (upper * upper - lower * lower + length * length) / (2 * length)
    bend = (Vector(pole) - direction * Vector(pole).dot(direction)).normalized()
    knee = hip + direction * along + bend * sqrt(max(0, upper * upper - along * along))
    ankle = hip + direction * length
    upper_rest = shin.bone.head_local - thigh.bone.head_local
    lower_rest = foot.bone.head_local - shin.bone.head_local
    world_rotation(rig, names[0], upper_rest.rotation_difference(knee - hip))
    world_rotation(rig, names[1], lower_rest.rotation_difference(ankle - knee))
    world_rotation(rig, names[2], foot_delta)


def boot(boot_vertices, side, x, forward, lift, angle):
    rotation = pitch(angle)
    points = boot_vertices[side]
    sole = min((rotation @ point).z for point in points)
    return side, Vector((x, -forward, lift - sole)), rotation


def plant_feet(rig, targets, pole):
    # Keep a little knee flex at the longest reach, including heel and toe
    # contact frames.  This only lowers the pelvis when a target is out of
    # reach; airborne targets above the floor leave it alone.
    trim = 0
    for side, target, _ in targets:
        thigh = rig.pose.bones[f"Thigh.{side}"]
        shin = rig.pose.bones[f"Shin.{side}"]
        difference = thigh.head - target
        reach = .992 * (thigh.bone.length + shin.bone.length)
        horizontal = difference.x ** 2 + difference.y ** 2
        vertical = sqrt(max(0, reach ** 2 - horizontal))
        trim = max(trim, difference.z - vertical)
    pelvis = rig.pose.bones["Pelvis"]
    pelvis.location -= pelvis.bone.matrix_local.to_quaternion().inverted() @ Vector((0, 0, trim))
    bpy.context.view_layer.update()
    for side, target, rotation in targets:
        leg(rig, side, target, rotation, pole)


def pole_for(side, target, shoulder):
    sign = 1 if side == "L" else -1
    rise = target.z - shoulder.z
    reach = target.y - shoulder.y
    tucked = Vector((sign, .15, -.60))
    backswing = Vector((sign, .70, .10))
    overhead = Vector((sign, .45, .15))
    pole = tucked.lerp(backswing, smooth_band(reach, -.06, .18))
    punch = smooth_band(-reach, .02, .22) * (1 - smooth_band(abs(rise), .13, .40))
    pole = pole.lerp(Vector((sign, .80, .05)), punch)
    pole = pole.lerp(Vector((sign, .25, .95)), 1 - smooth_band(target.z, .40, .70))
    return pole.lerp(overhead, smooth_band(rise, .03, .33))

def arm(rig, side, target, bend_history):
    upper = rig.pose.bones[f"UpperArm.{side}"]
    fore = rig.pose.bones[f"Forearm.{side}"]
    shoulder = upper.head.copy()
    direction = Vector(target) - shoulder
    upper_length, lower_length = upper.bone.length, fore.bone.length
    maximum = (upper_length + lower_length) * .995
    error = max(0.0, direction.length - maximum)
    length = max(abs(upper_length - lower_length) + .0001, min(direction.length, maximum))
    if direction.length < 1e-5:
        return error
    direction.normalize()
    along = (upper_length * upper_length - lower_length * lower_length + length * length) / (2 * length)
    pole = pole_for(side, Vector(target), shoulder)
    bend = elbow_plane(direction, pole, bend_history.get(side), radians(480 / FPS))
    bend_history[side] = (direction.copy(), bend)
    elbow = shoulder + direction * along + bend * sqrt(max(0, upper_length * upper_length - along * along))
    wrist = shoulder + direction * length
    upper_rest = fore.bone.head_local - upper.bone.head_local
    lower_rest = fore.bone.tail_local - fore.bone.head_local
    world_rotation(rig, upper.name, upper_rest.rotation_difference(elbow - shoulder))
    world_rotation(rig, fore.name, lower_rest.rotation_difference(wrist - elbow))
    return error


def body_pose(rig, values):
    pelvis = rig.pose.bones["Pelvis"]
    pelvis.location = pelvis.bone.matrix_local.to_quaternion().inverted() @ Vector(values["pelvis"])
    world_rotation(rig, "Pelvis",
                   bank(values["pelvis_bank"]) @ pitch(values["pelvis_pitch"]) @ yaw(values["pelvis_yaw"]))
    chest = bank(values["chest_bank"]) @ pitch(values["chest_pitch"]) @ yaw(values["chest_yaw"])
    world_rotation(rig, "Chest", chest)
    head = bank(values["head_bank"]) @ pitch(values["head_pitch"]) @ yaw(values["head_yaw"])
    world_rotation(rig, "Head", head)


def apply_pose(rig, boot_vertices, values, bend_history):
    root = rig.pose.bones["Root"]
    root.location = (0, 0, 0)
    root.rotation_quaternion = Quaternion()
    for name in SOCKETS:
        bone = rig.pose.bones[name]
        bone.location = (0, 0, 0)
        bone.rotation_quaternion = Quaternion()
    body_pose(rig, values)
    targets = [
        boot(boot_vertices, side, values[f"foot_{side}"][0], -values[f"foot_{side}"][1],
             max(0.0, values[f"foot_{side}"][2]), values[f"foot_{side}"][3])
        for side, _ in SIDES
    ]
    plant_feet(rig, targets, values["knee_pole"])
    errors = []
    for side, _ in SIDES:
        errors.append(arm(rig, side, values[f"hand_{side}"], bend_history))
    return max(errors)


def ready():
    return pose()


def carry_ready():
    return pose(pelvis=(.012, .006, -.150), chest_pitch=20, chest_yaw=-6, head_yaw=4,
                foot_L=(.200, -.080, 0, 0), foot_R=(-.200, .090, 0, 0),
                hand_L=(.100, -.260, 1.180), hand_R=(-.160, -.150, 1.110))


def ground_pose(breath=0.0):
    return pose(pelvis=(.004, -.450, -.846 + .006 * breath),
                pelvis_pitch=78, pelvis_bank=0, pelvis_yaw=2,
                chest_pitch=88 + 1.6 * breath, chest_bank=1.5, chest_yaw=-3,
                head_pitch=72, head_bank=12, head_yaw=38 + 3 * breath,
                foot_L=(.210, .360, .030, 178), foot_R=(-.210, .320, .030, 176),
                hand_L=(.420, -.600, .140 + .008 * breath),
                hand_R=(-.180, -.520, .170 + .008 * breath),
                knee_pole=(0, 0, 1))


def ol_pose(sway=0.0):
    return pose(pelvis=(.008 + .008 * sway, .020, -.225 + .006 * sway),
                pelvis_pitch=1, pelvis_yaw=.5 * sway,
                chest_pitch=21 + 1.5 * sway, chest_bank=1.0 * sway, chest_yaw=2 * sway,
                head_pitch=-4, head_yaw=-4 + 3 * sway,
                foot_L=(.260, -.180, 0, -2), foot_R=(-.260, .100, 0, 2),
                hand_L=(.220 + .008 * sway, -.330, 1.280 + .006 * sway),
                hand_R=(-.220 + .008 * sway, -.330, 1.280 + .006 * sway))


def dl_pose(sway=0.0):
    return pose(pelvis=(.004 + .006 * sway, .015, -.305 + .006 * sway),
                pelvis_pitch=4, pelvis_yaw=.5 * sway,
                chest_pitch=34 + 2 * sway, chest_bank=-1.0 * sway, chest_yaw=1.5 * sway,
                head_pitch=-10, head_yaw=2 + 2 * sway,
                foot_L=(.240, -.200, 0, -2), foot_R=(-.240, .120, 0, 2),
                hand_L=(.240, -.220, .820 + .008 * sway),
                hand_R=(-.240, -.180, .800 + .008 * sway))


def tackle_wrap():
    return [
        (0.0, pose(pelvis=(.010, -.010, -.140), chest_pitch=18, head_pitch=-4,
                   foot_L=(.200, -.100, 0, 0), foot_R=(-.200, .100, 0, 0),
                   hand_L=(.140, -.340, 1.300), hand_R=(-.140, -.340, 1.300))),
        (0.125, pose(pelvis=(.010, -.040, -.180), chest_pitch=25, head_pitch=-6,
                     foot_L=(.200, -.140, 0, 0), foot_R=(-.200, .140, 0, 0),
                     hand_L=(.100, -.460, 1.320), hand_R=(-.100, -.460, 1.320))),
        (0.3125, pose(pelvis=(.010, -.060, -.220), chest_pitch=30, head_pitch=-8,
                      foot_L=(.200, -.160, 0, 0), foot_R=(-.200, .160, 0, 0),
                      hand_L=(.070, -.470, 1.290), hand_R=(-.070, -.470, 1.290))),
        (0.60, pose(pelvis=(.030, -.050, -.240), chest_pitch=32, chest_yaw=4, head_pitch=-6,
                    foot_L=(.210, -.200, 0, 0), foot_R=(-.210, .180, 0, 0),
                    hand_L=(.050, -.440, 1.260), hand_R=(-.050, -.440, 1.260))),
        (0.8125, pose(pelvis=(.030, -.030, -.200), chest_pitch=28, chest_yaw=2, head_pitch=-3,
                      foot_L=(.210, -.160, 0, 0), foot_R=(-.210, .160, 0, 0),
                      hand_L=(.060, -.400, 1.250), hand_R=(-.060, -.400, 1.250))),
        (1.0, pose(pelvis=(.020, -.020, -.170), chest_pitch=24, head_pitch=-2,
                   foot_L=(.200, -.120, 0, 0), foot_R=(-.200, .120, 0, 0),
                   hand_L=(.100, -.360, 1.270), hand_R=(-.100, -.360, 1.270))),
    ]


def tackle_dive():
    return [
        (0.0, ready()),
        (0.15, pose(pelvis=(.010, .030, -.240), chest_pitch=20, head_pitch=-4,
                    foot_L=(.200, -.080, 0, 0), foot_R=(-.200, .080, 0, 0),
                    hand_L=(.220, .080, 1.150), hand_R=(-.220, .080, 1.150))),
        (0.27, pose(pelvis=(.005, -.100, -.120), pelvis_pitch=12, chest_pitch=30, head_pitch=-4,
                    foot_L=(.200, -.050, .100, 10), foot_R=(-.200, .050, .100, 10),
                    hand_L=(.160, -.480, 1.150), hand_R=(-.160, -.480, 1.150))),
        (0.40, pose(pelvis=(.000, -.300, -.300), pelvis_pitch=35, chest_pitch=55, head_pitch=20,
                    foot_L=(.190, .220, .300, 40), foot_R=(-.190, .260, .280, 38),
                    hand_L=(.200, -.720, .800), hand_R=(-.200, -.720, .800),
                    knee_pole=(0, -.2, .95))),
        (0.483, pose(pelvis=(.000, -.320, -.575), pelvis_pitch=65, chest_pitch=80, head_pitch=45,
                     foot_L=(.190, .100, .080, 120), foot_R=(-.190, .140, .060, 118),
                     hand_L=(.220, -.740, .325), hand_R=(-.220, -.740, .325),
                     knee_pole=(0, 0, 1))),
        (0.70, pose(pelvis=(.000, -.355, -.810), pelvis_pitch=78, chest_pitch=88, head_pitch=72,
                    head_bank=10, head_yaw=8,
                    foot_L=(.200, .300, .030, 178), foot_R=(-.200, .260, .030, 176),
                    hand_L=(.250, -.790, .160), hand_R=(-.250, -.790, .160),
                    knee_pole=(0, 0, 1))),
        (1.0, pose(pelvis=(.000, -.355, -.821), pelvis_pitch=78, chest_pitch=88, head_pitch=70,
                   head_bank=10, head_yaw=10,
                   foot_L=(.200, .310, .030, 178), foot_R=(-.200, .270, .030, 176),
                   hand_L=(.250, -.780, .145), hand_R=(-.250, -.780, .145),
                   knee_pole=(0, 0, 1))),
    ]


def wrap_drive_finish():
    # Split stance, shoulder into the waist, rear-leg push, knee to the turf.
    return [
        (0.0, pose(pelvis=(.025, -.06, -.22), chest_pitch=33, chest_bank=-8, chest_yaw=11,
                   foot_L=(.23, -.18, .01, 8), foot_R=(-.20, .20, 0, 0),
                   hand_L=(.19, -.42, 1.12), hand_R=(-.17, -.49, 1.10))),
        (.14, pose(pelvis=(.055, -.10, -.31), pelvis_yaw=10, chest_pitch=48, chest_bank=-14,
                   chest_yaw=15, head_pitch=10, head_bank=-12,
                   foot_L=(.24, -.33, 0, 0), foot_R=(-.18, .19, 0, 26),
                   hand_L=(.14, -.56, .95), hand_R=(-.11, -.57, .93))),
        (.33, pose(pelvis=(.08, -.21, -.35), pelvis_pitch=17, chest_pitch=56, chest_bank=-15,
                   chest_yaw=17, head_pitch=16, head_bank=-16,
                   foot_L=(.24, -.33, 0, 8), foot_R=(-.16, -.08, .08, 42),
                   hand_L=(.14, -.65, .82), hand_R=(-.13, -.66, .80))),
        (.54, pose(pelvis=(.095, -.27, -.58), pelvis_pitch=30, pelvis_bank=-12, chest_pitch=70,
                   chest_bank=-9, chest_yaw=15, head_pitch=40, head_bank=-13,
                   foot_L=(.27, -.36, 0, 14), foot_R=(-.18, .11, .04, 74),
                   hand_L=(.18, -.66, .51), hand_R=(-.17, -.65, .48))),
        (.78, pose(pelvis=(.10, -.30, -.72), pelvis_pitch=40, pelvis_bank=-18, chest_pitch=77,
                   chest_bank=-8, chest_yaw=21, head_pitch=49, head_bank=-15,
                   foot_L=(.31, -.31, 0, 23), foot_R=(-.15, .16, .025, 105),
                   hand_L=(.21, -.65, .34), hand_R=(-.24, -.61, .26), knee_pole=(0, -.55, .6))),
        (1.0, pose(pelvis=(.095, -.29, -.74), pelvis_pitch=43, pelvis_bank=-16, chest_pitch=75,
                   chest_bank=-7, chest_yaw=22, head_pitch=49, head_bank=-15,
                   foot_L=(.31, -.30, 0, 21), foot_R=(-.15, .16, .02, 101),
                   hand_L=(.22, -.62, .32), hand_R=(-.26, -.58, .25), knee_pole=(0, -.55, .6))),
    ]


def wrap_driven_down():
    # The right arm keeps the ball tucked. The left arm braces as the hips turn and land.
    return [
        (0.0, carry_ready()),
        (.14, pose(pelvis=(.03, -.045, -.20), pelvis_bank=10, chest_pitch=23, chest_bank=15,
                   chest_yaw=-15, head_bank=6, head_yaw=-12,
                   foot_L=(.28, -.19, .05, 3), foot_R=(-.20, .12, 0, 4),
                   hand_L=(.32, -.16, 1.10), hand_R=(-.17, -.25, 1.05))),
        (.34, pose(pelvis=(.105, -.075, -.35), pelvis_bank=28, pelvis_yaw=-10, chest_pitch=28,
                   chest_bank=35, chest_yaw=-16, head_bank=19, head_yaw=-12,
                   foot_L=(.32, -.26, 0, 5), foot_R=(-.14, .10, .10, 37),
                   hand_L=(.49, -.12, .83), hand_R=(-.10, -.24, .88))),
        (.53, pose(pelvis=(.20, -.073, -.59), pelvis_bank=53, pelvis_yaw=-19, chest_pitch=27,
                   chest_bank=61, chest_yaw=-11, head_bank=44, head_yaw=-10,
                   foot_L=(.32, -.27, .02, 28), foot_R=(-.02, .23, .09, 64),
                   hand_L=(.61, -.10, .35), hand_R=(.10, -.22, .65), knee_pole=(.45, -.6, .35))),
        (.76, pose(pelvis=(.275, -.064, -.699), pelvis_bank=79, pelvis_yaw=-23, chest_pitch=20,
                   chest_bank=86, chest_yaw=-9, head_bank=68, head_yaw=-8,
                   foot_L=(.16, -.15, .02, 54), foot_R=(-.24, .23, .07, 77),
                   hand_L=(.68, -.15, .12), hand_R=(.32, -.21, .50), knee_pole=(.15, -.30, .90))),
        (1.0, pose(pelvis=(.28, -.063, -.699), pelvis_bank=83, pelvis_yaw=-23, chest_pitch=18,
                   chest_bank=87, chest_yaw=-8, head_bank=75, head_yaw=-8,
                   foot_L=(.12, -.14, .01, 56), foot_R=(-.24, .20, .055, 79),
                   hand_L=(.67, -.14, .12), hand_R=(.33, -.21, .50), knee_pole=(.15, -.30, .90))),
    ]


def wrap_driven_down_right():
    keys = []
    for time, left in wrap_driven_down():
        right = left.copy()
        for body in ("pelvis", "chest", "head"):
            for angle in ("bank", "yaw"):
                key = f"{body}_{angle}"
                right[key] = -left[key]
        for key in ("pelvis", "knee_pole"):
            x, y, z = left[key]
            right[key] = (-x, y, z)
        for limb in ("foot", "hand"):
            for side, opposite in (("L", "R"), ("R", "L")):
                x, *rest = left[f"{limb}_{opposite}"]
                right[f"{limb}_{side}"] = (-x, *rest)
        keys.append((time, right))
    return keys


def stumble():
    return [
        (0.0, carry_ready()),
        (0.119, pose(pelvis=(-.030, .050, -.120), pelvis_bank=-6,
                     chest_pitch=6, chest_bank=-10, chest_yaw=6,
                     head_pitch=-8, head_yaw=-8,
                     foot_L=(.210, -.020, 0, 0), foot_R=(-.210, .160, 0, 0),
                     hand_L=(.420, -.100, 1.500), hand_R=(-.470, -.155, 1.380))),
        (0.405, pose(pelvis=(-.060, .100, -.180), pelvis_bank=-8, pelvis_yaw=4,
                     chest_pitch=10, chest_bank=-5, chest_yaw=10,
                     head_pitch=6, head_yaw=6,
                     foot_L=(.240, .060, 0, 0), foot_R=(-.220, .200, .100, 15),
                     hand_L=(.400, .020, 1.300), hand_R=(-.440, -.015, 1.210))),
        (0.70, pose(pelvis=(-.020, .040, -.200), pelvis_bank=-3,
                    chest_pitch=18, chest_bank=-2, chest_yaw=4,
                    head_pitch=2, head_yaw=2,
                    foot_L=(.230, .000, 0, 0), foot_R=(-.220, .180, 0, 0),
                    hand_L=(.320, -.120, 1.150), hand_R=(-.300, -.080, 1.100))),
        (0.833, pose(pelvis=(.020, .000, -.140), chest_pitch=20, head_pitch=0,
                     foot_L=(.210, -.100, 0, 0), foot_R=(-.210, .120, 0, 0),
                     hand_L=(.180, -.260, 1.240), hand_R=(-.180, -.180, 1.180))),
        (1.0, ready()),
    ]


def broken_tackle():
    return [
        (0.0, carry_ready()),
        (0.146, pose(pelvis=(.010, .000, -.170), pelvis_yaw=-4,
                     chest_pitch=20, chest_yaw=-10, head_yaw=6,
                     foot_L=(.210, -.130, 0, 0), foot_R=(-.210, .120, 0, 0),
                     hand_L=(.300, -.360, 1.300), hand_R=(-.180, -.100, 1.120))),
        (0.35, pose(pelvis=(.060, .030, -.160), pelvis_bank=8, pelvis_yaw=-8,
                    chest_pitch=24, chest_bank=-10, chest_yaw=-4,
                    head_pitch=-4, head_yaw=10,
                    foot_L=(.210, -.060, .080, 8), foot_R=(-.220, .160, 0, 0),
                    hand_L=(.050, -.360, 1.360), hand_R=(-.220, .000, 1.300))),
        (0.521, pose(pelvis=(-.040, -.040, -.190), pelvis_bank=-4, pelvis_yaw=8,
                     chest_pitch=18, chest_bank=6, chest_yaw=12,
                     head_pitch=2, head_yaw=-8,
                     foot_L=(.230, -.180, 0, 0), foot_R=(-.230, .180, .120, 16),
                     hand_L=(.380, -.100, 1.400), hand_R=(-.200, -.160, 1.120))),
        (0.70, pose(pelvis=(.020, -.020, -.160), chest_pitch=20, chest_yaw=4,
                    head_yaw=-4, foot_L=(.230, -.020, .080, 8), foot_R=(-.210, .200, 0, 0),
                    hand_L=(.200, -.350, 1.150), hand_R=(-.200, -.100, 1.150))),
        (0.854, pose(pelvis=(.020, .000, -.160), chest_pitch=18, chest_yaw=-4,
                     head_yaw=4, foot_L=(.220, -.220, 0, 0), foot_R=(-.220, .160, .100, 10),
                     hand_L=(.200, -.100, 1.150), hand_R=(-.200, -.300, 1.150))),
        (1.0, carry_ready()),
    ]


def fall_forward():
    return [
        (0.0, pose(pelvis=(.010, .000, -.130), chest_pitch=14, head_pitch=-2,
                   foot_L=(.200, -.100, 0, 0), foot_R=(-.200, .100, 0, 0),
                   hand_L=(.120, -.300, 1.300), hand_R=(-.120, -.300, 1.300))),
        (0.111, pose(pelvis=(.000, .020, -.100), pelvis_pitch=-5,
                     chest_pitch=-12, head_pitch=-12, head_yaw=-6,
                     foot_L=(.200, -.040, 0, 0), foot_R=(-.200, .120, .080, 10),
                     hand_L=(.250, -.450, 1.450), hand_R=(-.250, -.450, 1.450))),
        (0.30, pose(pelvis=(.000, -.100, -.220), pelvis_pitch=25,
                    chest_pitch=40, head_pitch=10, head_yaw=4,
                    foot_L=(.210, .020, .060, 20), foot_R=(-.210, .140, .100, 18),
                    hand_L=(.220, -.650, 1.050), hand_R=(-.220, -.650, 1.050))),
        (0.511, pose(pelvis=(.000, -.280, -.450), pelvis_pitch=55,
                     chest_pitch=70, head_pitch=35, head_yaw=8,
                     foot_L=(.210, .120, .150, 30), foot_R=(-.210, .180, .120, 28),
                     hand_L=(.260, -.880, .550), hand_R=(-.260, -.880, .550),
                     knee_pole=(0, .3, .9))),
        (0.733, pose(pelvis=(.000, -.420, -.660), pelvis_pitch=72,
                     chest_pitch=85, head_pitch=55, head_yaw=12,
                     foot_L=(.210, .160, .030, 120), foot_R=(-.210, .200, .020, 118),
                     hand_L=(.300, -1.020, .220), hand_R=(-.300, -1.020, .220),
                     knee_pole=(0, 0, 1))),
        (0.867, pose(pelvis=(.004, -.450, -.820), pelvis_pitch=78,
                     chest_pitch=88, head_pitch=72, head_bank=10, head_yaw=20,
                     foot_L=(.210, .330, .030, 178), foot_R=(-.210, .290, .030, 176),
                     hand_L=(.400, -.660, .150), hand_R=(-.200, -.560, .170),
                     knee_pole=(0, 0, 1))),
        (1.0, ground_pose(0)),
    ]


def grounded():
    def key(breath, yaw_offset):
        return ground_pose(breath).copy() | {"head_yaw": 38 + yaw_offset}
    return [
        (0.0, key(0.0, 0.0)),
        (0.319, key(1.0, 3.0)),
        (0.653, key(-.5, -2.0)),
        (1.0, key(0.0, 0.0)),
    ]


def get_up():
    return [
        (0.0, ground_pose(0)),
        (0.141, pose(pelvis=(.000, -.430, -.640), pelvis_pitch=68,
                     chest_pitch=72, head_pitch=50, head_yaw=8,
                     foot_L=(.210, .180, 0, 130), foot_R=(-.210, .200, 0, 128),
                     hand_L=(.280, -.800, .120), hand_R=(-.280, -.800, .120),
                     knee_pole=(0, 0, 1))),
        (0.449, pose(pelvis=(.000, -.320, -.520), pelvis_pitch=50,
                     chest_pitch=48, head_pitch=20, head_yaw=4,
                     foot_L=(.210, .180, 0, 110), foot_R=(-.210, .200, 0, 108),
                     hand_L=(.280, -.620, .300), hand_R=(-.200, -.500, .420),
                     knee_pole=(0, -.4, .9))),
        (0.60, pose(pelvis=(.000, -.220, -.420), pelvis_pitch=30,
                    chest_pitch=30, head_pitch=10,
                    foot_L=(.220, .140, 0, 20), foot_R=(-.220, -.180, 0, 0),
                    hand_L=(.120, -.300, .620), hand_R=(-.180, -.420, .500),
                    knee_pole=(0, -.85, .5))),
        (0.756, pose(pelvis=(.000, -.080, -.260), pelvis_pitch=10,
                     chest_pitch=20, head_pitch=2,
                     foot_L=(.210, .080, 0, 0), foot_R=(-.210, -.120, 0, 0),
                     hand_L=(.140, -.260, 1.180), hand_R=(-.140, -.240, 1.180),
                     knee_pole=(0, -1, 0))),
        (0.90, pose(pelvis=(.010, -.020, -.160), chest_pitch=16,
                    foot_L=(.200, -.020, 0, 0), foot_R=(-.200, .020, 0, 0),
                    hand_L=(.080, -.240, 1.220), hand_R=(-.080, -.200, 1.220))),
        (1.0, ready()),
    ]


def ol_stance():
    return [
        (0.0, ol_pose(0)),
        (0.25, ol_pose(1)),
        (0.5, ol_pose(0)),
        (0.75, ol_pose(-1)),
        (1.0, ol_pose(0)),
    ]


def dl_stance():
    return [
        (0.0, dl_pose(0)),
        (0.25, dl_pose(1)),
        (0.5, dl_pose(0)),
        (0.75, dl_pose(-1)),
        (1.0, dl_pose(0)),
    ]


def block_engage():
    return [
        (0.0, ol_pose(0)),
        (0.194, pose(pelvis=(.010, .030, -.240), chest_pitch=24, head_pitch=-4,
                     foot_L=(.260, -.180, 0, 0), foot_R=(-.260, .100, 0, 0),
                     hand_L=(.180, -.220, 1.220), hand_R=(-.180, -.220, 1.220))),
        (0.417, pose(pelvis=(.010, -.030, -.260), chest_pitch=26, head_pitch=-5,
                     foot_L=(.260, -.200, 0, 0), foot_R=(-.260, .120, 0, 0),
                     hand_L=(.180, -.460, 1.270), hand_R=(-.180, -.460, 1.270))),
        (0.60, pose(pelvis=(.010, -.040, -.270), chest_pitch=24, head_pitch=-5,
                    foot_L=(.260, -.210, 0, 0), foot_R=(-.260, .130, 0, 0),
                    hand_L=(.200, -.440, 1.280), hand_R=(-.200, -.440, 1.280))),
        (0.806, pose(pelvis=(.010, -.040, -.270), chest_pitch=23, head_pitch=-4,
                     foot_L=(.260, -.210, 0, 0), foot_R=(-.260, .130, 0, 0),
                     hand_L=(.200, -.430, 1.270), hand_R=(-.200, -.430, 1.270))),
        (1.0, pose(pelvis=(.010, -.030, -.255), chest_pitch=22, head_pitch=-3,
                   foot_L=(.260, -.200, 0, 0), foot_R=(-.260, .120, 0, 0),
                   hand_L=(.200, -.400, 1.250), hand_R=(-.200, -.400, 1.250))),
    ]


def block_drive():
    start = pose(pelvis=(.010, -.040, -.270), chest_pitch=24, head_pitch=-5,
                 foot_L=(.260, -.210, 0, 0), foot_R=(-.260, .130, 0, 0),
                 hand_L=(.200, -.430, 1.270), hand_R=(-.200, -.430, 1.270))
    return [
        (0.0, start),
        (0.146, pose(pelvis=(.010, .040, -.280), chest_pitch=28, head_pitch=-6,
                     foot_L=(.260, -.220, 0, 0), foot_R=(-.260, .140, 0, 0),
                     hand_L=(.200, -.380, 1.260), hand_R=(-.200, -.380, 1.260))),
        (0.396, pose(pelvis=(.010, -.040, -.250), chest_pitch=22, head_pitch=-4,
                     foot_L=(.260, -.220, 0, 0), foot_R=(-.250, .080, .100, 8),
                     hand_L=(.200, -.440, 1.270), hand_R=(-.200, -.440, 1.270))),
        (0.55, pose(pelvis=(.010, -.060, -.265), chest_pitch=23, head_pitch=-4,
                    foot_L=(.260, -.220, .080, 6), foot_R=(-.250, -.180, 0, 0),
                    hand_L=(.200, -.420, 1.270), hand_R=(-.200, -.420, 1.270))),
        (0.70, pose(pelvis=(.010, -.050, -.255), chest_pitch=22, head_pitch=-4,
                    foot_L=(.260, -.220, 0, 0), foot_R=(-.250, -.120, .080, 6),
                    hand_L=(.200, -.430, 1.270), hand_R=(-.200, -.430, 1.270))),
        (0.812, pose(pelvis=(.010, -.050, -.255), chest_pitch=22, head_pitch=-4,
                     foot_L=(.260, -.200, 0, 0), foot_R=(-.250, -.160, 0, 0),
                     hand_L=(.200, -.430, 1.265), hand_R=(-.200, -.430, 1.265))),
        (1.0, start),
    ]


def bull_rush():
    return [
        (0.0, dl_pose(0)),
        (0.146, pose(pelvis=(.004, .020, -.360), pelvis_pitch=8,
                     chest_pitch=42, head_pitch=-14,
                     foot_L=(.240, -.220, 0, 0), foot_R=(-.240, .140, 0, 0),
                     hand_L=(.220, -.050, .750), hand_R=(-.220, -.050, .750))),
        (0.30, pose(pelvis=(.000, -.040, -.280), pelvis_pitch=4,
                    chest_pitch=32, head_pitch=-10,
                    foot_L=(.240, -.180, .080, 8), foot_R=(-.240, .120, 0, 0),
                    hand_L=(.200, -.340, 1.180), hand_R=(-.200, -.340, 1.180))),
        (0.396, pose(pelvis=(.000, -.060, -.300), pelvis_pitch=2,
                     chest_pitch=34, head_pitch=-10,
                     foot_L=(.240, -.200, 0, 0), foot_R=(-.240, .100, 0, 0),
                     hand_L=(.220, -.420, 1.300), hand_R=(-.220, -.420, 1.300))),
        (0.55, pose(pelvis=(.000, -.050, -.310), pelvis_pitch=2,
                    chest_pitch=34, head_pitch=-9,
                    foot_L=(.240, -.200, 0, 0), foot_R=(-.240, .100, 0, 0),
                    hand_L=(.220, -.420, 1.320), hand_R=(-.220, -.420, 1.320))),
        (0.812, pose(pelvis=(.000, -.040, -.290), pelvis_pitch=3,
                     chest_pitch=32, head_pitch=-8,
                     foot_L=(.240, -.200, 0, 0), foot_R=(-.240, .080, .080, 6),
                     hand_L=(.210, -.400, 1.300), hand_R=(-.210, -.400, 1.300))),
        (1.0, pose(pelvis=(.000, -.040, -.295), pelvis_pitch=3,
                   chest_pitch=33, head_pitch=-8,
                   foot_L=(.240, -.200, 0, 0), foot_R=(-.240, .100, 0, 0),
                   hand_L=(.210, -.410, 1.300), hand_R=(-.210, -.410, 1.300))),
    ]


def bull_rush_drive():
    def drive(shift, lean, left, right):
        return pose(pelvis=(shift, -.047, -.300), pelvis_pitch=3, chest_pitch=lean,
                    chest_bank=shift * 100, head_pitch=-9, foot_L=left, foot_R=right,
                    hand_L=(.218, -.414, 1.305), hand_R=(-.218, -.414, 1.305))

    left = (.240, -.200, 0, 0)
    right = (-.240, .100, 0, 0)
    start = drive(0, 33, left, right)
    return [
        (0.0, start),
        (.25, drive(-.040, 35, (.240, -.118, .080, 8), right)),
        (.50, drive(.010, 33, left, right)),
        (.75, drive(.040, 35, left, (-.240, .165, .075, 8))),
        (1.0, start),
    ]


def block_shed():
    return [
        (0.0, pose(pelvis=(.010, -.020, -.240), chest_pitch=25, head_pitch=-5,
                   foot_L=(.260, -.200, 0, 0), foot_R=(-.260, .120, 0, 0),
                   hand_L=(.180, -.420, 1.280), hand_R=(-.180, -.420, 1.280))),
        (0.119, pose(pelvis=(.020, .000, -.260), pelvis_yaw=-4,
                     chest_pitch=28, chest_yaw=-6, head_pitch=-4,
                     foot_L=(.260, -.200, 0, 0), foot_R=(-.260, .120, 0, 0),
                     hand_L=(.100, -.360, 1.320), hand_R=(-.220, -.300, 1.200))),
        (0.405, pose(pelvis=(.050, -.030, -.240), pelvis_yaw=-8, pelvis_bank=4,
                     chest_pitch=20, chest_bank=12, chest_yaw=-18,
                     head_pitch=-2, head_yaw=8,
                     foot_L=(.260, -.200, 0, 0), foot_R=(-.250, .100, .080, 8),
                     hand_L=(.420, -.200, 1.580), hand_R=(-.280, -.180, 1.050))),
        (0.60, pose(pelvis=(.040, .000, -.220), pelvis_yaw=-18, pelvis_bank=2,
                    chest_pitch=18, chest_bank=8, chest_yaw=-26,
                    head_pitch=0, head_yaw=14,
                    foot_L=(.260, -.180, 0, 0), foot_R=(-.240, .160, 0, 0),
                    hand_L=(.380, .050, 1.450), hand_R=(-.300, -.050, 1.100))),
        (0.690, pose(pelvis=(.030, -.020, -.200), pelvis_yaw=-22,
                     chest_pitch=18, chest_yaw=-30, head_yaw=16,
                     foot_L=(.250, -.160, 0, 0), foot_R=(-.230, .180, .060, 8),
                     hand_L=(.340, .100, 1.300), hand_R=(-.260, -.100, 1.100))),
        (1.0, pose(pelvis=(.020, .000, -.180), pelvis_yaw=-4,
                   chest_pitch=18, chest_yaw=-6, head_yaw=4,
                   foot_L=(.220, -.140, 0, 0), foot_R=(-.220, .120, 0, 0),
                   hand_L=(.180, -.240, 1.200), hand_R=(-.180, -.220, 1.180))),
    ]


def catch_elevated():
    return [
        (0.0, pose(pelvis=(.010, .000, -.120), chest_pitch=8, head_pitch=-4,
                   foot_L=(.200, -.080, 0, 0), foot_R=(-.200, .080, 0, 0),
                   hand_L=(.180, -.300, 1.500), hand_R=(-.180, -.300, 1.500))),
        (0.130, pose(pelvis=(.010, .020, -.180), chest_pitch=14, head_pitch=2,
                     foot_L=(.210, -.080, 0, 0), foot_R=(-.210, .080, 0, 0),
                     hand_L=(.220, -.180, 1.150), hand_R=(-.220, -.180, 1.150))),
        (0.23, pose(pelvis=(.006, -.020, -.020), chest_pitch=4, head_pitch=-10,
                    foot_L=(.200, .020, .100, -10), foot_R=(-.200, .020, .100, -10),
                    hand_L=(.160, -.340, 1.720), hand_R=(-.160, -.340, 1.720))),
        (0.352, pose(pelvis=(.004, .000, .100), pelvis_pitch=-4,
                     chest_pitch=-4, head_pitch=-15,
                     foot_L=(.180, .080, .320, -20), foot_R=(-.180, .080, .320, -20),
                     hand_L=(.140, -.220, 2.000), hand_R=(-.140, -.220, 2.000))),
        (0.537, pose(pelvis=(.004, .000, .160), pelvis_pitch=-6,
                     chest_pitch=-8, head_pitch=-18,
                     foot_L=(.170, .100, .400, -15), foot_R=(-.170, .100, .400, -15),
                     hand_L=(.100, -.200, 2.080), hand_R=(-.100, -.200, 2.080))),
        (0.65, pose(pelvis=(.004, .000, .120), pelvis_pitch=-3,
                    chest_pitch=-2, head_pitch=-10,
                    foot_L=(.180, .080, .300, -10), foot_R=(-.180, .080, .300, -10),
                    hand_L=(.090, -.180, 2.050), hand_R=(-.090, -.180, 2.050))),
        (0.833, pose(pelvis=(.006, .010, -.220), chest_pitch=16, head_pitch=0,
                     foot_L=(.210, -.060, 0, 0), foot_R=(-.210, .060, 0, 0),
                     hand_L=(.100, -.220, 1.350), hand_R=(-.100, -.220, 1.350))),
        (1.0, ready()),
    ]


def pass_breakup():
    return [
        (0.0, pose(pelvis=(.010, .000, -.120), chest_pitch=10, head_pitch=-6,
                   foot_L=(.200, -.060, 0, 0), foot_R=(-.200, .080, 0, 0),
                   hand_L=(.200, -.240, 1.450), hand_R=(-.200, -.240, 1.450))),
        (0.146, pose(pelvis=(.010, .060, -.140), chest_pitch=8, head_pitch=-8,
                     foot_L=(.200, -.040, 0, 0), foot_R=(-.200, .120, .080, 8),
                     hand_L=(.180, -.200, 1.500), hand_R=(-.180, -.200, 1.500))),
        (0.354, pose(pelvis=(.010, .000, -.100), chest_pitch=14, head_pitch=-10,
                     foot_L=(.210, -.080, 0, 0), foot_R=(-.210, .100, 0, 0),
                     hand_L=(.200, -.180, 1.400), hand_R=(-.240, -.460, 1.700))),
        (0.45, pose(pelvis=(.006, -.020, .020), chest_pitch=8, chest_yaw=4,
                    head_pitch=-12, head_yaw=4,
                    foot_L=(.190, .020, .180, -8), foot_R=(-.190, .040, .180, -8),
                    hand_L=(.180, -.160, 1.500), hand_R=(-.200, -.440, 1.800))),
        (0.563, pose(pelvis=(.004, -.020, .050), chest_pitch=6, chest_yaw=10,
                     head_pitch=-14, head_yaw=8,
                     foot_L=(.190, .040, .220, -6), foot_R=(-.190, .060, .200, -6),
                     hand_L=(.160, -.120, 1.420), hand_R=(-.120, -.420, 1.820))),
        (0.70, pose(pelvis=(.006, .020, -.200), chest_pitch=14, head_pitch=0,
                    foot_L=(.210, -.060, 0, 0), foot_R=(-.210, .080, 0, 0),
                    hand_L=(.320, -.100, 1.250), hand_R=(-.300, -.300, 1.400))),
        (0.812, pose(pelvis=(.008, .030, -.160), chest_pitch=16, head_pitch=0,
                     foot_L=(.210, -.060, 0, 0), foot_R=(-.210, .080, 0, 0),
                     hand_L=(.220, -.200, 1.250), hand_R=(-.220, -.220, 1.250))),
        (1.0, ready()),
    ]


def carry_protect():
    start = carry_ready()
    return [
        (0.0, start),
        (0.25, pose(pelvis=(.015, .010, -.135), chest_pitch=21, chest_yaw=-5, head_yaw=3,
                    foot_L=(.200, -.040, .080, 8), foot_R=(-.200, .120, 0, 0),
                    hand_L=(.090, -.250, 1.190), hand_R=(-.160, -.140, 1.120))),
        (0.5, pose(pelvis=(.010, .020, -.170), chest_pitch=24, chest_yaw=-7, head_yaw=5,
                   foot_L=(.200, -.100, 0, 0), foot_R=(-.200, .110, 0, 0),
                   hand_L=(.080, -.240, 1.200), hand_R=(-.170, -.120, 1.130))),
        (0.75, pose(pelvis=(.005, .010, -.135), chest_pitch=21, chest_yaw=-5, head_yaw=3,
                    foot_L=(.200, -.080, 0, 0), foot_R=(-.200, .040, .080, 8),
                    hand_L=(.090, -.250, 1.190), hand_R=(-.160, -.140, 1.120))),
        (1.0, start),
    ]


KEYS = {
    "TackleWrap": tackle_wrap,
    "TackleDive": tackle_dive,
    "WrapDriveFinish": wrap_drive_finish,
    "WrapDrivenDown": wrap_driven_down,
    "WrapDrivenDownRight": wrap_driven_down_right,
    "Stumble": stumble,
    "BrokenTackle": broken_tackle,
    "FallForward": fall_forward,
    "Grounded": grounded,
    "GetUp": get_up,
    "OLStance": ol_stance,
    "DLStance": dl_stance,
    "BlockEngage": block_engage,
    "BlockDrive": block_drive,
    "BullRush": bull_rush,
    "BullRushDrive": bull_rush_drive,
    "BlockShed": block_shed,
    "CatchElevated": catch_elevated,
    "PassBreakup": pass_breakup,
    "CarryProtect": carry_protect,
}


def bake_action(rig, boot_vertices, name):
    spec = CLIPS[name]
    frame_count, cyclic = spec["frames"], spec["loop"]
    keys = KEYS[name]()
    action = bpy.data.actions.new(name)
    action.use_fake_user = True
    action.use_cyclic = cyclic
    rig.animation_data.action = action
    previous = {}
    maximum_error = 0.0
    for marker, frame in spec["phases"].items():
        action.pose_markers.new(marker).frame = frame
    bend_history = {}
    if cyclic:
        # Seed the bend from a preceding loop so the first frame has the same history as the last.
        for step in range(frame_count):
            apply_pose(rig, boot_vertices, sample(keys, step / frame_count, cyclic), bend_history)
    for step in range(frame_count + 1):
        frame = step + 1
        t = step / frame_count
        values = sample(keys, t, cyclic)
        maximum_error = max(maximum_error, apply_pose(rig, boot_vertices, values, bend_history))
        for bone in rig.pose.bones:
            bone.rotation_mode = "QUATERNION"
            rotation = bone.rotation_quaternion.copy()
            if bone.name in previous:
                rotation.make_compatible(previous[bone.name])
            bone.rotation_quaternion = rotation
            previous[bone.name] = rotation
            bone.keyframe_insert(data_path="rotation_quaternion", frame=frame, group=bone.name)
            if bone.name in ("Root", "Pelvis") or bone.name in SOCKETS:
                bone.keyframe_insert(data_path="location", frame=frame, group=bone.name)
    for layer in action.layers:
        for strip in layer.strips:
            for bag in strip.channelbags:
                for curve in bag.fcurves:
                    for key in curve.keyframe_points:
                        key.interpolation = "LINEAR"
    return maximum_error


def animate(rig, boot_vertices):
    rig.animation_data_create()
    errors = {}
    for name in CLIPS:
        errors[name] = bake_action(rig, boot_vertices, name)
    rig.animation_data.action = bpy.data.actions["TackleWrap"]
    bpy.context.scene.frame_set(1)
    return errors
