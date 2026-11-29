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
    # Keep elbows tucked naturally down and inside during punches, blocks, wraps, and catches.
    tucked = Vector((sign * .52, .45, -.82))
    backswing = Vector((sign * .82, .62, -.18))
    overhead = Vector((sign * .60, .28, -.12))
    pole = tucked.lerp(backswing, smooth_band(reach, -.04, .20))
    punch = smooth_band(-reach, .04, .26) * (1 - smooth_band(abs(rise), .16, .42))
    pole = pole.lerp(Vector((sign * .48, .55, -.78)), punch)
    # Only flip elbows upward when the torso is prone/low on the ground (target near turf AND shoulder low).
    prone = (1 - smooth_band(shoulder.z, .55, .92)) * (1 - smooth_band(target.z, .32, .62))
    pole = pole.lerp(Vector((sign * .30, .25, .92)), prone)
    return pole.lerp(overhead, smooth_band(rise, .05, .36))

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
        errors.append(arm(rig, side, floor_clear(values[f"hand_{side}"]), bend_history))
    return max(errors)


def floor_clear(target):
    """Lift near-ground wrist targets so the gloved fingers beyond the wrist stay above the turf."""
    x, y, z = target
    if z < HAND_FLOOR_BAND:
        z += HAND_FLOOR_LIFT * (1 - max(0.0, z) / HAND_FLOOR_BAND)
    return (x, y, z)


HAND_FLOOR_BAND = .30
HAND_FLOOR_LIFT = .105


def ready():
    return pose()


def carry_ready():
    return pose(pelvis=(.012, .006, -.150), chest_pitch=20, chest_yaw=-6, head_yaw=4,
                foot_L=(.200, -.080, 0, 0), foot_R=(-.200, .090, 0, 0),
                hand_L=(.100, -.260, 1.180), hand_R=(-.160, -.150, 1.110))


def ground_pose(breath=0.0):
    return pose(pelvis=(.004, -.450, -.828 + .006 * breath),
                pelvis_pitch=78, pelvis_bank=0, pelvis_yaw=2,
                chest_pitch=88 + 1.6 * breath, chest_bank=1.5, chest_yaw=-3,
                head_pitch=72, head_bank=12, head_yaw=38 + 3 * breath,
                foot_L=(.210, .360, .030, 178), foot_R=(-.210, .320, .030, 176),
                hand_L=(.420, -.600, .140 + .008 * breath),
                hand_R=(-.180, -.520, .170 + .008 * breath),
                knee_pole=(0, 0, 1))


def ol_pose(sway=0.0):
    # Wide, deep athletic 2-point offensive line stance: hips sunk, flat back, level eyes across LOS, hands loaded.
    return pose(pelvis=(.008 + .010 * sway, .035, -.335 + .008 * sway),
                pelvis_pitch=16, pelvis_yaw=1.2 * sway,
                chest_pitch=37 + 1.8 * sway, chest_bank=1.4 * sway, chest_yaw=2.5 * sway,
                head_pitch=2, head_yaw=-2 + 3 * sway,
                foot_L=(.310, -.200, 0, -3), foot_R=(-.310, .200, 0, 9),
                hand_L=(.245 + .008 * sway, -.325, .945 + .008 * sway),
                hand_R=(-.235 + .008 * sway, -.345, .925 + .008 * sway))


def dl_pose(sway=0.0):
    # Authentic explosive 3-point defensive line stance: right hand down near turf, hips coiled, eyes glaring level across LOS.
    return pose(pelvis=(.015 + .008 * sway, .045, -.465 + .007 * sway),
                pelvis_pitch=34, pelvis_bank=-3 + 1.0 * sway, pelvis_yaw=-5 + .8 * sway,
                chest_pitch=60 + 1.6 * sway, chest_bank=-3 + 1.2 * sway, chest_yaw=-6 + 1.5 * sway,
                head_pitch=6, head_yaw=2 + 2 * sway,
                foot_L=(.280, -.260, 0, -4), foot_R=(-.280, .290, 0, 18),
                hand_L=(.275 + .008 * sway, -.260, .640 + .008 * sway),
                hand_R=(-.205, -.445, .240))


def tackle_wrap():
    # Explosive low pad-level lunge with tucked elbows wrapping tightly around the waist.
    return [
        (0.0, pose(pelvis=(.010, -.015, -.190), pelvis_pitch=8, chest_pitch=24, head_pitch=2,
                   foot_L=(.230, -.160, 0, -4), foot_R=(-.230, .180, 0, 10),
                   hand_L=(.240, -.360, 1.110), hand_R=(-.240, -.360, 1.110))),
        (0.125, pose(pelvis=(.010, -.055, -.255), pelvis_pitch=16, chest_pitch=36, head_pitch=3,
                     foot_L=(.240, -.220, 0, -4), foot_R=(-.235, .240, .030, 18),
                     hand_L=(.220, -.520, 1.040), hand_R=(-.220, -.520, 1.040))),
        (0.3125, pose(pelvis=(.015, -.085, -.285), pelvis_pitch=20, chest_pitch=42, chest_yaw=6, head_pitch=4,
                      foot_L=(.240, -.250, 0, 0), foot_R=(-.235, .260, .050, 24),
                      hand_L=(.095, -.510, 1.020), hand_R=(-.095, -.510, 1.020))),
        (0.60, pose(pelvis=(.028, -.070, -.295), pelvis_pitch=18, chest_pitch=40, chest_yaw=8, head_pitch=4,
                    foot_L=(.250, -.260, 0, 0), foot_R=(-.240, .220, .040, 18),
                    hand_L=(.065, -.460, 1.000), hand_R=(-.065, -.460, 1.000))),
        (0.8125, pose(pelvis=(.024, -.045, -.245), pelvis_pitch=12, chest_pitch=32, chest_yaw=4, head_pitch=3,
                      foot_L=(.230, -.190, 0, 0), foot_R=(-.230, .180, 0, 8),
                      hand_L=(.085, -.410, 1.060), hand_R=(-.085, -.410, 1.060))),
        (1.0, pose(pelvis=(.016, -.025, -.195), pelvis_pitch=6, chest_pitch=24, head_pitch=2,
                   foot_L=(.215, -.140, 0, 0), foot_R=(-.215, .140, 0, 4),
                   hand_L=(.120, -.360, 1.120), hand_R=(-.120, -.360, 1.120))),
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
    # Authentic off-balance football save: torso jolts low, off-hand reaches toward turf to catch balance,
    # legs chop underneath to recover stride.
    return [
        (0.0, carry_ready()),
        (0.119, pose(pelvis=(-.050, .065, -.165), pelvis_bank=-12, pelvis_pitch=8,
                     chest_pitch=22, chest_bank=-16, chest_yaw=12,
                     head_pitch=4, head_yaw=-6,
                     foot_L=(.230, -.060, 0, 0), foot_R=(-.240, .200, .050, 14),
                     hand_L=(.360, -.280, 1.120), hand_R=(-.215, -.155, 1.110))),
        (0.405, pose(pelvis=(-.065, .035, -.345), pelvis_bank=-10, pelvis_pitch=24, pelvis_yaw=10,
                     chest_pitch=48, chest_bank=-14, chest_yaw=16,
                     head_pitch=16, head_yaw=-4,
                     foot_L=(.250, -.240, 0, -4), foot_R=(-.240, .260, .140, 24),
                     hand_L=(.300, -.440, .610), hand_R=(-.215, -.185, .960))),
        (0.70, pose(pelvis=(-.025, .015, -.255), pelvis_bank=-4, pelvis_pitch=14,
                    chest_pitch=32, chest_bank=-5, chest_yaw=6,
                    head_pitch=8, head_yaw=-2,
                    foot_L=(.235, .020, .110, 12), foot_R=(-.230, -.180, 0, -4),
                    hand_L=(.280, -.320, .880), hand_R=(-.215, -.150, 1.060))),
        (0.833, pose(pelvis=(.015, -.005, -.165), pelvis_pitch=4, chest_pitch=22, head_pitch=3,
                     foot_L=(.215, -.140, 0, -4), foot_R=(-.215, .140, .040, 8),
                     hand_L=(.200, -.280, 1.180), hand_R=(-.190, -.140, 1.140))),
        (1.0, ready()),
    ]


def broken_tackle():
    # Violent pad-level drop, right-arm high-and-tight ball clamp, explosive left stiff-arm/shrug
    # clearly forward-and-out through contact, and high-knee power burst.
    return [
        (0.0, carry_ready()),
        (0.146, pose(pelvis=(.020, .015, -.245), pelvis_pitch=14, pelvis_yaw=-12, pelvis_bank=6,
                     chest_pitch=32, chest_yaw=-20, chest_bank=-8, head_pitch=2, head_yaw=2,
                     foot_L=(.250, -.180, 0, -4), foot_R=(-.250, .190, 0, 10),
                     hand_L=(.280, -.410, 1.060), hand_R=(-.200, -.175, 1.030))),
        (0.35, pose(pelvis=(.055, -.005, -.215), pelvis_pitch=12, pelvis_bank=10, pelvis_yaw=-16,
                    chest_pitch=28, chest_bank=-12, chest_yaw=-26,
                    head_pitch=1, head_yaw=4,
                    foot_L=(.240, -.120, .120, 10), foot_R=(-.260, .200, 0, 8),
                    hand_L=(.380, -.540, 1.180), hand_R=(-.205, -.165, 1.080))),
        (0.521, pose(pelvis=(-.030, -.045, -.185), pelvis_pitch=8, pelvis_bank=-8, pelvis_yaw=14,
                     chest_pitch=24, chest_bank=8, chest_yaw=22,
                     head_pitch=1, head_yaw=-2,
                     foot_L=(.240, -.260, 0, -8), foot_R=(-.240, .220, .220, 22),
                     hand_L=(.360, -.500, 1.210), hand_R=(-.210, -.165, 1.110))),
        (0.70, pose(pelvis=(.015, -.025, -.150), pelvis_pitch=4, chest_pitch=22, chest_yaw=6,
                    head_pitch=1, head_yaw=0,
                    foot_L=(.220, .060, .140, 14), foot_R=(-.215, -.240, 0, -10),
                    hand_L=(.240, -.300, 1.240), hand_R=(-.210, -.130, 1.130))),
        (0.854, pose(pelvis=(.018, -.010, -.150), chest_pitch=20, chest_yaw=-6,
                     head_pitch=1, head_yaw=0,
                     foot_L=(.210, -.240, 0, -8), foot_R=(-.210, .190, .140, 14),
                     hand_L=(.220, .060, 1.170), hand_R=(-.205, -.130, 1.130))),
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
    # Explosive inside-hand chest punch from coiled OL stance with elbows tucked tight and hands level at chest height.
    return [
        (0.0, ol_pose(0)),
        (0.194, pose(pelvis=(.010, .040, -.320), pelvis_pitch=14, chest_pitch=34, head_pitch=2,
                     foot_L=(.310, -.210, 0, -2), foot_R=(-.310, .200, 0, 8),
                     hand_L=(.210, -.260, 1.000), hand_R=(-.210, -.260, 1.000))),
        (0.417, pose(pelvis=(.010, -.045, -.280), pelvis_pitch=10, chest_pitch=29, head_pitch=1,
                     foot_L=(.310, -.240, 0, 0), foot_R=(-.300, .180, 0, 8),
                     hand_L=(.175, -.545, 1.075), hand_R=(-.175, -.545, 1.075))),
        (0.60, pose(pelvis=(.010, -.055, -.300), pelvis_pitch=12, chest_pitch=31, head_pitch=2,
                    foot_L=(.310, -.250, 0, 0), foot_R=(-.300, .190, 0, 8),
                    hand_L=(.185, -.520, 1.055), hand_R=(-.185, -.520, 1.055))),
        (0.806, pose(pelvis=(.010, -.050, -.305), pelvis_pitch=12, chest_pitch=30, head_pitch=2,
                     foot_L=(.310, -.245, 0, 0), foot_R=(-.300, .190, 0, 8),
                     hand_L=(.190, -.510, 1.050), hand_R=(-.190, -.510, 1.050))),
        (1.0, pose(pelvis=(.010, -.045, -.300), pelvis_pitch=12, chest_pitch=30, head_pitch=2,
                   foot_L=(.305, -.240, 0, 0), foot_R=(-.300, .185, 0, 8),
                   hand_L=(.190, -.505, 1.050), hand_R=(-.190, -.505, 1.050))),
    ]


def block_drive():
    # Active low-pad trench leverage battle with alternating choppy anchor steps and chest-level hand punches.
    start = pose(pelvis=(.010, -.045, -.305), pelvis_pitch=12, pelvis_bank=2, chest_pitch=30, chest_yaw=4,
                 head_pitch=2, head_yaw=-2,
                 foot_L=(.310, -.240, 0, 0), foot_R=(-.300, .190, 0, 8),
                 hand_L=(.185, -.515, 1.050), hand_R=(-.185, -.515, 1.050))
    return [
        (0.0, start),
        (0.16, pose(pelvis=(-.020, -.020, -.325), pelvis_pitch=14, pelvis_bank=-4, chest_pitch=34, chest_yaw=-6,
                    head_pitch=3, head_yaw=2,
                    foot_L=(.310, -.250, 0, 0), foot_R=(-.300, .200, 0, 10),
                    hand_L=(.185, -.465, 1.030), hand_R=(-.185, -.465, 1.030))),
        (0.38, pose(pelvis=(.028, -.065, -.285), pelvis_pitch=10, pelvis_bank=5, chest_pitch=28, chest_yaw=8,
                    head_pitch=1, head_yaw=-3,
                    foot_L=(.310, -.250, 0, 0), foot_R=(-.295, .060, .105, 10),
                    hand_L=(.180, -.535, 1.065), hand_R=(-.180, -.535, 1.065))),
        (0.56, pose(pelvis=(.020, -.070, -.305), pelvis_pitch=12, pelvis_bank=3, chest_pitch=31, chest_yaw=5,
                    head_pitch=2, head_yaw=-2,
                    foot_L=(.310, -.230, .095, 8), foot_R=(-.295, .140, 0, 6),
                    hand_L=(.185, -.505, 1.050), hand_R=(-.185, -.505, 1.050))),
        (0.76, pose(pelvis=(-.025, -.055, -.290), pelvis_pitch=11, pelvis_bank=-5, chest_pitch=29, chest_yaw=-7,
                    head_pitch=1, head_yaw=2,
                    foot_L=(.310, -.260, 0, 0), foot_R=(-.295, .110, .095, 8),
                    hand_L=(.185, -.525, 1.060), hand_R=(-.185, -.525, 1.060))),
        (1.0, start),
    ]


def bull_rush():
    # Explosive low-to-high get-off from 3-point DL stance into violent chest-level power drive.
    return [
        (0.0, dl_pose(0)),
        (0.146, pose(pelvis=(.008, .010, -.420), pelvis_pitch=28,
                     chest_pitch=52, head_pitch=6,
                     foot_L=(.280, -.270, 0, -2), foot_R=(-.280, .280, .030, 22),
                     hand_L=(.240, -.310, .780), hand_R=(-.245, -.420, .620))),
        (0.30, pose(pelvis=(.000, -.055, -.350), pelvis_pitch=20,
                    chest_pitch=43, head_pitch=4,
                    foot_L=(.280, -.230, .095, 10), foot_R=(-.275, .240, 0, 12),
                    hand_L=(.200, -.450, .960), hand_R=(-.200, -.450, .960))),
        (0.396, pose(pelvis=(.000, -.080, -.330), pelvis_pitch=18,
                     chest_pitch=41, head_pitch=3,
                     foot_L=(.280, -.260, 0, 0), foot_R=(-.275, .220, 0, 12),
                     hand_L=(.190, -.540, 1.015), hand_R=(-.190, -.540, 1.015))),
        (0.60, pose(pelvis=(.000, -.070, -.340), pelvis_pitch=19,
                    chest_pitch=42, head_pitch=3,
                    foot_L=(.280, -.260, 0, 0), foot_R=(-.275, .200, .060, 14),
                    hand_L=(.195, -.530, 1.010), hand_R=(-.195, -.530, 1.010))),
        (0.812, pose(pelvis=(.000, -.060, -.335), pelvis_pitch=18,
                     chest_pitch=40, head_pitch=3,
                     foot_L=(.280, -.250, 0, 0), foot_R=(-.275, .180, .090, 12),
                     hand_L=(.195, -.520, 1.015), hand_R=(-.195, -.520, 1.015))),
        (1.0, pose(pelvis=(.000, -.060, -.335), pelvis_pitch=18,
                   chest_pitch=40, head_pitch=3,
                   foot_L=(.280, -.250, 0, 0), foot_R=(-.275, .200, 0, 10),
                   hand_L=(.195, -.520, 1.015), hand_R=(-.195, -.520, 1.015))),
    ]


def bull_rush_drive():
    def drive(shift, lean, yaw_d, left, right):
        return pose(pelvis=(shift, -.065, -.335), pelvis_pitch=18, pelvis_bank=shift * 95,
                    chest_pitch=lean, chest_bank=shift * 110, chest_yaw=yaw_d,
                    head_pitch=3, head_yaw=-yaw_d * .25, foot_L=left, foot_R=right,
                    hand_L=(.195, -.525, 1.015), hand_R=(-.195, -.525, 1.015))

    left = (.280, -.250, 0, 0)
    right = (-.275, .200, 0, 10)
    start = drive(0, 40, 0, left, right)
    return [
        (0.0, start),
        (.25, drive(-.045, 43, -8, (.280, -.125, .100, 12), right)),
        (.50, drive(.010, 40, 2, left, right)),
        (.75, drive(.045, 43, 8, left, (-.275, .080, .095, 12))),
        (1.0, start),
    ]


def block_shed():
    # Authentic defensive line club-swim & shoulder-dip rip shed with eyes locked forward on the runner.
    return [
        (0.0, pose(pelvis=(.010, -.045, -.300), pelvis_pitch=14, chest_pitch=32, head_pitch=2,
                   foot_L=(.290, -.230, 0, 0), foot_R=(-.290, .180, 0, 8),
                   hand_L=(.190, -.510, 1.050), hand_R=(-.190, -.510, 1.050))),
        (0.14, pose(pelvis=(.028, -.020, -.320), pelvis_pitch=16, pelvis_yaw=-10,
                    chest_pitch=36, chest_yaw=-14, chest_bank=6, head_pitch=3, head_yaw=-2,
                    foot_L=(.295, -.230, 0, 0), foot_R=(-.290, .190, 0, 8),
                    hand_L=(.160, -.420, 1.050), hand_R=(-.280, -.450, 1.020))),
        (0.405, pose(pelvis=(.075, -.055, -.290), pelvis_pitch=16, pelvis_yaw=-20, pelvis_bank=-10,
                     chest_pitch=30, chest_bank=-18, chest_yaw=-32,
                     head_pitch=2, head_yaw=-4,
                     foot_L=(.300, -.210, 0, 0), foot_R=(-.260, .110, .100, 12),
                     hand_L=(.300, -.440, 1.320), hand_R=(-.340, -.280, .900))),
        (0.60, pose(pelvis=(.060, -.040, -.260), pelvis_pitch=14, pelvis_yaw=-28, pelvis_bank=-14,
                    chest_pitch=28, chest_bank=-22, chest_yaw=-42,
                    head_pitch=2, head_yaw=-4,
                    foot_L=(.290, -.220, 0, 0), foot_R=(-.240, .180, 0, 8),
                    hand_L=(.220, -.480, 1.020), hand_R=(-.340, -.100, .940))),
        (0.74, pose(pelvis=(.035, -.030, -.225), pelvis_pitch=10, pelvis_yaw=-20, pelvis_bank=-6,
                    chest_pitch=24, chest_bank=-10, chest_yaw=-26,
                    head_pitch=1, head_yaw=-2,
                    foot_L=(.250, -.180, 0, 0), foot_R=(-.240, .160, .090, 12),
                    hand_L=(.240, -.340, 1.080), hand_R=(-.280, -.120, 1.060))),
        (1.0, pose(pelvis=(.016, -.010, -.180), pelvis_pitch=4, pelvis_yaw=-4,
                   chest_pitch=20, chest_yaw=-6, head_pitch=1, head_yaw=0,
                   foot_L=(.220, -.140, 0, 0), foot_R=(-.220, .120, 0, 0),
                   hand_L=(.200, -.260, 1.160), hand_R=(-.200, -.240, 1.150))),
    ]


def catch_elevated():
    # Explosive staggered 1-leg high-point leap with slight body twist and dynamic landing.
    return [
        (0.0, pose(pelvis=(.010, .000, -.140), chest_pitch=12, head_pitch=-4,
                   foot_L=(.210, -.110, 0, 0), foot_R=(-.210, .110, 0, 4),
                   hand_L=(.180, -.320, 1.480), hand_R=(-.180, -.320, 1.480))),
        (0.130, pose(pelvis=(.010, .025, -.245), pelvis_pitch=10, chest_pitch=22, head_pitch=-2,
                     foot_L=(.220, -.140, 0, -4), foot_R=(-.220, .140, 0, 10),
                     hand_L=(.225, -.280, 1.220), hand_R=(-.225, -.280, 1.220))),
        (0.24, pose(pelvis=(.006, -.020, -.010), pelvis_yaw=-6, chest_pitch=4, chest_yaw=-10, head_pitch=-10, head_yaw=-2,
                    foot_L=(.200, .060, .110, 20), foot_R=(-.200, -.140, .280, -14),
                    hand_L=(.160, -.360, 1.760), hand_R=(-.160, -.360, 1.760))),
        (0.37, pose(pelvis=(.004, -.015, .145), pelvis_pitch=-4, pelvis_yaw=-10,
                    chest_pitch=-5, chest_yaw=-16, chest_bank=-4, head_pitch=-14, head_yaw=-4,
                    foot_L=(.180, .180, .260, 26), foot_R=(-.180, -.160, .460, -18),
                    hand_L=(.120, -.260, 2.020), hand_R=(-.120, -.260, 2.020))),
        (0.537, pose(pelvis=(.004, -.010, .195), pelvis_pitch=-6, pelvis_yaw=-12,
                     chest_pitch=-8, chest_yaw=-18, chest_bank=-5, head_pitch=-15, head_yaw=-4,
                     foot_L=(.175, .200, .320, 22), foot_R=(-.175, -.140, .500, -14),
                     hand_L=(.085, -.240, 2.090), hand_R=(-.085, -.240, 2.090))),
        (0.66, pose(pelvis=(.004, -.005, .125), pelvis_pitch=-2, pelvis_yaw=-8,
                    chest_pitch=0, chest_yaw=-10, head_pitch=-8, head_yaw=-2,
                    foot_L=(.190, .120, .220, 12), foot_R=(-.190, -.120, .340, -10),
                    hand_L=(.080, -.220, 1.980), hand_R=(-.080, -.220, 1.980))),
        (0.833, pose(pelvis=(.006, .015, -.265), pelvis_pitch=10, chest_pitch=22, head_pitch=2,
                     foot_L=(.230, -.120, 0, 0), foot_R=(-.230, .120, 0, 0),
                     hand_L=(.090, -.230, 1.240), hand_R=(-.090, -.230, 1.240))),
        (1.0, ready()),
    ]


def pass_breakup():
    # Explosive angled DB leap with full-extension right-arm rip/swat across the catch point.
    return [
        (0.0, pose(pelvis=(.010, .000, -.160), chest_pitch=14, head_pitch=-4,
                   foot_L=(.210, -.090, 0, 0), foot_R=(-.210, .110, 0, 4),
                   hand_L=(.210, -.260, 1.400), hand_R=(-.210, -.260, 1.400))),
        (0.146, pose(pelvis=(.015, .045, -.230), pelvis_yaw=-10, chest_pitch=16, chest_yaw=-16,
                     head_pitch=-6, head_yaw=-2,
                     foot_L=(.215, -.100, 0, 0), foot_R=(-.220, .150, .060, 10),
                     hand_L=(.310, -.220, 1.260), hand_R=(-.260, -.220, 1.420))),
        (0.354, pose(pelvis=(.008, -.015, .065), pelvis_yaw=-12, chest_pitch=6, chest_yaw=-20, chest_bank=-6,
                     head_pitch=-12, head_yaw=-2,
                     foot_L=(.195, .120, .180, 18), foot_R=(-.195, -.120, .300, -14),
                     hand_L=(.340, -.060, 1.180), hand_R=(-.280, -.460, 1.840))),
        (0.45, pose(pelvis=(.004, -.025, .140), pelvis_yaw=4, chest_pitch=4, chest_yaw=8, chest_bank=5,
                    head_pitch=-12, head_yaw=2,
                    foot_L=(.190, .160, .260, 18), foot_R=(-.190, -.100, .380, -14),
                    hand_L=(.300, .100, 1.180), hand_R=(-.120, -.520, 1.920))),
        (0.563, pose(pelvis=(.002, -.020, .110), pelvis_yaw=14, chest_pitch=10, chest_yaw=28, chest_bank=8,
                     head_pitch=-8, head_yaw=6,
                     foot_L=(.195, .120, .200, 10), foot_R=(-.195, -.080, .280, -10),
                     hand_L=(.280, .140, 1.140), hand_R=(.100, -.460, 1.660))),
        (0.72, pose(pelvis=(.006, .015, -.245), pelvis_yaw=6, chest_pitch=22, chest_yaw=12, head_pitch=2,
                    foot_L=(.225, -.100, 0, 0), foot_R=(-.225, .120, 0, 0),
                    hand_L=(.300, -.080, 1.160), hand_R=(-.140, -.320, 1.240))),
        (0.84, pose(pelvis=(.008, .020, -.180), chest_pitch=18, chest_yaw=4, head_pitch=2,
                    foot_L=(.215, -.080, 0, 0), foot_R=(-.215, .100, 0, 0),
                    hand_L=(.220, -.200, 1.220), hand_R=(-.200, -.220, 1.220))),
        (1.0, ready()),
    ]


def carry_protect():
    # Low, violent high-and-tight traffic drive: dropped pads, two hands locked over the ball, eyes level ahead.
    start = pose(pelvis=(.014, -.015, -.220), pelvis_pitch=12, chest_pitch=31, chest_yaw=-7,
                 head_pitch=3, head_yaw=0,
                 foot_L=(.215, -.140, 0, -4), foot_R=(-.215, .150, 0, 8),
                 hand_L=(.045, -.270, 1.075), hand_R=(-.145, -.190, 1.045))
    return [
        (0.0, start),
        (0.25, pose(pelvis=(.020, -.015, -.195), pelvis_pitch=10, chest_pitch=29, chest_yaw=-4,
                    head_pitch=2, head_yaw=0,
                    foot_L=(.215, -.040, .120, 10), foot_R=(-.215, .180, 0, 6),
                    hand_L=(.040, -.260, 1.095), hand_R=(-.150, -.180, 1.065))),
        (0.5, pose(pelvis=(.008, -.020, -.235), pelvis_pitch=14, chest_pitch=34, chest_yaw=-9,
                   head_pitch=4, head_yaw=0,
                   foot_L=(.215, -.160, 0, -4), foot_R=(-.215, .140, 0, 8),
                   hand_L=(.035, -.265, 1.065), hand_R=(-.155, -.185, 1.035))),
        (0.75, pose(pelvis=(.004, -.015, -.195), pelvis_pitch=10, chest_pitch=29, chest_yaw=-4,
                    head_pitch=2, head_yaw=0,
                    foot_L=(.215, -.150, 0, 0), foot_R=(-.215, .020, .120, 10),
                    hand_L=(.040, -.260, 1.095), hand_R=(-.150, -.180, 1.065))),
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
