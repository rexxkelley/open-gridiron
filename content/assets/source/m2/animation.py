"""Author the M2 gameplay action library on the unchanged M1 practice rig.

Poses are authored as armature-space foot and wrist targets plus torso angles.
The feet are grounded from the actual cleat geometry and the arms use a two-bone
solve, so the clips survive changes to the surrounding mesh or height scale.
All actions are in place: Root remains at the ground origin and only the pelvis
and deform joints move.
"""

from math import cos, radians, sqrt

import bpy
from mathutils import Quaternion, Vector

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
    if target.y - shoulder.y > .06:
        return Vector((sign, .70, .10))
    if target.z - shoulder.z > .18:
        return Vector((sign, .45, .15))
    return Vector((sign, .15, -.60))


def arm(rig, side, target):
    upper = rig.pose.bones[f"UpperArm.{side}"]
    fore = rig.pose.bones[f"Forearm.{side}"]
    shoulder = upper.head.copy()
    direction = Vector(target) - shoulder
    upper_length, lower_length = upper.bone.length, fore.bone.length
    maximum = (upper_length + lower_length) * .995
    error = max(0.0, direction.length - maximum)
    length = min(direction.length, maximum)
    if direction.length < 1e-5:
        return error
    direction.normalize()
    along = (upper_length * upper_length - lower_length * lower_length + length * length) / (2 * length)
    pole = pole_for(side, Vector(target), shoulder)
    bend = pole - direction * pole.dot(direction)
    if bend.length < 1e-4:
        bend = Vector((0, 0, -1)) - direction * direction.z
    bend.normalize()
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


def apply_pose(rig, boot_vertices, values):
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
        errors.append(arm(rig, side, values[f"hand_{side}"]))
    return max(errors)


def _catmull(p0, p1, p2, p3, u):
    return .5 * (2 * p1 + (-p0 + p2) * u + (2 * p0 - 5 * p1 + 4 * p2 - p3) * u * u
                 + (-p0 + 3 * p1 - 3 * p2 + p3) * u * u * u)


def _value(p0, p1, p2, p3, u):
    if isinstance(p1, tuple):
        return tuple(_value(a, b, c, d, u) for a, b, c, d in zip(p0, p1, p2, p3))
    return _catmull(p0, p1, p2, p3, u)


def sample(keys, t, cyclic):
    if t <= keys[0][0]:
        return keys[0][1]
    if t >= keys[-1][0]:
        return keys[-1][1]
    for index in range(len(keys) - 1):
        if keys[index][0] <= t <= keys[index + 1][0]:
            break
    if cyclic:
        unique = len(keys) - 1
        previous = keys[(index - 1) % unique][1]
        following = keys[(index + 2) % unique][1]
    else:
        previous = keys[max(0, index - 1)][1]
        following = keys[min(len(keys) - 1, index + 2)][1]
    current = keys[index][1]
    nxt = keys[index + 1][1]
    u = (t - keys[index][0]) / (keys[index + 1][0] - keys[index][0])
    return {name: _value(previous[name], current[name], nxt[name], following[name], u)
            for name in current}


def ready(head_yaw=0.0, chest_yaw=0.0):
    return pose(head_yaw=head_yaw, chest_yaw=chest_yaw)


def pre_snap():
    start = ready(head_yaw=-8, chest_yaw=-3)
    return [
        (0.0, start),
        (0.25, pose(pelvis=(.015, 0, -.103), chest_pitch=11, chest_yaw=0,
                    head_yaw=3, hand_R=(-.056, -.166, 1.245), hand_L=(.061, -.231, 1.234))),
        (0.50, pose(pelvis=(.008, 0, -.110), chest_pitch=13, chest_yaw=4,
                    head_yaw=12, hand_R=(-.052, -.172, 1.248), hand_L=(.062, -.235, 1.238))),
        (0.75, pose(pelvis=(.004, 0, -.104), chest_pitch=12, chest_yaw=1,
                    head_yaw=2, hand_R=(-.056, -.164, 1.244), hand_L=(.059, -.231, 1.234))),
        (1.0, start),
    ]


def receive_snap():
    return [
        (0.0, pose(pelvis=(.002, .012, -.108), chest_pitch=10, head_pitch=3,
                   hand_R=(-.08, -.34, 1.23), hand_L=(.08, -.34, 1.23))),
        (0.28, pose(pelvis=(.002, .012, -.112), chest_pitch=9, head_pitch=4,
                    hand_R=(-.075, -.33, 1.215), hand_L=(.075, -.33, 1.215))),
        (0.52, pose(pelvis=(0, .004, -.110), chest_pitch=13, head_pitch=7,
                    hand_R=(-.060, -.190, 1.240), hand_L=(.060, -.225, 1.235))),
        (0.72, pose(pelvis=(.008, 0, -.116), chest_pitch=14, head_pitch=5,
                    hand_R=(-.055, -.170, 1.245), hand_L=(.055, -.215, 1.235))),
        (1.0, pose(pelvis=(.012, 0, -.107), chest_pitch=11, head_pitch=1,
                   hand_R=(-.055, -.165, 1.242), hand_L=(.055, -.220, 1.232))),
    ]


def dropback():
    return [
        (0.0, ready()),
        (0.10, pose(pelvis=(.010, .018, -.102), chest_pitch=10, foot_R=(-.190, .100, .100, 12))),
        (0.24, pose(pelvis=(.005, .030, -.105), chest_pitch=9, foot_R=(-.190, .200, 0, 0))),
        (0.38, pose(pelvis=(0, .034, -.108), chest_pitch=8, foot_R=(-.190, .200, 0, 0),
                    foot_L=(.190, .080, .100, 12))),
        (0.52, pose(pelvis=(-.005, .040, -.108), chest_pitch=7, foot_R=(-.190, .200, 0, 0),
                    foot_L=(.190, .100, 0, 0))),
        (0.68, pose(pelvis=(-.008, .046, -.108), chest_pitch=7, foot_R=(-.190, .280, .100, 12),
                    foot_L=(.190, .100, 0, 0))),
        (0.84, pose(pelvis=(-.005, .050, -.108), chest_pitch=6, chest_yaw=-3, head_yaw=-4,
                    foot_R=(-.190, .300, 0, 0), foot_L=(.190, .100, 0, 0))),
        (1.0, pose(pelvis=(0, .050, -.110), chest_pitch=6, chest_yaw=-2, head_yaw=-2,
                   foot_R=(-.190, .300, 0, 0), foot_L=(.190, .100, 0, 0))),
    ]


def carry():
    start = pose(pelvis=(.012, 0, -.092), chest_pitch=17, chest_yaw=-6, head_yaw=2,
                 foot_L=(.190, -.220, 0, -8), foot_R=(-.190, .200, .060, 10),
                 hand_R=(-.210, -.090, 1.140), hand_L=(.200, .180, 1.160))
    return [
        (0.0, start),
        (0.25, pose(pelvis=(.016, 0, -.071), chest_pitch=15, chest_yaw=-2,
                    foot_L=(.190, -.020, .020, 0), foot_R=(-.190, -.040, .220, -12),
                    hand_R=(-.205, -.075, 1.160), hand_L=(.180, -.180, 1.280))),
        (0.50, pose(pelvis=(.012, 0, -.092), chest_pitch=17, chest_yaw=6, head_yaw=-2,
                    foot_R=(-.190, -.220, 0, -8), foot_L=(.190, .200, .060, 10),
                    hand_R=(-.210, -.090, 1.140), hand_L=(.180, -.300, 1.340))),
        (0.75, pose(pelvis=(.008, 0, -.071), chest_pitch=15, chest_yaw=2,
                    foot_R=(-.190, -.020, .020, 0), foot_L=(.190, -.040, .220, -12),
                    hand_R=(-.205, -.075, 1.160), hand_L=(.180, -.050, 1.220))),
        (1.0, start),
    ]


def throw():
    return [
        (0.0, ready()),
        (0.18, pose(pelvis=(-.020, .040, -.105), chest_pitch=6, chest_yaw=-24, pelvis_yaw=-6,
                    head_yaw=-8, foot_L=(.190, -.120, 0, 0), foot_R=(-.190, .120, 0, 0),
                    hand_R=(-.180, .160, 1.500), hand_L=(.120, -.280, 1.380))),
        (0.36, pose(pelvis=(-.030, .050, -.115), chest_pitch=8, chest_yaw=-30, pelvis_yaw=-8,
                    head_yaw=-5, foot_L=(.190, -.100, .040, -5), foot_R=(-.190, .120, 0, 0),
                    hand_R=(-.160, .200, 1.560), hand_L=(.160, -.240, 1.360))),
        (0.50, pose(pelvis=(-.010, 0, -.110), chest_pitch=12, chest_yaw=-5, pelvis_yaw=-2,
                    head_yaw=0, foot_L=(.190, -.180, .060, -8), foot_R=(-.190, .120, 0, 0),
                    hand_R=(-.130, .020, 1.650), hand_L=(.180, -.180, 1.250))),
        (0.62, pose(pelvis=(.020, -.050, -.110), chest_pitch=16, chest_yaw=20, pelvis_yaw=5,
                    head_pitch=3, foot_L=(.190, -.200, 0, 0), foot_R=(-.190, .100, 0, 0),
                    hand_R=(-.020, -.420, 1.600), hand_L=(.170, -.050, 1.160))),
        (0.74, pose(pelvis=(.030, -.040, -.120), chest_pitch=22, chest_yaw=30, pelvis_yaw=7,
                    head_pitch=6, foot_L=(.190, -.200, 0, 0), foot_R=(-.190, .120, 0, 0),
                    hand_R=(.080, -.360, 1.300), hand_L=(.160, .080, 1.080))),
        (1.0, pose(pelvis=(.015, 0, -.110), chest_pitch=14, chest_yaw=8,
                   foot_L=(.190, -.160, 0, 0), foot_R=(-.190, .100, 0, 0),
                   hand_R=(.060, -.260, 1.180), hand_L=(.120, -.120, 1.080))),
    ]


def catch_run():
    return [
        (0.0, pose(chest_pitch=10, head_pitch=-6,
                   hand_R=(-.120, -.320, 1.460), hand_L=(.120, -.320, 1.460))),
        (0.20, pose(pelvis=(.010, -.015, -.098), chest_pitch=6, head_pitch=-11,
                    foot_L=(.190, -.110, 0, 0), foot_R=(-.190, .100, 0, 0),
                    hand_R=(-.100, -.440, 1.550), hand_L=(.100, -.440, 1.550))),
        (0.36, pose(pelvis=(.008, 0, -.115), chest_pitch=13, head_pitch=-4,
                    foot_L=(.190, -.080, 0, 0), foot_R=(-.190, .080, 0, 0),
                    hand_R=(-.050, -.350, 1.430), hand_L=(.050, -.350, 1.430))),
        (0.52, pose(pelvis=(.010, .012, -.102), chest_pitch=18, chest_yaw=-4, head_pitch=2,
                    foot_L=(.190, -.180, .080, -8), foot_R=(-.190, .160, .040, 8),
                    hand_R=(-.200, -.100, 1.180), hand_L=(.080, -.200, 1.200))),
        (0.70, pose(pelvis=(.012, 0, -.090), chest_pitch=18, chest_yaw=6,
                    foot_R=(-.190, -.220, 0, -8), foot_L=(.190, .200, .100, 10),
                    hand_R=(-.210, -.090, 1.150), hand_L=(.180, -.300, 1.340))),
        (0.86, pose(pelvis=(.012, 0, -.090), chest_pitch=17, chest_yaw=-6,
                    foot_L=(.190, -.220, 0, -8), foot_R=(-.190, .200, .100, 10),
                    hand_R=(-.210, -.090, 1.150), hand_L=(.200, .180, 1.160))),
        (1.0, pose(pelvis=(.012, 0, -.094), chest_pitch=16, chest_yaw=-4,
                   foot_L=(.190, -.220, 0, -8), foot_R=(-.190, .200, .100, 10),
                   hand_R=(-.210, -.090, 1.150), hand_L=(.200, .180, 1.160))),
    ]


def catch_high():
    return [
        (0.0, pose(chest_pitch=8, head_pitch=-6,
                   hand_R=(-.140, -.280, 1.550), hand_L=(.140, -.280, 1.550))),
        (0.22, pose(pelvis=(0, 0, -.045), chest_pitch=0, head_pitch=-14,
                    hand_R=(-.090, -.190, 1.880), hand_L=(.090, -.190, 1.880))),
        (0.36, pose(pelvis=(0, 0, -.060), chest_pitch=-2, head_pitch=-10,
                    hand_R=(-.050, -.180, 1.810), hand_L=(.050, -.180, 1.810))),
        (0.55, pose(pelvis=(0, 0, -.100), chest_pitch=8, head_pitch=-2,
                    hand_R=(-.060, -.160, 1.520), hand_L=(.060, -.180, 1.520))),
        (0.75, pose(pelvis=(0, 0, -.108), chest_pitch=12,
                    hand_R=(-.055, -.165, 1.260), hand_L=(.055, -.220, 1.250))),
        (1.0, ready()),
    ]


def catch_low():
    return [
        (0.0, ready()),
        (0.20, pose(pelvis=(0, -.010, -.360), chest_pitch=42, head_pitch=16,
                    foot_L=(.220, -.080, 0, 0), foot_R=(-.220, .080, 0, 0),
                    hand_R=(-.100, -.320, .640), hand_L=(.100, -.320, .640))),
        (0.38, pose(pelvis=(0, -.005, -.375), chest_pitch=44, head_pitch=18,
                    foot_L=(.220, -.080, 0, 0), foot_R=(-.220, .080, 0, 0),
                    hand_R=(-.040, -.290, .630), hand_L=(.040, -.290, .630))),
        (0.58, pose(pelvis=(0, 0, -.240), chest_pitch=26, head_pitch=8,
                    foot_L=(.220, -.080, 0, 0), foot_R=(-.220, .080, 0, 0),
                    hand_R=(-.060, -.220, .950), hand_L=(.060, -.240, .950))),
        (0.78, pose(pelvis=(.006, 0, -.120), chest_pitch=14, head_pitch=2,
                    hand_R=(-.055, -.170, 1.250), hand_L=(.055, -.220, 1.240))),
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
    for step in range(frame_count + 1):
        frame = step + 1
        t = step / frame_count
        values = sample(keys, t, cyclic)
        maximum_error = max(maximum_error, apply_pose(rig, boot_vertices, values))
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
