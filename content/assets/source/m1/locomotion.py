"""Author and bake in-place practice gaits on the M1 rig at 60 FPS."""

from math import cos, pi, radians, sin, sqrt, tau

import bpy
from mathutils import Quaternion, Vector


SIDES = (("L", 1), ("R", -1))
# Frames at 30 Hz, speed in m/s, stance fraction, swing lift, pelvis drop, torso pitch, arm swing.
# Walk, Jog, Run and Sprint take their pose from FORWARD; the last four columns drive the other gaits.
GAITS = {
    "Walk": (28, 1.5, .58, .07, .028, 3, 17),
    "Jog": (22, 3.4, .36, .30, .068, 8, 30),
    "Run": (21, 4.8, .28, .42, .074, 12, 38),
    "Sprint": (19, 6.8, .22, .54, .078, 16, 50),
    "StrafeLeft": (24, 3.0, .55, .15, .210, 20, 14),
    "StrafeRight": (24, 3.0, .55, .15, .210, 20, 14),
    "Backpedal": (24, 2.7, .55, .18, .195, 24, 26),
}
# Forward gait style, in metres and degrees, from human gait measurements scaled to the athlete rig.
#   lead: share of the ground contact that lies ahead of the hip at touchdown.
#   bob: vertical pelvis oscillation; walking peaks at mid-stance and running bottoms out there.
#   heel/knee: sole clearance at heel recovery and as the knee drives under the hip.
#   strike/flat/push: foot pitch at touchdown, through mid-stance and at toe-off (positive is toes down).
#   heel_off: share of stance at which the heel lifts. twist: pelvis and chest counter-rotation.
#   arm: shoulder swing forward/back relative to the chest. elbow: flexion with the arm forward/back.
#   spread: arm abduction from the A-pose (negative brings the arm in). palm: forearm roll toward the body.
#   cross: forearm turn toward the sternum at the front of the swing.
FORWARD = {
    "Walk": dict(lead=.45, bob=.019, heel=.075, knee=.045, strike=-15, flat=0, push=26, heel_off=.52,
                 width=.116, sway=.020, pelvis_twist=5, chest_twist=6, hip_roll=4.0, rock=1.0,
                 arm=(14, 18), elbow=(30, 14), spread=-19, palm=10, cross=6, recovery=(.30, .56, .86)),
    "Jog": dict(lead=.40, bob=.028, heel=.27, knee=.17, strike=-6, flat=0, push=30, heel_off=.44,
                 width=.117, sway=.014, pelvis_twist=8, chest_twist=11, hip_roll=4.0, rock=1.4,
                arm=(22, 34), elbow=(98, 80), spread=-15, palm=-28, cross=30, recovery=(.36, .64, .87)),
    "Run": dict(lead=.37, bob=.030, heel=.38, knee=.25, strike=0, flat=0, push=34, heel_off=.38,
                 width=.119, sway=.012, pelvis_twist=10, chest_twist=13, hip_roll=4.5, rock=1.6,
                arm=(26, 40), elbow=(102, 76), spread=-15, palm=-30, cross=34, recovery=(.36, .64, .87)),
    "Sprint": dict(lead=.33, bob=.024, heel=.46, knee=.32, strike=9, flat=4, push=40, heel_off=.26,
                   width=.125, sway=.010, pelvis_twist=12, chest_twist=15, hip_roll=5.0, rock=2.0,
                   arm=(36, 50), elbow=(112, 70), spread=-13, palm=-30, cross=36, recovery=(.34, .62, .86)),
}
TRANSITIONS = {"Brake": (21, 4.0), "CutLeft": (18, 4.5), "CutRight": (18, 4.5)}
STRAFE_CONTACT_SPEED = 1.30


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
    return trim


def spline(keys, x, start_slope=None, end_slope=None):
    """Evaluate C1 cubic Hermite segments through (x, value) keys with Catmull-Rom interior slopes."""
    last = len(keys) - 1

    def slope(index):
        if index == 0 and start_slope is not None:
            return start_slope
        if index == last and end_slope is not None:
            return end_slope
        before, after = keys[max(0, index - 1)], keys[min(last, index + 1)]
        return (after[1] - before[1]) / (after[0] - before[0])

    index = next((i for i in range(last) if x <= keys[i + 1][0]), last - 1)
    (x0, y0), (x1, y1) = keys[index], keys[index + 1]
    width = x1 - x0
    u = min(1, max(0, (x - x0) / width))
    return ((2 * u ** 3 - 3 * u ** 2 + 1) * y0 + (u ** 3 - 2 * u ** 2 + u) * width * slope(index) +
            (-2 * u ** 3 + 3 * u ** 2) * y1 + (u ** 3 - u ** 2) * width * slope(index + 1))


def sole_pivots(points):
    """Return the heel and toe contact points of a boot, relative to its ankle in the flat pose."""
    floor = min(point.z for point in points)
    sole = [point for point in points if point.z < floor + .006]
    # -Y is forward: the heel has the largest Y and the toe the smallest.
    return max(sole, key=lambda point: point.y), min(sole, key=lambda point: point.y), -floor


def rolled_ankle(boot_vertices, side, flat_forward, angle):
    """Return the ankle's forward offset and height for a planted boot rolling over its heel or toe.

    flat_forward is where the ankle of the flat boot would be. The contact point stays fixed on the ground,
    so a heel strike or push-off does not drag the cleat.
    """
    heel, toe, ankle_height = sole_pivots(boot_vertices[side])
    pivot = heel if angle < 0 else toe
    rotation = pitch(angle)
    ankle = Vector((0, -flat_forward, ankle_height)) + pivot - rotation @ pivot
    lowest = min((rotation @ point).z for point in boot_vertices[side]) + ankle.z
    # Ground the lowest stud exactly; the pivot can sit a few millimetres above it.
    return -ankle.y, ankle.z - lowest, rotation


def stance_roll(style, s):
    """Foot pitch through stance: strike, settle, heel rise and push-off."""
    settle = ease(s / .22)
    rise = max(0, (s - style["heel_off"]) / (1 - style["heel_off"]))
    return style["strike"] + (style["flat"] - style["strike"]) * settle + \
        (style["push"] - style["flat"]) * (1 - cos(pi * rise / 2))


def forward_gait(rig, boot_vertices, name, t):
    """Walk, Jog, Run and Sprint: an inverted-pendulum walk and a spring-mass run with heel recovery."""
    frames, speed, duty, _, drop, lean, _ = GAITS[name]
    style = FORWARD[name]
    walking = name == "Walk"
    period = frames / 30
    contact = speed * period * duty
    lead = style["lead"] * contact

    def stance(s):
        return rolled_ankle(boot_vertices, "L", lead - contact * s, stance_roll(style, s))

    # Match the swing ends to the planted foot's motion so lift-off and touchdown carry their velocity.
    delta = 1e-3
    toe_off, toe_off_height, _ = stance(1)
    touchdown, touchdown_height, _ = stance(0)
    scale = (1 - duty) / duty / delta
    off_slope = (toe_off - stance(1 - delta)[0]) * scale
    off_rise = (toe_off_height - stance(1 - delta)[1]) * scale
    down_slope = (stance(delta)[0] - touchdown) * scale
    heel_at, knee_at, reach_at = style["recovery"]
    if walking:
        y_keys = [(0, toe_off), (heel_at, toe_off * .45), (knee_at, .10), (reach_at, touchdown + .03),
                  (1, touchdown)]
        lift_keys = [(0, 0), (heel_at, style["heel"]), (knee_at, style["knee"]), (reach_at, .03), (1, 0)]
        roll_keys = [(0, style["push"]), (.22, style["push"] + 6), (knee_at, 0), (reach_at, style["strike"]),
                     (1, style["strike"])]
    else:
        y_keys = [(0, toe_off), (heel_at * .45, toe_off - .05 * contact), (heel_at, toe_off * .55),
                  (knee_at, .07), (reach_at, touchdown + .06), (1, touchdown)]
        lift_keys = [(0, 0), (heel_at * .5, style["heel"] * .62), (heel_at, style["heel"]),
                     (knee_at, style["knee"]), (reach_at, .10), (1, 0)]
        roll_keys = [(0, style["push"]), (heel_at * .6, style["push"] + 14), (knee_at, 8),
                     (reach_at, style["strike"] - 4), (1, style["strike"])]

    # Pelvis: walking vaults over the stance leg, running compresses into it; sway follows the stance foot.
    support = cos(tau * (t - duty / 2))
    bounce = cos(2 * tau * (t - duty / 2)) * (1 if walking else -1)
    shift = (style["sway"] * support, 0, -drop + style["bob"] * bounce)
    pelvis_twist = -style["pelvis_twist"] * cos(tau * t)
    chest_twist = style["chest_twist"] * cos(tau * (t - .03))
    pelvis_bank = -style["hip_roll"] * support
    pelvis = rig.pose.bones["Pelvis"]
    pelvis.location = pelvis.bone.matrix_local.to_quaternion().inverted() @ Vector(shift)
    # The pelvis tips forward with the trunk so the lean reads through the hips, not just the shoulders.
    world_rotation(rig, "Pelvis", Quaternion((0, 1, 0), radians(pelvis_bank)) @ pitch(lean * .55) @
                   yaw(pelvis_twist))
    chest = (Quaternion((0, 1, 0), radians(-.45 * pelvis_bank)) @
             pitch(lean + style["rock"] * -bounce) @ yaw(chest_twist))
    world_rotation(rig, "Chest", chest)
    # Keep the eyes level and downfield while the shoulders turn underneath the helmet.
    world_rotation(rig, "Head", pitch(lean * .12) @ yaw(chest_twist * .15))

    feet = []
    for side, s in SIDES:
        phase = (t + (0 if s == 1 else .5)) % 1
        if phase < duty:
            forward, height, rotation = rolled_ankle(boot_vertices, side, lead - contact * phase / duty,
                                                     stance_roll(style, phase / duty))
            target = Vector((style["width"] * s, -forward, height))
        else:
            r = (phase - duty) / (1 - duty)
            forward = spline(y_keys, r, off_slope, down_slope)
            lift = max(0, spline(lift_keys, r, off_rise if walking else None, None))
            # Carry the swing foot slightly wide so it clears the planted leg.
            width = style["width"] + .022 * sin(pi * r)
            _, position, rotation = boot(boot_vertices, side, width * s, forward,
                                         lift, spline(roll_keys, r))
            target = position
        feet.append((side, target, rotation))

        # The arm swings with the opposite leg and lags it slightly.
        swing_phase = cos(tau * (phase - .035))
        forward_reach, back_reach = style["arm"]
        swing = (back_reach - forward_reach) / 2 + (back_reach + forward_reach) / 2 * swing_phase
        front_bend, back_bend = style["elbow"]
        bend = (front_bend + back_bend) / 2 + (back_bend - front_bend) / 2 * swing_phase
        # The forearm crosses toward the sternum as it drives forward and opens beside the hip behind.
        cross = style["cross"] * (1 - swing_phase) / 2
        athletic_arm(rig, side, s, chest, swing, bend, style["spread"], style["palm"], cross)
    return plant_feet(rig, feet)


def athletic_arm(rig, side, sign, chest, swing, bend, spread, palm, cross=0):
    """Swing an arm in the chest frame and roll the forearm so the palm faces the body."""
    upper = chest @ Quaternion((0, 1, 0), radians(-sign * spread)) @ pitch(swing)
    world_rotation(rig, f"UpperArm.{side}", upper)
    rest = rig.pose.bones[f"Forearm.{side}"].bone.matrix_local.to_quaternion()
    roll = rest @ Quaternion((0, 1, 0), radians(sign * palm)) @ rest.inverted()
    world_rotation(rig, f"Forearm.{side}", upper @ yaw(-sign * cross) @ pitch(-bend) @ roll)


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
            x = .348 * s + travel * stride * (STRAFE_CONTACT_SPEED / speed)
            feet.append(boot(boot_vertices, side, x, .085 * s, height, roll * .24))
        else:
            stance_w = .165 if reverse else .148
            feet.append(boot(boot_vertices, side, stance_w * s, travel * stride, height, travel * roll))
        arm_phase = cos(tau * (phase - .04))
        if lateral:
            # Coiled athletic defensive ready hands during lateral shuffle.
            arms(rig, side, s, -17 + .55 * swing * arm_phase, 70 - 7 * arm_phase, -6, inward_yaw=9)
        elif reverse:
            # Compact DB backpedal pump biased forward to keep weight over toes.
            arms(rig, side, s, -12 + .68 * swing * arm_phase, 82 - 10 * arm_phase, -7, inward_yaw=9)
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
        arms(rig, side, s, -10 + 2 * s + 2.5 * breath, 40 - 3 * breath, -13, inward_yaw=8)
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
        # Keep the hands below the face while the feet absorb the stop or change direction.
        arm_swing = -12 + 3 * s + (25 if planted else -22) * load
        arms(rig, side, s, arm_swing, 52 + 18 * load, -9 + 14 * load, inward_yaw=10)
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
        trims = []
        for step in range(frame_count + 1):
            frame = step + 1
            t = step / frame_count
            if name == "Idle":
                idle(rig, boot_vertices, t)
            elif name in FORWARD:
                trims.append(forward_gait(rig, boot_vertices, name, t))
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
        if trims:
            print(f"OG_GAIT {name}: reach trim max {max(trims) * 1000:.1f} mm, mean "
                  f"{sum(trims) / len(trims) * 1000:.1f} mm")
        for channel_bag in action.layers[0].strips[0].channelbags:
            for curve in channel_bag.fcurves:
                for key in curve.keyframe_points:
                    key.interpolation = "LINEAR"
    rig.animation_data.action = bpy.data.actions["Idle"]
    bpy.context.scene.frame_set(1)
