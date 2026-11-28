"""Author the M2 gameplay action library on the unchanged M1 practice rig.

Poses are authored as armature-space foot and wrist targets plus torso angles.
The feet are grounded from the actual cleat geometry and the arms use a two-bone
solve, so the clips survive changes to the surrounding mesh or height scale.
All actions are in place: Root remains at the ground origin and only the pelvis
and deform joints move.
"""

from math import cos, radians, sqrt

from pathlib import Path
import sys

import bpy
from mathutils import Quaternion, Vector

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from action_curves import elbow_plane, sample, smooth_band

SIDES = (("L", 1), ("R", -1))
SOCKETS = ("HelmetSocket", "ShoulderSocket.L", "ShoulderSocket.R",
           "HandSocket.L", "HandSocket.R")
FPS = 30

DEFAULT_POSE = {
    "pelvis": (0.012, 0.0, -0.107),
    "pelvis_yaw": 0.0,
    "chest_pitch": 12.0,
    "chest_yaw": 0.0,
    "chest_bank": 0.0,
    "head_pitch": 0.0,
    "head_yaw": 0.0,
    "foot_L": (0.195, -0.064, 0.0, 0.0),
    "foot_R": (-0.195, 0.064, 0.0, 0.0),
    "hand_L": (0.058, -0.228, 1.232),
    "hand_R": (-0.058, -0.162, 1.242),
}

CLIPS = {
    "PreSnap": (60, True),
    "ReceiveSnap": (24, False),
    "Dropback": (36, False),
    "Carry": (24, True),
    "Throw": (30, False),
    "CatchRun": (36, False),
    "CatchHigh": (27, False),
    "CatchLow": (27, False),
}


def pose(**overrides):
    values = dict(DEFAULT_POSE)
    values.update(overrides)
    return values


def pitch(degrees):
    return Quaternion((1, 0, 0), radians(degrees))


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


def leg(rig, side, target, foot_delta):
    names = [f"{part}.{side}" for part in ("Thigh", "Shin", "Foot")]
    thigh, shin, foot = (rig.pose.bones[name] for name in names)
    hip = thigh.head.copy()
    upper, lower = thigh.bone.length, shin.bone.length
    direction = target - hip
    length = min(upper + lower - .0001, direction.length)
    direction.normalize()
    along = (upper * upper - lower * lower + length * length) / (2 * length)
    forward = Vector((0, -1, 0))
    bend = (forward - direction * forward.dot(direction)).normalized()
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


def plant_feet(rig, targets):
    trim = 0
    for side, target, _ in targets:
        thigh = rig.pose.bones[f"Thigh.{side}"]
        shin = rig.pose.bones[f"Shin.{side}"]
        difference = thigh.head - target
        reach = .992 * (thigh.bone.length + shin.bone.length)
        vertical = sqrt(max(0, reach ** 2 - difference.x ** 2 - difference.y ** 2))
        trim = max(trim, difference.z - vertical)
    pelvis = rig.pose.bones["Pelvis"]
    pelvis.location -= pelvis.bone.matrix_local.to_quaternion().inverted() @ Vector((0, 0, trim))
    bpy.context.view_layer.update()
    for side, target, rotation in targets:
        leg(rig, side, target, rotation)


def pole_for(side, target, shoulder):
    sign = 1 if side == "L" else -1
    rise = target.z - shoulder.z
    reach = target.y - shoulder.y
    tucked = Vector((sign * .55, .38, -.82))
    backswing = Vector((sign * .90, .55, -.15))
    overhead = Vector((sign * .65, .28, -.10))
    pole = tucked.lerp(backswing, smooth_band(reach, -.04, .20))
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
    world_rotation(rig, "Pelvis", yaw(values["pelvis_yaw"]))
    chest = Quaternion((0, 1, 0), radians(values["chest_bank"])) @ pitch(values["chest_pitch"]) @ yaw(values["chest_yaw"])
    world_rotation(rig, "Chest", chest)
    world_rotation(rig, "Head", pitch(values["head_pitch"]) @ yaw(values["head_yaw"]))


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
    plant_feet(rig, targets)
    errors = []
    for side, _ in SIDES:
        errors.append(arm(rig, side, values[f"hand_{side}"], bend_history))
    return max(errors)


def ready(head_yaw=0.0, chest_yaw=0.0):
    return pose(head_yaw=head_yaw, chest_yaw=chest_yaw)


def pre_snap():
    start = pose(pelvis=(.014, .010, -.175), pelvis_yaw=-3, chest_pitch=22, chest_yaw=-6,
                 head_pitch=2, head_yaw=-10,
                 foot_L=(.230, -.140, 0, -2), foot_R=(-.230, .140, 0, 5),
                 hand_L=(.175, -.300, 1.095), hand_R=(-.165, -.290, 1.090))
    return [
        (0.0, start),
        (0.25, pose(pelvis=(.022, .008, -.166), pelvis_yaw=0, chest_pitch=20, chest_yaw=2,
                    chest_bank=1.5, head_pitch=1, head_yaw=4,
                    foot_L=(.230, -.140, 0, -2), foot_R=(-.230, .140, 0, 5),
                    hand_L=(.180, -.308, 1.110), hand_R=(-.160, -.296, 1.105))),
        (0.50, pose(pelvis=(.004, .012, -.182), pelvis_yaw=3, chest_pitch=23, chest_yaw=7,
                    chest_bank=-1.5, head_pitch=2, head_yaw=12,
                    foot_L=(.230, -.140, 0, -2), foot_R=(-.230, .140, 0, 5),
                    hand_L=(.172, -.312, 1.088), hand_R=(-.170, -.302, 1.085))),
        (0.75, pose(pelvis=(.008, .010, -.170), pelvis_yaw=-1, chest_pitch=21, chest_yaw=0,
                    chest_bank=0.5, head_pitch=1, head_yaw=0,
                    foot_L=(.230, -.140, 0, -2), foot_R=(-.230, .140, 0, 5),
                    hand_L=(.176, -.304, 1.102), hand_R=(-.164, -.294, 1.098))),
        (1.0, start),
    ]


def receive_snap():
    return [
        (0.0, pose(pelvis=(.006, .016, -.160), chest_pitch=18, head_pitch=4,
                   foot_L=(.220, -.120, 0, -2), foot_R=(-.220, .120, 0, 4),
                   hand_R=(-.095, -.420, 1.180), hand_L=(.095, -.420, 1.180))),
        (0.28, pose(pelvis=(.004, .022, -.182), chest_pitch=16, head_pitch=5,
                    foot_L=(.225, -.120, 0, -2), foot_R=(-.225, .130, 0, 4),
                    hand_R=(-.082, -.370, 1.175), hand_L=(.082, -.370, 1.175))),
        (0.52, pose(pelvis=(.002, .012, -.168), pelvis_yaw=-6, chest_pitch=18, chest_yaw=-8, head_pitch=2, head_yaw=0,
                    foot_L=(.220, -.110, 0, 0), foot_R=(-.220, .140, 0, 4),
                    hand_R=(-.075, -.200, 1.245), hand_L=(.055, -.240, 1.240))),
        (0.76, pose(pelvis=(.008, .006, -.150), pelvis_yaw=-8, chest_pitch=16, chest_yaw=-10, head_pitch=1, head_yaw=-2,
                    foot_L=(.215, -.100, 0, 0), foot_R=(-.215, .140, 0, 2),
                    hand_R=(-.085, -.180, 1.275), hand_L=(.045, -.230, 1.265))),
        (1.0, pose(pelvis=(.010, .004, -.140), pelvis_yaw=-6, chest_pitch=15, chest_yaw=-8, head_pitch=1, head_yaw=-2,
                   foot_L=(.210, -.100, 0, 0), foot_R=(-.210, .120, 0, 0),
                   hand_R=(-.085, -.175, 1.280), hand_L=(.045, -.225, 1.270))),
    ]


def dropback():
    # Authentic angled 3-step QB dropback: right hip opens while eyes stay locked straight downfield (world head_yaw ~ 0).
    return [
        (0.0, pose(pelvis=(.008, .008, -.148), pelvis_yaw=-8, chest_pitch=16, chest_yaw=-12, head_pitch=1, head_yaw=-2,
                   foot_L=(.210, -.100, 0, 0), foot_R=(-.210, .120, 0, 0),
                   hand_R=(-.090, -.185, 1.280), hand_L=(.045, -.235, 1.270))),
        (0.14, pose(pelvis=(.004, .026, -.168), pelvis_yaw=-18, chest_pitch=18, chest_yaw=-26, head_pitch=1, head_yaw=-4,
                    foot_L=(.210, -.100, 0, 0), foot_R=(-.230, .200, .120, 16),
                    hand_R=(-.115, -.170, 1.295), hand_L=(.020, -.235, 1.285))),
        (0.30, pose(pelvis=(-.008, .044, -.182), pelvis_yaw=-24, chest_pitch=17, chest_yaw=-34, head_pitch=0, head_yaw=-5,
                    foot_L=(.210, -.060, 0, 0), foot_R=(-.240, .280, 0, 6),
                    hand_R=(-.125, -.165, 1.290), hand_L=(.010, -.230, 1.280))),
        (0.48, pose(pelvis=(-.012, .054, -.162), pelvis_yaw=-26, chest_pitch=15, chest_yaw=-36, head_pitch=0, head_yaw=-4,
                    foot_L=(.180, .120, .130, 18), foot_R=(-.240, .280, 0, 6),
                    hand_R=(-.130, -.160, 1.305), hand_L=(.008, -.228, 1.295))),
        (0.66, pose(pelvis=(-.016, .060, -.178), pelvis_yaw=-22, chest_pitch=14, chest_yaw=-32, head_pitch=0, head_yaw=-2,
                    foot_L=(.200, .060, 0, 0), foot_R=(-.240, .320, .090, 14),
                    hand_R=(-.125, -.165, 1.300), hand_L=(.015, -.232, 1.290))),
        (0.84, pose(pelvis=(-.010, .056, -.168), pelvis_yaw=-16, chest_pitch=13, chest_yaw=-24, head_pitch=0, head_yaw=0,
                    foot_L=(.210, -.120, 0, 0), foot_R=(-.235, .280, 0, 4),
                    hand_R=(-.110, -.175, 1.305), hand_L=(.030, -.238, 1.295))),
        (1.0, pose(pelvis=(-.006, .052, -.158), pelvis_yaw=-14, chest_pitch=13, chest_yaw=-20, head_pitch=0, head_yaw=0,
                   foot_L=(.215, -.140, 0, 0), foot_R=(-.235, .260, 0, 4),
                   hand_R=(-.105, -.175, 1.305), hand_L=(.035, -.240, 1.295))),
    ]


def carry():
    start = pose(pelvis=(.016, -.010, -.128), pelvis_yaw=6, chest_pitch=22, chest_yaw=-11, head_pitch=3, head_yaw=-2,
                 foot_L=(.175, -.280, 0, -12), foot_R=(-.175, .260, .110, 18),
                 hand_R=(-.215, -.110, 1.145), hand_L=(.250, .180, 1.150))
    return [
        (0.0, start),
        (0.25, pose(pelvis=(.022, -.012, -.096), pelvis_yaw=2, chest_pitch=20, chest_yaw=-3, head_pitch=2, head_yaw=0,
                    foot_L=(.175, -.020, .015, 4), foot_R=(-.175, -.060, .280, -14),
                    hand_R=(-.210, -.100, 1.165), hand_L=(.210, -.220, 1.310))),
        (0.50, pose(pelvis=(.010, -.010, -.128), pelvis_yaw=-6, chest_pitch=22, chest_yaw=11, head_pitch=3, head_yaw=2,
                    foot_R=(-.175, -.280, 0, -12), foot_L=(.175, .260, .110, 18),
                    hand_R=(-.215, -.110, 1.145), hand_L=(.190, -.360, 1.400))),
        (0.75, pose(pelvis=(.004, -.012, -.096), pelvis_yaw=-2, chest_pitch=20, chest_yaw=3, head_pitch=2, head_yaw=0,
                    foot_R=(-.175, -.020, .015, 4), foot_L=(.175, -.060, .280, -14),
                    hand_R=(-.210, -.100, 1.165), hand_L=(.230, -.040, 1.240))),
        (1.0, start),
    ]


def throw():
    # Full athletic QB throwing mechanics: eyes locked straight downfield (world head_yaw ~ 0),
    # coil onto rear leg, lead stride, hip-shoulder separation, high 3/4 release at t=0.60, follow-through.
    return [
        (0.0, pose(pelvis=(.005, .015, -.135), pelvis_yaw=-8, chest_pitch=13, chest_yaw=-14, head_pitch=1, head_yaw=-2,
                   foot_L=(.210, -.120, 0, 0), foot_R=(-.220, .140, 0, 2),
                   hand_R=(-.100, -.180, 1.290), hand_L=(.050, -.245, 1.280))),
        (0.18, pose(pelvis=(-.032, .068, -.150), pelvis_yaw=-22, chest_pitch=9, chest_yaw=-44, chest_bank=-4,
                    head_pitch=-1, head_yaw=-6,
                    foot_L=(.215, -.220, .045, -8), foot_R=(-.240, .210, 0, 4),
                    hand_R=(-.300, .120, 1.500), hand_L=(.235, -.410, 1.380))),
        (0.36, pose(pelvis=(-.045, .085, -.168), pelvis_yaw=-28, chest_pitch=10, chest_yaw=-54, chest_bank=-7,
                    head_pitch=-2, head_yaw=-8,
                    foot_L=(.220, -.340, .055, -12), foot_R=(-.245, .240, 0, 6),
                    hand_R=(-.285, .225, 1.590), hand_L=(.260, -.475, 1.400))),
        (0.50, pose(pelvis=(-.010, -.010, -.158), pelvis_yaw=8, chest_pitch=13, chest_yaw=-12, chest_bank=6,
                    head_pitch=-1, head_yaw=-2,
                    foot_L=(.220, -.380, 0, 0), foot_R=(-.240, .240, .020, 16),
                    hand_R=(-.200, -.010, 1.710), hand_L=(.320, -.220, 1.220))),
        (0.60, pose(pelvis=(.024, -.068, -.148), pelvis_yaw=18, chest_pitch=17, chest_yaw=24, chest_bank=10,
                    head_pitch=1, head_yaw=2,
                    foot_L=(.220, -.380, 0, 0), foot_R=(-.215, .240, .050, 32),
                    hand_R=(-.085, -.380, 1.630), hand_L=(.300, -.040, 1.120))),
        (0.76, pose(pelvis=(.036, -.055, -.162), pelvis_yaw=24, chest_pitch=26, chest_yaw=42, chest_bank=8,
                    head_pitch=4, head_yaw=6,
                    foot_L=(.220, -.380, 0, 0), foot_R=(-.200, .200, .055, 36),
                    hand_R=(.165, -.360, 1.090), hand_L=(.225, .130, 1.060))),
        (1.0, pose(pelvis=(.016, -.010, -.126), pelvis_yaw=6, chest_pitch=15, chest_yaw=10,
                   head_pitch=2, head_yaw=2,
                   foot_L=(.210, -.210, 0, 0), foot_R=(-.210, .150, 0, 0),
                   hand_R=(.080, -.275, 1.170), hand_L=(.150, -.120, 1.140))),
    ]


def catch_run():
    # In-stride hands catch: receiver keeps active running legs while reaching out, plucking,
    # and tucking the football cleanly into sprint stride.
    return [
        (0.0, pose(pelvis=(.014, -.010, -.125), pelvis_yaw=5, chest_pitch=16, chest_yaw=-8, head_pitch=-8,
                   foot_L=(.180, -.250, 0, -10), foot_R=(-.180, .230, .100, 16),
                   hand_R=(-.120, -.390, 1.450), hand_L=(.120, -.390, 1.450))),
        (0.18, pose(pelvis=(.012, -.022, -.102), pelvis_yaw=-3, chest_pitch=12, chest_yaw=-4, head_pitch=-12,
                    foot_L=(.180, -.040, .020, 4), foot_R=(-.180, -.180, .240, -12),
                    hand_R=(-.095, -.485, 1.510), hand_L=(.095, -.485, 1.510))),
        (0.32, pose(pelvis=(.010, -.012, -.130), pelvis_yaw=-5, chest_pitch=16, chest_yaw=4, head_pitch=-6,
                    foot_L=(.180, .200, .110, 16), foot_R=(-.180, -.250, 0, -10),
                    hand_R=(-.070, -.445, 1.430), hand_L=(.070, -.445, 1.430))),
        (0.50, pose(pelvis=(.012, .004, -.112), pelvis_yaw=3, chest_pitch=21, chest_yaw=-6, head_pitch=0,
                    foot_L=(.180, -.160, .220, -12), foot_R=(-.180, .020, .015, 6),
                    hand_R=(-.195, -.135, 1.190), hand_L=(.085, -.240, 1.210))),
        (0.68, pose(pelvis=(.014, -.008, -.128), pelvis_yaw=6, chest_pitch=22, chest_yaw=-10, head_pitch=-6,
                    foot_L=(.175, -.280, 0, -12), foot_R=(-.175, .240, .110, 18),
                    hand_R=(-.215, -.110, 1.145), hand_L=(.240, .140, 1.160))),
        (0.84, pose(pelvis=(.008, -.008, -.100), pelvis_yaw=-2, chest_pitch=20, chest_yaw=4, head_pitch=-6,
                    foot_R=(-.175, -.050, .250, -12), foot_L=(.175, -.020, .015, 6),
                    hand_R=(-.210, -.100, 1.160), hand_L=(.200, -.280, 1.340))),
        (1.0, pose(pelvis=(.012, -.010, -.126), pelvis_yaw=-5, chest_pitch=22, chest_yaw=9, head_pitch=-6,
                   foot_R=(-.175, -.260, 0, -12), foot_L=(.175, .220, .100, 16),
                   hand_R=(-.215, -.110, 1.145), hand_L=(.200, -.340, 1.380))),
    ]


def catch_high():
    # Athletic staggered one-leg leap to high-point the ball and land balanced.
    return [
        (0.0, pose(pelvis=(.008, .005, -.185), chest_pitch=16, head_pitch=-10,
                   foot_L=(.210, -.140, 0, -4), foot_R=(-.210, .140, 0, 8),
                   hand_R=(-.140, -.320, 1.520), hand_L=(.140, -.320, 1.520))),
        (0.24, pose(pelvis=(.004, -.010, .045), pelvis_yaw=-8, chest_pitch=-2, chest_yaw=-12,
                    chest_bank=-4, head_pitch=-18, head_yaw=10,
                    foot_L=(.185, .120, .140, 26), foot_R=(-.185, -.180, .360, -14),
                    hand_R=(-.090, -.260, 1.940), hand_L=(.090, -.260, 1.940))),
        (0.38, pose(pelvis=(.004, -.010, .070), pelvis_yaw=-10, chest_pitch=-4, chest_yaw=-14,
                    chest_bank=-5, head_pitch=-16, head_yaw=12,
                    foot_L=(.185, .160, .200, 22), foot_R=(-.185, -.160, .400, -12),
                    hand_R=(-.055, -.240, 1.900), hand_L=(.055, -.240, 1.900))),
        (0.58, pose(pelvis=(.006, .000, -.075), pelvis_yaw=-4, chest_pitch=10, chest_yaw=-6,
                    head_pitch=-4, head_yaw=4,
                    foot_L=(.210, .060, .040, 8), foot_R=(-.210, -.120, .080, -6),
                    hand_R=(-.075, -.200, 1.520), hand_L=(.075, -.220, 1.520))),
        (0.78, pose(pelvis=(.008, .005, -.210), chest_pitch=18, head_pitch=-2,
                    foot_L=(.225, -.080, 0, 0), foot_R=(-.225, .120, 0, 0),
                    hand_R=(-.075, -.185, 1.240), hand_L=(.075, -.235, 1.235))),
        (1.0, ready()),
    ]


def catch_low():
    # Dynamic low lunge/scoop with staggered athletic base.
    return [
        (0.0, ready()),
        (0.22, pose(pelvis=(.010, -.045, -.405), pelvis_yaw=6, chest_pitch=48, chest_yaw=8, head_pitch=14,
                    foot_L=(.240, -.300, 0, -4), foot_R=(-.230, .260, 0, 22),
                    hand_R=(-.095, -.420, .590), hand_L=(.095, -.420, .590))),
        (0.40, pose(pelvis=(.008, -.035, -.425), pelvis_yaw=4, chest_pitch=50, chest_yaw=6, head_pitch=16,
                    foot_L=(.240, -.300, 0, -4), foot_R=(-.230, .260, 0, 22),
                    hand_R=(-.050, -.370, .580), hand_L=(.050, -.370, .580))),
        (0.60, pose(pelvis=(.006, -.015, -.265), chest_pitch=28, head_pitch=6,
                    foot_L=(.225, -.200, 0, 0), foot_R=(-.225, .160, 0, 10),
                    hand_R=(-.075, -.250, .960), hand_L=(.075, -.265, .960))),
        (0.80, pose(pelvis=(.008, .000, -.135), chest_pitch=16, head_pitch=0,
                    foot_L=(.205, -.100, 0, 0), foot_R=(-.205, .100, 0, 0),
                    hand_R=(-.065, -.175, 1.240), hand_L=(.065, -.225, 1.235))),
        (1.0, ready()),
    ]


KEYS = {
    "PreSnap": pre_snap,
    "ReceiveSnap": receive_snap,
    "Dropback": dropback,
    "Carry": carry,
    "Throw": throw,
    "CatchRun": catch_run,
    "CatchHigh": catch_high,
    "CatchLow": catch_low,
}


def bake_action(rig, boot_vertices, name, frame_count, cyclic):
    keys = KEYS[name]()
    action = bpy.data.actions.new(name)
    action.use_fake_user = True
    action.use_cyclic = cyclic
    rig.animation_data.action = action
    previous = {}
    maximum_error = 0.0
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
    for name, (frames, cyclic) in CLIPS.items():
        errors[name] = bake_action(rig, boot_vertices, name, frames, cyclic)
    rig.animation_data.action = bpy.data.actions["PreSnap"]
    bpy.context.scene.frame_set(1)
    return errors
