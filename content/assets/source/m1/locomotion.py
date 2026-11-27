"""Author and bake in-place practice gaits on the M1 rig at 60 FPS."""

from math import cos, pi, radians, sin, sqrt, tau

import bpy
from mathutils import Quaternion, Vector


SIDES = (("L", 1), ("R", -1))
# Frames at 30 Hz, speed in m/s, stance fraction, swing lift, pelvis drop, torso pitch, arm swing.
GAITS = {
    "Walk": (30, 1.6, .60, .09, .063, 3, 23),
    "Jog": (24, 3.4, .40, .21, .090, 10, 32),
    "Run": (22, 4.8, .30, .31, .120, 16, 46),
    "Sprint": (20, 6.8, .22, .43, .130, 23, 61),
    "StrafeLeft": (24, 3.0, .55, .13, .159, 13, 12),
    "StrafeRight": (24, 3.0, .55, .13, .159, 13, 12),
    "Backpedal": (24, 2.7, .55, .15, .134, 15, 18),
}
TRANSITIONS = {"Brake": (21, 4.0), "CutLeft": (18, 4.5), "CutRight": (18, 4.5)}
STRAFE_CONTACT_SPEED = 1.65


def ease(value):
    value = min(1, max(0, value))
    return value * value * (3 - 2 * value)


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


def body_pose(rig, shift, lean, twist, bank=0):
    pelvis = rig.pose.bones["Pelvis"]
    pelvis.location = pelvis.bone.matrix_local.to_quaternion().inverted() @ Vector(shift)
    world_rotation(rig, "Pelvis", yaw(-twist * .45))
    world_rotation(rig, "Chest", Quaternion((0, 1, 0), radians(bank)) @ pitch(lean) @ yaw(twist))
    world_rotation(rig, "Head", pitch(lean * .20) @ yaw(twist * .35))


def arms(rig, side, sign, swing, bend, spread):
    upper = Quaternion((0, 1, 0), radians(-sign * spread)) @ pitch(swing)
    world_rotation(rig, f"UpperArm.{side}", upper)
    world_rotation(rig, f"Forearm.{side}", upper @ pitch(-bend))


def boot(boot_vertices, side, x, forward, lift, angle):
    rotation = pitch(angle)
    points = boot_vertices[side]
    sole = min((rotation @ point).z for point in points)
    return side, Vector((x, -forward, lift - sole)), rotation


def plant_feet(rig, targets):
    # Keep a little knee flex at the longest reach, including heel and toe contact frames.
    trim = 0
    for side, target, _ in targets:
        thigh = rig.pose.bones[f"Thigh.{side}"]
        shin = rig.pose.bones[f"Shin.{side}"]
        difference = thigh.head - target
        reach = .992 * (thigh.bone.length + shin.bone.length)
        vertical = sqrt(max(0, reach ** 2 - difference.x ** 2 - difference.y ** 2))
        required = difference.z - vertical
        # Soften the crossover when the other leg takes over the reach constraint.
        crossover = max(0, .025 - abs(trim - required))
        trim = max(trim, required) + crossover * crossover / .100
    pelvis = rig.pose.bones["Pelvis"]
    pelvis.location -= pelvis.bone.matrix_local.to_quaternion().inverted() @ Vector((0, 0, trim))
    bpy.context.view_layer.update()
    for side, target, rotation in targets:
        leg(rig, side, target, rotation)


def cyclic(rig, boot_vertices, name, t):
    frames, speed, stance, lift, drop, lean, swing = GAITS[name]
    lateral = name.startswith("Strafe")
    reverse = name == "Backpedal"
    travel = (-1 if name == "StrafeRight" or reverse else 1)
    wave = cos(tau * t)
    bounce = .027 if name in ("Run", "Sprint") else .015
    body_pose(rig, (.016 * wave, 0, -drop - bounce * cos(2 * tau * t)),
              lean + 2 * sin(2 * tau * t), (5 if lateral else 10) * wave,
              -travel * 8 if lateral else 0)
    distance = speed * frames / 30 * stance
    feet = []
    for side, s in SIDES:
        phase = (t + (0 if s == 1 else .5)) % 1
        if phase < stance:
            stride = distance * (.5 - phase / stance)
            height = 0
            roll = -13 * (1 - ease(phase / (.19 * stance))) + 26 * ease((phase / stance - .73) / .27)
        else:
            recovery = (phase - stance) / (1 - stance)
            stride = distance * (ease(recovery) - .5)
            # The swing starts and ends with the ground-relative stance velocity.
            # Keep the small lead/trail motion local to the ends of the swing.
            edge = .12
            swing_tangent = distance * (1 - stance) / stance
            lead = 1 - recovery
            if recovery < edge:
                stride -= swing_tangent * recovery * (1 - recovery / edge) ** 2
            elif lead < edge:
                stride += swing_tangent * lead * (1 - lead / edge) ** 2
            height = lift * sin(pi * recovery) ** 1.4
            roll = 26 * (1 - ease(recovery / .48)) - 13 * ease((recovery - .62) / .38)
        if lateral:
            # Place the feet wider for the lateral plant and preserve separation through the shuffle.
            x = .41 * s + travel * stride * (STRAFE_CONTACT_SPEED / speed)
            feet.append(boot(boot_vertices, side, x, .075 * s, height, roll * .26))
        else:
            feet.append(boot(boot_vertices, side, .149 * s, travel * stride, height, travel * roll))
        arm_phase = cos(tau * (phase - .035))
        elbow = (33 if name == "Walk" else 68) + 17 * arm_phase
        arms(rig, side, s, swing * arm_phase + (1 if name == "Walk" else 12),
             elbow, 6 if lateral else -4)
    plant_feet(rig, feet)


def idle(rig, boot_vertices, t):
    breath = sin(tau * t)
    body_pose(rig, (.013 * breath, 0, -.106 + .009 * breath), 12 + 1.5 * breath, 2 * breath)
    feet = []
    for side, s in SIDES:
        feet.append(boot(boot_vertices, side, s * .195, .064 * s, 0, 0))
        arms(rig, side, s, -13 + 4 * s + 2 * breath, 44, 0)
    plant_feet(rig, feet)


def transition(rig, boot_vertices, name, t):
    cut = name != "Brake"
    lead = -1 if name == "CutRight" else 1
    settle = ease((t - .48) / .52)
    load = sin(pi * ease(t))
    lateral = lead * .17 * load if cut else 0
    body_pose(rig, (lateral, .06 * load, -.112 - .105 * load),
              12 - (8 if cut else 21) * load, lead * 18 * load if cut else 5 * load,
              lead * -19 * load if cut else 0)
    feet = []
    for side, s in SIDES:
        planted = s == lead
        if planted:
            advance = ease(t / .27)
            forward = .12 + .48 * advance - .54 * settle
            width = .195 + (.19 if cut else .034) * advance * (1 - settle)
            lift = .09 * sin(pi * advance) + .09 * sin(pi * settle)
            roll = -16 * sin(pi * advance)
        else:
            catch_up = ease((t - .34) / .52)
            forward = -.32 + .25 * catch_up
            width = .195
            lift = .16 * sin(pi * catch_up)
            roll = 18 * (1 - catch_up)
        feet.append(boot(boot_vertices, side, s * width, forward, lift, roll))
        arms(rig, side, s, -13 + 4 * s + (34 if planted else -22) * load, 44 + 15 * load, 16 * load)
    plant_feet(rig, feet)


def animate(rig):
    # Ground the lowest rotated point of each actual cleat, including its molded studs.
    boot_vertices = {side: [] for side, _ in SIDES}
    for child in rig.children:
        for side, _ in SIDES:
            name = f"Foot.{side}"
            if child.vertex_groups.get(name):
                ankle = rig.data.bones[name].head_local
                boot_vertices[side].extend(v.co - ankle for v in child.data.vertices)

    rig.animation_data_create()
    poses = list(rig.pose.bones)
    for bone in poses:
        bone.rotation_mode = "QUATERNION"
    for name, frame_count in [("Idle", 60), *((name, row[0]) for name, row in GAITS.items()),
                              *((name, row[0]) for name, row in TRANSITIONS.items())]:
        frame_count *= 2
        action = bpy.data.actions.new(name)
        action.use_fake_user = True
        action.use_cyclic = name not in TRANSITIONS
        rig.animation_data.action = action
        previous = {}
        for step in range(frame_count + 1):
            frame = step + 1
            t = step / frame_count
            if name == "Idle":
                idle(rig, boot_vertices, t)
            elif name in GAITS:
                cyclic(rig, boot_vertices, name, t)
            else:
                transition(rig, boot_vertices, name, t)
            for bone in poses:
                if "Socket" in bone.name:
                    continue
                rotation = bone.rotation_quaternion.copy()
                if bone.name in previous:
                    rotation.make_compatible(previous[bone.name])
                bone.rotation_quaternion = rotation
                previous[bone.name] = rotation
                bone.keyframe_insert(data_path="rotation_quaternion", frame=frame, group=bone.name)
                if bone.name in ("Root", "Pelvis"):
                    bone.keyframe_insert(data_path="location", frame=frame, group=bone.name)
        for channel_bag in action.layers[0].strips[0].channelbags:
            for curve in channel_bag.fcurves:
                for key in curve.keyframe_points:
                    key.interpolation = "LINEAR"
    rig.animation_data.action = bpy.data.actions["Idle"]
    bpy.context.scene.frame_set(1)
