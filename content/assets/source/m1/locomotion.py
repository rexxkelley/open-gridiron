"""Author and bake in-place practice gaits on the M1 rig at 60 FPS."""

from math import cos, pi, radians, sin, sqrt, tau

import bpy
from mathutils import Quaternion, Vector


SIDES = (("L", 1), ("R", -1))
# Frames at 30 Hz, speed in m/s, stance fraction, swing lift, pelvis drop, torso pitch, arm swing.
GAITS = {
    "Walk": (30, 1.6, .60, .10, .064, 4, 24),
    "Jog": (24, 3.4, .40, .24, .098, 12, 40),
    "Run": (22, 4.8, .30, .35, .132, 18, 54),
    "Sprint": (20, 6.8, .22, .48, .148, 26, 68),
    "StrafeLeft": (24, 3.0, .55, .15, .210, 20, 14),
    "StrafeRight": (24, 3.0, .55, .15, .210, 20, 14),
    "Backpedal": (24, 2.7, .55, .18, .195, 24, 26),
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


def body_pose(rig, shift, lean, twist, bank=0, pelvis_bank=0, head_pitch_scale=.25):
    pelvis = rig.pose.bones["Pelvis"]
    pelvis.location = pelvis.bone.matrix_local.to_quaternion().inverted() @ Vector(shift)
    world_rotation(rig, "Pelvis",
                   Quaternion((0, 1, 0), radians(pelvis_bank)) @ yaw(-twist * .52))
    world_rotation(rig, "Chest", Quaternion((0, 1, 0), radians(bank)) @ pitch(lean) @ yaw(twist))
    # Keep eyes level and locked downfield while the shoulders drive and counter-rotate.
    world_rotation(rig, "Head", pitch(lean * head_pitch_scale) @ yaw(twist * .22))


def arms(rig, side, sign, swing, bend, spread, inward_yaw=0):
    upper = Quaternion((0, 1, 0), radians(-sign * spread)) @ pitch(swing)
    world_rotation(rig, f"UpperArm.{side}", upper)
    fore = upper @ yaw(-sign * inward_yaw) @ pitch(-bend)
    world_rotation(rig, f"Forearm.{side}", fore)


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
    quad = sin(tau * t)
    if name == "Sprint":
        bounce, twist_amp, hip_roll, chest_bank = .034, 17, 5.2, -3.5 * wave
    elif name == "Run":
        bounce, twist_amp, hip_roll, chest_bank = .029, 13, 4.0, -2.5 * wave
    elif name == "Jog":
        bounce, twist_amp, hip_roll, chest_bank = .020, 9, 2.5, -1.5 * wave
    elif lateral:
        bounce, twist_amp, hip_roll, chest_bank = .018, 6, 3.0, -travel * 11
    elif reverse:
        bounce, twist_amp, hip_roll, chest_bank = .016, 11, 3.0, -1.8 * wave
    else:
        bounce, twist_amp, hip_roll, chest_bank = .013, 6, 2.0, -1.0 * wave

    lat_sway = (.024 if name in ("Run", "Sprint") else .018) * wave
    head_scale = .10 if (reverse or lateral) else (.16 if name in ("Run", "Sprint") else .22)
    body_pose(rig, (lat_sway, 0, -drop - bounce * cos(2 * tau * t)),
              lean + (3.2 if name in ("Run", "Sprint") else 2.0) * sin(2 * tau * t),
              twist_amp * wave,
              chest_bank,
              pelvis_bank=hip_roll * quad,
              head_pitch_scale=head_scale)
    distance = speed * frames / 30 * stance
    feet = []
    for side, s in SIDES:
        phase = (t + (0 if s == 1 else .5)) % 1
        if phase < stance:
            stride = distance * (.5 - phase / stance)
            height = 0
            heel_angle = -16 if name in ("Run", "Sprint") else -13
            toe_angle = 34 if name == "Sprint" else (30 if name == "Run" else 24)
            roll = heel_angle * (1 - ease(phase / (.19 * stance))) + toe_angle * ease((phase / stance - .70) / .30)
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
            height = lift * sin(pi * recovery) ** 1.32
            heel_angle = -16 if name in ("Run", "Sprint") else -13
            toe_angle = 34 if name == "Sprint" else (30 if name == "Run" else 24)
            roll = toe_angle * (1 - ease(recovery / .46)) + heel_angle * ease((recovery - .60) / .40)
        if lateral:
            # Wide athletic shuffle base with clear knee bend and separation.
            x = .43 * s + travel * stride * (STRAFE_CONTACT_SPEED / speed)
            feet.append(boot(boot_vertices, side, x, .085 * s, height, roll * .24))
        else:
            stance_w = .165 if reverse else .148
            feet.append(boot(boot_vertices, side, stance_w * s, travel * stride, height, travel * roll))
        arm_phase = cos(tau * (phase - .04))
        if lateral:
            # Coiled athletic defensive ready hands during lateral shuffle.
            arms(rig, side, s, -28 + swing * arm_phase, 88 - 8 * arm_phase, 18, inward_yaw=14)
        elif reverse:
            # Compact DB backpedal pump biased forward to keep weight over toes.
            arms(rig, side, s, -18 + swing * arm_phase, 94 - 12 * arm_phase, 11, inward_yaw=12)
        elif name == "Walk":
            arms(rig, side, s, swing * arm_phase + 2, 24 - 10 * arm_phase, 7, inward_yaw=6)
        else:
            # Cheek-to-hip sprinter pump: elbow tighter driving forward, opens slightly driving back.
            fwd_drive = max(0.0, -arm_phase)
            # The elbow holds near 90 degrees through the front so the hand rises to the chest, not the
            # facemask, and opens on the back drive as the hand passes the hip.
            elbow = (84 if name == "Jog" else 88) + 6 * fwd_drive - 22 * max(0.0, arm_phase)
            spread = 10 + 3 * fwd_drive
            inward = (9 if name == "Sprint" else 8) * fwd_drive + 4
            # The forward drive is shorter than the back drive; with the torso lean a full forward swing
            # would lift the hand into the facemask.
            reach = .66 if arm_phase < 0 else 1.0
            arms(rig, side, s, swing * arm_phase * reach - 6, elbow, spread, inward_yaw=inward)
    plant_feet(rig, feet)


def idle(rig, boot_vertices, t):
    breath = sin(tau * t)
    shift = sin(tau * t + .7)
    body_pose(rig, (.018 * shift, 0, -.124 + .011 * breath),
              14 + 1.8 * breath, 3.2 * shift, bank=1.4 * shift, pelvis_bank=-1.2 * shift,
              head_pitch_scale=.18)
    feet = []
    for side, s in SIDES:
        feet.append(boot(boot_vertices, side, s * .215, .072 * s, 0, 0))
        arms(rig, side, s, -16 + 3 * s + 2.5 * breath, 52 - 3 * breath, 10, inward_yaw=10)
    plant_feet(rig, feet)


def transition(rig, boot_vertices, name, t):
    cut = name != "Brake"
    lead = -1 if name == "CutRight" else 1
    settle = ease((t - .48) / .52)
    load = sin(pi * ease(t))
    lateral = lead * .22 * load if cut else 0
    body_pose(rig, (lateral, .08 * load, -.130 - .145 * load),
              14 - (6 if cut else 24) * load, lead * 26 * load if cut else 7 * load,
              lead * -24 * load if cut else 0,
              pelvis_bank=lead * -10 * load if cut else 0,
              head_pitch_scale=.16)
    feet = []
    for side, s in SIDES:
        planted = s == lead
        if planted:
            advance = ease(t / .27)
            forward = .14 + .52 * advance - .58 * settle
            width = .210 + (.24 if cut else .050) * advance * (1 - settle)
            lift = .10 * sin(pi * advance) + .10 * sin(pi * settle)
            roll = -20 * sin(pi * advance)
        else:
            catch_up = ease((t - .34) / .52)
            forward = -.36 + .28 * catch_up
            width = .205
            lift = .20 * sin(pi * catch_up)
            roll = 22 * (1 - catch_up)
        feet.append(boot(boot_vertices, side, s * width, forward, lift, roll))
        arm_swing = -14 + 4 * s + (46 if planted else -38) * load
        arms(rig, side, s, arm_swing, 66 + 24 * load, 18 * load + 9, inward_yaw=12 * (1 - load))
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
