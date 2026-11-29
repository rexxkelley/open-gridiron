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
from action_limbs import arm_rotations, hinge_rotations, track_direction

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
    "foot_yaw": (0.0, 0.0),
    "hand_L": (0.058, -0.228, 1.232),
    "hand_R": (-0.058, -0.162, 1.242),
    "elbows": ((.45, .08, -.90), (-.48, .10, -.88)),
    "palms": ((-.86, -.30, -.08), (.83, -.35, -.06)),
}

CLIPS = {
    "PreSnap": (60, True),
    "ReceiveSnap": (24, False),
    "Dropback": (36, False),
    "Carry": (24, True),
    "Throw": (30, False),
    "ThrowBullet": (24, False),
    "ThrowLob": (33, False),
    "ThrowRunLeft": (21, False),
    "ThrowRunRight": (21, False),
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


def leg(rig, side, target, foot_delta, fit, history):
    names = [f"{part}.{side}" for part in ("Thigh", "Shin", "Foot")]
    thigh, shin, foot = (rig.pose.bones[name] for name in names)
    hip = thigh.head.copy()
    upper, lower = thigh.bone.length, shin.bone.length
    direction = target - hip
    length = min(upper + lower - .0001, direction.length)
    direction.normalize()
    along = (upper * upper - lower * lower + length * length) / (2 * length)
    forward = (foot_delta @ Vector((0, -1, 0))) if fit else Vector((0, -1, 0))
    forward.z = 0
    bend = (forward - direction * forward.dot(direction)).normalized()
    if fit:
        bend = elbow_plane(direction, forward, history.get("knee"), radians(600 / FPS))
        history["knee"] = (direction.copy(), bend)
    knee = hip + direction * along + bend * sqrt(max(0, upper * upper - along * along))
    ankle = hip + direction * length
    upper_rest = shin.bone.head_local - thigh.bone.head_local
    lower_rest = foot.bone.head_local - shin.bone.head_local
    if fit:
        thigh_delta, shin_delta = hinge_rotations(upper_rest, lower_rest, knee - hip, ankle - knee, bend, direction)
    else:
        thigh_delta = upper_rest.rotation_difference(knee - hip)
        shin_delta = lower_rest.rotation_difference(ankle - knee)
    world_rotation(rig, names[0], thigh_delta)
    world_rotation(rig, names[1], shin_delta)
    world_rotation(rig, names[2], foot_delta)


def boot(boot_vertices, side, x, forward, lift, angle, toe_yaw):
    rotation = yaw(toe_yaw) @ pitch(angle)
    points = boot_vertices[side]
    sole = min((rotation @ point).z for point in points)
    return side, Vector((x, -forward, lift - sole)), rotation


def plant_feet(rig, targets, fit, bend_history):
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
        leg(rig, side, target, rotation, fit, bend_history.setdefault(side, {}))


def pole_for(side, target, shoulder):
    sign = 1 if side == "L" else -1
    rise = target.z - shoulder.z
    reach = target.y - shoulder.y
    tucked = Vector((sign * .55, .38, -.82))
    backswing = Vector((sign * .90, .55, -.15))
    overhead = Vector((sign * .65, .28, -.10))
    pole = tucked.lerp(backswing, smooth_band(reach, -.04, .20))
    return pole.lerp(overhead, smooth_band(rise, .05, .36))

def arm(rig, side, target, history, elbow_pole, palm):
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
    if elbow_pole is not None:
        direction = track_direction(direction, history.get("axis"), radians(780 / FPS))
        history["axis"] = direction.copy()
    else:
        direction.normalize()
    along = (upper_length * upper_length - lower_length * lower_length + length * length) / (2 * length)
    pole = Vector(elbow_pole) if elbow_pole is not None else pole_for(side, Vector(target), shoulder)
    bend = elbow_plane(direction, pole, history.get("elbow"), radians(480 / FPS))
    history["elbow"] = (direction.copy(), bend)
    elbow = shoulder + direction * along + bend * sqrt(max(0, upper_length * upper_length - along * along))
    wrist = shoulder + direction * length
    upper_rest = fore.bone.head_local - upper.bone.head_local
    lower_rest = fore.bone.tail_local - fore.bone.head_local
    if elbow_pole is not None:
        upper_delta, fore_delta = arm_rotations(upper_rest, lower_rest, elbow - shoulder, wrist - elbow, bend,
                                                direction, palm, 1 if side == "L" else -1, history, FPS)
    else:
        upper_delta = upper_rest.rotation_difference(elbow - shoulder)
        fore_delta = lower_rest.rotation_difference(wrist - elbow)
    world_rotation(rig, upper.name, upper_delta)
    world_rotation(rig, fore.name, fore_delta)
    return error


def body_pose(rig, values):
    pelvis = rig.pose.bones["Pelvis"]
    pelvis.location = pelvis.bone.matrix_local.to_quaternion().inverted() @ Vector(values["pelvis"])
    world_rotation(rig, "Pelvis", yaw(values["pelvis_yaw"]))
    chest = Quaternion((0, 1, 0), radians(values["chest_bank"])) @ pitch(values["chest_pitch"]) @ yaw(values["chest_yaw"])
    world_rotation(rig, "Chest", chest)
    world_rotation(rig, "Head", pitch(values["head_pitch"]) @ yaw(values["head_yaw"]))


def apply_pose(rig, boot_vertices, values, bend_history, fit):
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
             max(0.0, values[f"foot_{side}"][2]), values[f"foot_{side}"][3], values["foot_yaw"][index])
        for index, (side, _) in enumerate(SIDES)
    ]
    plant_feet(rig, targets, fit, bend_history)
    errors = []
    for index, (side, _) in enumerate(SIDES):
        errors.append(arm(rig, side, values[f"hand_{side}"], bend_history.setdefault(side, {}),
                          values["elbows"][index] if fit else None, values["palms"][index]))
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


def pass_set():
    return pose(pelvis=(-.012, .012, -.102), pelvis_yaw=-12, chest_pitch=8, chest_yaw=-16,
                foot_L=(.165, -.15, 0, 0), foot_R=(-.202, .125, 0, 0),
                foot_yaw=(7, -16),
                hand_R=(-.18, -.23, 1.34), hand_L=(.005, -.33, 1.33))


def throw_finish():
    return pose(pelvis=(.022, -.034, -.11), pelvis_yaw=9, chest_pitch=14, chest_yaw=14,
                foot_L=(.168, -.28, 0, 0), foot_R=(-.187, .092, .02, 12),
                foot_yaw=(9, 9), hand_R=(-.16, -.24, 1.15), hand_L=(.185, -.29, 1.19))


def throw():
    return [
        (0, pass_set()),
        (.20, pose(pelvis=(-.035, .04, -.123), pelvis_yaw=-22, chest_yaw=-37, chest_pitch=7,
                   foot_L=(.173, -.20, .07, -10), foot_R=(-.202, .125, 0, 0), foot_yaw=(8, -16),
                   hand_R=(-.31, -.045, 1.48), hand_L=(.19, -.41, 1.34),
                   elbows=((.38, 0, -.92), (-.90, .20, .03)))),
        (.37, pose(pelvis=(-.052, .055, -.139), pelvis_yaw=-23, chest_yaw=-51, chest_pitch=8,
                   foot_L=(.19, -.32, .04, -9), foot_R=(-.202, .125, 0, 2), foot_yaw=(10, -15),
                   hand_R=(-.34, .15, 1.62), hand_L=(.22, -.45, 1.32),
                   elbows=((.45, 0, -.90), (-.82, .50, .16)),
                   palms=((-.42, 0, -.91), (.25, -.95, .18)))),
        (.50, pose(pelvis=(-.023, -.018, -.132), pelvis_yaw=3, chest_yaw=-16, chest_pitch=12,
                   foot_L=(.19, -.35, 0, 0), foot_R=(-.202, .125, 0, 20), foot_yaw=(13, -5),
                   hand_R=(-.37, -.15, 1.76), hand_L=(.18, -.34, 1.29),
                   elbows=((.45, .04, -.89), (-.86, -.30, .08)),
                   palms=((-.88, -.06, -.46), (-.05, -.76, -.56)))),
        (.60, pose(pelvis=(.026, .029, -.136), pelvis_yaw=13, chest_pitch=9, chest_yaw=-29, chest_bank=5,
                   foot_L=(.19, -.35, 0, 0), foot_R=(-.192, .13, 0, 31), foot_yaw=(13, 20),
                   hand_R=(-.24, -.352, 1.67), hand_L=(.20, -.32, 1.24),
                   elbows=((.47, .03, -.87), (-.64, -.10, -.65)),
                   palms=((-.86, -.16, -.31), (-.23, -.10, -.97)))),
        (.75, pose(pelvis=(.041, -.09, -.142), pelvis_yaw=28, chest_pitch=26, chest_yaw=41, chest_bank=9,
                   foot_L=(.19, -.35, 0, 0), foot_R=(-.164, .08, .06, 25), foot_yaw=(13, 32),
                   hand_R=(.043, -.55, 1.13), hand_L=(.17, -.26, 1.19),
                   elbows=((.47, .03, -.87), (-.57, -.38, -.71)),
                   palms=((-.89, -.20, -.32), (-.14, -.74, -.52)))),
        (1, throw_finish()),
    ]


def throw_bullet():
    return [
        (0, pass_set()),
        (.21, pose(pelvis=(-.03, .035, -.126), pelvis_yaw=-17, chest_pitch=10, chest_yaw=-30,
                   foot_L=(.18, -.22, .05, -9), foot_R=(-.202, .125, 0, 0), foot_yaw=(7, -16),
                   hand_R=(-.32, .02, 1.49), hand_L=(.12, -.34, 1.29),
                   elbows=((.44, 0, -.9), (-.9, .38, .01)))),
        (.375, pose(pelvis=(-.025, .016, -.129), pelvis_yaw=-9, chest_pitch=12, chest_yaw=-24,
                    foot_L=(.18, -.28, 0, 0), foot_R=(-.202, .125, 0, 7), foot_yaw=(7, -14),
                    hand_R=(-.458, -.235, 1.65), hand_L=(.12, -.37, 1.26),
                    elbows=((.40, .0, -.90), (-.94, -.30, .02)),
                    palms=((-.72, -.06, -.52), (.16, -.82, -.50)))),
        (.50, pose(pelvis=(.029, .037, -.142), pelvis_yaw=12, chest_pitch=10, chest_yaw=-31, chest_bank=6,
                   foot_L=(.18, -.28, 0, 0), foot_R=(-.194, .13, 0, 29), foot_yaw=(7, 18),
                   hand_R=(-.244, -.363, 1.585), hand_L=(.18, -.34, 1.22),
                   elbows=((.40, .04, -.90), (-.44, -.22, -.85)),
                   palms=((-.90, 0, -.37), (-.30, -.13, -.92)))),
        (.67, pose(pelvis=(.048, -.075, -.147), pelvis_yaw=30, chest_pitch=31, chest_yaw=46, chest_bank=10,
                   foot_L=(.18, -.28, 0, 0), foot_R=(-.171, .084, .075, 20), foot_yaw=(7, 31),
                   hand_R=(.06, -.512, 1.08), hand_L=(.163, -.29, 1.19),
                   elbows=((.40, .04, -.90), (-.55, -.27, -.78)),
                   palms=((-.88, .06, -.31), (-.16, -.78, -.60)))),
        (1, throw_finish()),
    ]


def throw_lob():
    return [
        (0, pass_set()),
        (.23, pose(pelvis=(-.024, .047, -.105), pelvis_yaw=-18, chest_pitch=5, chest_yaw=-31, head_pitch=-6,
                   foot_L=(.168, -.203, .047, -8), foot_R=(-.202, .125, 0, 0), foot_yaw=(5, -16),
                   hand_R=(-.32, .06, 1.56), hand_L=(.17, -.37, 1.37),
                   elbows=((.42, .02, -.90), (-.84, .44, .24)))),
        (.39, pose(pelvis=(-.025, .03, -.106), pelvis_yaw=-14, chest_pitch=4, chest_yaw=-43, head_pitch=-9,
                   foot_L=(.17, -.31, 0, 0), foot_R=(-.202, .125, 0, 4), foot_yaw=(6, -11),
                   hand_R=(-.37, .03, 1.73), hand_L=(.19, -.41, 1.37),
                   elbows=((.42, 0, -.90), (-.86, .20, .39)),
                   palms=((-.60, -.13, -.65), (.06, -.88, -.29)))),
        (18 / 33, pose(pelvis=(.018, .028, -.106), pelvis_yaw=13, chest_pitch=5, chest_yaw=-24, head_pitch=-11,
                       foot_L=(.17, -.31, 0, 0), foot_R=(-.192, .129, 0, 28), foot_yaw=(6, 19),
                       hand_R=(-.236, -.328, 1.817), hand_L=(.18, -.31, 1.26),
                       elbows=((.43, 0, -.88), (-.72, -.25, .15)),
                       palms=((-.82, 0, -.50), (-.07, -.28, -.93)))),
        (.69, pose(pelvis=(.035, -.07, -.091), pelvis_yaw=25, chest_pitch=13, chest_yaw=36, head_pitch=-6,
                   foot_L=(.17, -.31, 0, 0), foot_R=(-.177, .075, .059, 20), foot_yaw=(6, 31),
                   hand_R=(-.025, -.568, 1.55), hand_L=(.19, -.27, 1.21),
                   elbows=((.44, 0, -.89), (-.52, -.24, -.76)),
                   palms=((-.85, 0, -.45), (-.12, -.39, -.90)))),
        (1, throw_finish()),
    ]


def throw_on_run(side):
    # Both rollouts release with the right hand. Only the stride and weight transfer change side.
    lead, trail = ("L", "R") if side > 0 else ("R", "L")

    def feet(leading, trailing):
        return {f"foot_{lead}": (side * leading[0], *leading[1:]),
                f"foot_{trail}": (-side * trailing[0], *trailing[1:])}

    return [
        (0, pose(pelvis=(0, -.02, -.115), pelvis_yaw=side * 7, chest_pitch=20, chest_yaw=-8,
                 foot_yaw=(8, -8), hand_R=(-.21, -.24, 1.29), hand_L=(.13, -.30, 1.26),
                 **feet((.16, -.18, .145, -13), (.18, .15, 0, 17)))),
        (5 / 21, pose(pelvis=(side * .046, -.025, -.098), pelvis_yaw=side * 13, chest_pitch=16,
                      chest_yaw=-30 - side * 6, chest_bank=side * 10, foot_yaw=(12 + side * 7, -12 + side * 7),
                      hand_R=(-.410, .005, 1.655), hand_L=(.19, -.41, 1.31),
                      elbows=((.44, 0, -.89), (-.86, .23, -.19)),
                      palms=((-.72, -.10, -.64), (.15, -.91, -.22)),
                      **feet((.27, -.31, .055, -11), (.15, .33, .06, 37)))),
        (10 / 21, pose(pelvis=(side * .074, .033, -.132), pelvis_yaw=side * 11 + 10, chest_pitch=10,
                       chest_yaw=-29 + side * 6, chest_bank=side * 8,
                       foot_yaw=(13 + side * 10, -11 + side * 10), hand_R=(-.247 + side * .03, -.364, 1.63),
                       hand_L=(.23 + side * .04, -.325, 1.24),
                       elbows=((.42, 0, -.90), (-.65, -.13, -.65)),
                       palms=((-.84, .0, -.49), (-.22, -.12, -.97)),
                       **feet((.27, -.34, 0, 0), (.17, .29, .155, 25)))),
        (15 / 21, pose(pelvis=(side * .062, -.074, -.103), pelvis_yaw=side * 12 + 11, chest_pitch=25,
                       chest_yaw=40, chest_bank=side * 8, foot_yaw=(11 + side * 9, -9 + side * 9),
                       hand_R=(.075 + side * .033, -.528, 1.15), hand_L=(.17 + side * .045, -.28, 1.20),
                       elbows=((.43, 0, -.90), (-.55, -.30, -.77)),
                       palms=((-.90, .0, -.43), (-.15, -.75, -.42)),
                       **feet((.27, -.34, 0, 14), (.172, -.18, .14, -8)))),
        (1, pose(pelvis=(side * .039, -.043, -.115), pelvis_yaw=side * 10, chest_pitch=24, chest_yaw=-4,
                 foot_yaw=(8, -8), hand_R=(-.206, -.22, 1.17), hand_L=(.21, -.28, 1.29),
                 **feet((.16, .18, .135, 18), (.17, -.30, 0, -4)))),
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
    "ThrowBullet": throw_bullet,
    "ThrowLob": throw_lob,
    "ThrowRunLeft": lambda: throw_on_run(1),
    "ThrowRunRight": lambda: throw_on_run(-1),
    "CatchRun": catch_run,
    "CatchHigh": catch_high,
    "CatchLow": catch_low,
}


def bake_action(rig, boot_vertices, name, frame_count, cyclic):
    keys = KEYS[name]()
    action = bpy.data.actions.new(name)
    action.use_fake_user = True
    action.use_cyclic = cyclic
    release_frames = {"Throw": 19, "ThrowBullet": 13, "ThrowLob": 19, "ThrowRunLeft": 11, "ThrowRunRight": 11}
    fit_limbs = name in release_frames
    if fit_limbs:
        action.pose_markers.new("Release").frame = release_frames[name]
    rig.animation_data.action = action
    previous = {}
    maximum_error = 0.0
    bend_history = {}
    if cyclic:
        # Seed the bend from a preceding loop so the first frame has the same history as the last.
        for step in range(frame_count):
            apply_pose(rig, boot_vertices, sample(keys, step / frame_count, cyclic), bend_history, fit_limbs)
    for step in range(frame_count + 1):
        frame = step + 1
        t = step / frame_count
        values = sample(keys, t, cyclic)
        maximum_error = max(maximum_error, apply_pose(rig, boot_vertices, values, bend_history, fit_limbs))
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
