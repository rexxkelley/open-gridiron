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
from action_curves import sample, smooth_band
from action_limbs import (HIP_ROLL_LIMIT, KNEE_CLEARANCE, KNEE_LOOKAHEAD, SHOULDER_ROLL_LIMIT, arm_rotations,
                          clear_turf, hinge_rotations, neutral_bend, roll_plane, steady_pole, track_direction)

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
    "turn": 0.0,
    "foot_L": (0.195, -0.064, 0.0, 0.0),
    "foot_R": (-0.195, 0.064, 0.0, 0.0),
    "foot_yaw": (0.0, 0.0),
    "hand_L": (0.058, -0.228, 1.232),
    "hand_R": (-0.058, -0.162, 1.242),
    "elbows": ((.38, -.12, -.92), (-.38, -.12, -.92)),
    "palms": ((-.84, -.30, -.45), (.85, -.29, -.43)),
    "right_tuck": 0.0,
    # Knees bend toward this armature-space direction, within the hip's
    # rotation range.  Upright poses bend forward; prone poses point the knees
    # at the turf the way the pelvis faces, and supine poses lift them.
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
    "TackleDrive": {
        "frames": 48, "loop": False,
        "phases": {"Engage": 7, "Impact": 16, "Settle": 40},
        "speed": 1.0, "blend_in": 0.08, "blend_out": 0.15,
    },
    "TackleMiss": {
        "frames": 34, "loop": False,
        "phases": {"Reach": 11, "Recover": 26},
        "speed": 1.0, "blend_in": 0.06, "blend_out": 0.12,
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
    "CarrierJukeLeft": {
        "frames": 24, "loop": False,
        "phases": {"Plant": 9, "Cut": 15},
    },
    "CarrierJukeRight": {
        "frames": 24, "loop": False,
        "phases": {"Plant": 9, "Cut": 15},
    },
    "CarrierSpinLeft": {
        "frames": 30, "loop": False,
        "phases": {"Pivot": 7, "Back": 16, "Exit": 27},
    },
    "CarrierSpinRight": {
        "frames": 30, "loop": False,
        "phases": {"Pivot": 7, "Back": 16, "Exit": 27},
    },
    "CarrierStiffArm": {
        "frames": 36, "loop": False,
        "phases": {"Extend": 12, "Retract": 28},
    },
    "CarrierTruck": {
        "frames": 27, "loop": False,
        "phases": {"LowerPads": 9, "Drive": 15},
    },
    "CarrierDive": {
        "frames": 34, "loop": False,
        "phases": {"Launch": 10, "Reach": 17, "Land": 22, "Settle": 35},
    },
    "CarrierSlide": {
        "frames": 30, "loop": False,
        "phases": {"Drop": 8, "HeelDown": 17, "Settle": 31},
    },
    "CarrierSlideDown": {
        "frames": 60, "loop": True,
        "phases": {"Settle": 1},
    },
    # Pre-snap stances by position; the quarterback keeps the M2 PreSnap clip.
    "WRStance": {"frames": 120, "loop": True, "phases": {"Set": 1}},
    "RBStance": {"frames": 144, "loop": True, "phases": {"Set": 1}},
    "TEStance": {"frames": 120, "loop": True, "phases": {"Set": 1}},
    "LBStance": {"frames": 108, "loop": True, "phases": {"Set": 1}},
    "DBStance": {"frames": 96, "loop": True, "phases": {"Set": 1}},
    "SafetyStance": {"frames": 180, "loop": True, "phases": {"Set": 1}},
    # Special teams.  HolderPlace and LongSnap run on the live place-kick clock: snap in the holder's
    # hands at 20 ticks and the ball down at 30 ticks (60 Hz), so a frame here is a simulation tick.
    "KickerReady": {"frames": 150, "loop": True, "phases": {"Set": 1}},
    "PunterReady": {"frames": 120, "loop": True, "phases": {"Set": 1}},
    "HolderKneel": {"frames": 120, "loop": True, "phases": {"Set": 1}},
    "HolderPlace": {"frames": 84, "loop": False, "phases": {"Catch": 21, "Down": 31, "Strike": 79}},
    "SnapperStance": {"frames": 120, "loop": True, "phases": {"Set": 1}},
    "LongSnap": {"frames": 42, "loop": False, "phases": {"Release": 11, "Up": 31}},
    # Dead-ball reactions after a score.
    "CelebrateScore": {"frames": 138, "loop": False, "phases": {"Leap": 26, "Land": 60, "Flex": 95}},
    "CelebrateTeam": {"frames": 108, "loop": False, "phases": {"Hop": 29, "Pump": 70}},
    "Dejected": {"frames": 180, "loop": True, "phases": {"Set": 1}},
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


def leg(rig, side, target, foot_delta, pole, toe_yaw, history):
    names = [f"{part}.{side}" for part in ("Thigh", "Shin", "Foot")]
    thigh, shin, foot = (rig.pose.bones[name] for name in names)
    hip = thigh.head.copy()
    upper, lower = thigh.bone.length, shin.bone.length
    direction = target - hip
    length = min(upper + lower - .0001, direction.length)
    direction.normalize()
    along = (upper * upper - lower * lower + length * length) / (2 * length)
    # The knee points along the pole turned with the toes, within the hip's rotation range.  A knee pointed
    # at the turf rolls aside rather than sinking through it: the rolled target eases in like any other, and
    # the clearance holds as a hard limit only where that easing falls behind.
    neutral = neutral_bend(rig, names[0], names[1], "Pelvis", direction)
    height = sqrt(max(0, upper * upper - along * along))
    target = roll_plane(direction, yaw(toe_yaw) @ Vector(pole), neutral, None, 0, HIP_ROLL_LIMIT)
    target = clear_turf(hip, direction, along, height, target, neutral, HIP_ROLL_LIMIT,
                        KNEE_CLEARANCE + KNEE_LOOKAHEAD)
    bend = roll_plane(direction, target, neutral, history.get("knee"), radians(600 / FPS), HIP_ROLL_LIMIT)
    bend = clear_turf(hip, direction, along, height, bend, neutral, HIP_ROLL_LIMIT, KNEE_CLEARANCE)
    history["knee"] = (direction.copy(), bend)
    knee = hip + direction * along + bend * height
    ankle = hip + direction * length
    upper_rest = shin.bone.head_local - thigh.bone.head_local
    lower_rest = foot.bone.head_local - shin.bone.head_local
    thigh_delta, shin_delta = hinge_rotations(upper_rest, lower_rest, knee - hip, ankle - knee, bend, direction)
    world_rotation(rig, names[0], thigh_delta)
    world_rotation(rig, names[1], shin_delta)
    world_rotation(rig, names[2], foot_delta)


def boot(boot_vertices, side, x, forward, lift, angle, toe_yaw):
    rotation = yaw(toe_yaw) @ pitch(angle)
    points = boot_vertices[side]
    sole = min((rotation @ point).z for point in points)
    return side, Vector((x, -forward, lift - sole)), rotation, toe_yaw


def plant_feet(rig, targets, pole, bend_history):
    # Keep a little knee flex at the longest reach, including heel and toe
    # contact frames.  This only lowers the pelvis when a target is out of
    # reach; airborne targets above the floor leave it alone.
    trim = 0
    for side, target, _, _ in targets:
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
    # One pole serves both knees, or a (left, right) pair gives each its own.
    poles = pole if isinstance(pole[0], tuple) else (pole, pole)
    for (side, target, rotation, toe_yaw), side_pole in zip(targets, poles):
        leg(rig, side, target, rotation, side_pole, toe_yaw, bend_history.setdefault(side, {}))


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

def arm(rig, side, target, history, elbow_pole, palm, fit):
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
    if fit:
        direction = track_direction(direction, history.get("axis"), radians(720 / FPS))
        history["axis"] = direction.copy()
    else:
        direction.normalize()
    along = (upper_length * upper_length - lower_length * lower_length + length * length) / (2 * length)
    neutral = neutral_bend(rig, upper.name, fore.name, "Chest", direction)
    if fit:
        pole, turn_rate = Vector(elbow_pole), 480
    else:
        # The heuristic pole swings past the arm on reaches overhead; let the elbow follow it promptly.
        pole, turn_rate = steady_pole(direction, pole_for(side, Vector(target), shoulder), neutral), 960
    bend = roll_plane(direction, pole, neutral, history.get("elbow"), radians(turn_rate / FPS), SHOULDER_ROLL_LIMIT)
    history["elbow"] = (direction.copy(), bend)
    elbow = shoulder + direction * along + bend * sqrt(max(0, upper_length * upper_length - along * along))
    wrist = shoulder + direction * length
    upper_rest = fore.bone.head_local - upper.bone.head_local
    lower_rest = fore.bone.tail_local - fore.bone.head_local
    if fit:
        upper_delta, fore_delta = arm_rotations(upper_rest, lower_rest, elbow - shoulder, wrist - elbow,
                                                bend, direction, palm, 1 if side == "L" else -1, history, FPS)
    else:
        upper_delta, fore_delta = hinge_rotations(upper_rest, lower_rest, elbow - shoulder, wrist - elbow,
                                                  bend, direction)
    world_rotation(rig, upper.name, upper_delta)
    world_rotation(rig, fore.name, fore_delta)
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


def apply_pose(rig, boot_vertices, values, bend_history, fit_limbs):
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
    plant_feet(rig, targets, values["knee_pole"], bend_history)
    errors = []
    for index, (side, _) in enumerate(SIDES):
        hand = Vector(values[f"hand_{side}"])
        elbow = Vector(values["elbows"][index])
        palm = Vector(values["palms"][index])
        tuck = values["right_tuck"] if side == "R" else 0
        if tuck:
            chest = rig.pose.bones["Chest"]
            chest_rotation = chest.matrix.to_quaternion() @ chest.bone.matrix_local.to_quaternion().inverted()
            shoulder = rig.pose.bones["UpperArm.R"].head
            hand = hand.lerp(shoulder + chest_rotation @ Vector((.061, -.239, -.238)), tuck)
            elbow = elbow.lerp(chest_rotation @ Vector((-.32, .29, -.91)), tuck)
            palm = palm.lerp(chest_rotation @ Vector((.82, -.51, -.16)), tuck)
        errors.append(arm(rig, side, floor_clear(hand), bend_history.setdefault(side, {}), elbow, palm, fit_limbs))
    if values["turn"]:
        # Turn the solved pose around the stationary ground root. The whole deform
        # hierarchy follows the pelvis, so the grip and limb lengths rotate together.
        pelvis = rig.pose.bones["Pelvis"]
        turn = yaw(values["turn"])
        rest = pelvis.bone.matrix_local
        pelvis.location = rest.to_quaternion().inverted() @ (turn @ pelvis.head - rest.translation)
        pelvis.rotation_quaternion = (rest.to_quaternion().inverted() @ turn @ pelvis.matrix.to_quaternion())
        bpy.context.view_layer.update()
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
    return pose(pelvis=(.004, -.359, -.846 + .006 * breath),
                pelvis_pitch=78, pelvis_bank=0, pelvis_yaw=2,
                chest_pitch=86 + 1.6 * breath, chest_bank=1.5, chest_yaw=-3,
                head_pitch=69, head_bank=12, head_yaw=38 + 3 * breath,
                foot_L=(.16, .578, .006, 169), foot_R=(-.17, .578, .004, 173),
                hand_L=(.348, -.991, .212 + .008 * breath),
                hand_R=(-.298, -.956, .228 + .008 * breath),
                elbows=((.73, .15, .67), (-.73, .15, .67)),
                palms=((-.18, -.06, -.98), (.18, -.06, -.98)),
                knee_pole=(0, -.21, -.98))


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
                   foot_yaw=(10, -8),
                   hand_L=(.240, -.360, 1.110), hand_R=(-.240, -.360, 1.110))),
        (0.125, pose(pelvis=(.010, -.055, -.255), pelvis_pitch=16, chest_pitch=36, head_pitch=3,
                     foot_L=(.240, -.220, 0, -4), foot_R=(-.235, .240, .030, 18),
                     foot_yaw=(11, -8), hand_L=(.31, -.56, 1.04), hand_R=(-.31, -.56, 1.04),
                     elbows=((.58, -.23, -.73), (-.58, -.23, -.73)))),
        (0.3125, pose(pelvis=(.015, -.085, -.285), pelvis_pitch=20, chest_pitch=42, chest_yaw=6, head_pitch=4,
                      foot_L=(.240, -.250, 0, 0), foot_R=(-.235, .260, .050, 24),
                      foot_yaw=(11, -8), hand_L=(.095, -.510, 1.020), hand_R=(-.095, -.510, 1.020),
                      elbows=((.45, -.26, -.84), (-.45, -.26, -.84)))),
        (0.60, pose(pelvis=(.028, -.070, -.295), pelvis_pitch=18, chest_pitch=40, chest_yaw=8, head_pitch=4,
                    foot_L=(.250, -.260, 0, 0), foot_R=(-.240, .220, .040, 18),
                    foot_yaw=(11, -9), hand_L=(.084, -.50, 1.010), hand_R=(-.084, -.50, 1.010))),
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
                    foot_yaw=(9, -8), hand_L=(.276, -.217, 1.12), hand_R=(-.275, -.217, 1.12))),
        (0.27, pose(pelvis=(.005, -.100, -.120), pelvis_pitch=12, chest_pitch=30, head_pitch=-4,
                    foot_L=(.200, -.050, .100, 10), foot_R=(-.200, .050, .100, 10),
                    hand_L=(.285, -.535, 1.16), hand_R=(-.285, -.535, 1.16),
                    elbows=((.65, -.26, -.68), (-.65, -.26, -.68)))),
        (0.40, pose(pelvis=(.000, -.300, -.300), pelvis_pitch=35, chest_pitch=55, head_pitch=20,
                    foot_L=(.166, .42, .322, 104), foot_R=(-.167, .50, .274, 113),
                    hand_L=(.31, -.942, .825), hand_R=(-.31, -.925, .80),
                    elbows=((.63, -.49, -.53), (-.63, -.49, -.53)),
                    knee_pole=(0, -.82, -.57))),
        (0.483, pose(pelvis=(.000, -.320, -.575), pelvis_pitch=65, chest_pitch=80, head_pitch=45,
                     foot_L=(.156, .422, .145, 133), foot_R=(-.153, .470, .123, 141),
                     hand_L=(.281, -1.15, .48), hand_R=(-.273, -1.16, .47),
                     elbows=((.67, -.51, -.38), (-.67, -.51, -.38)),
                     palms=((-.76, -.04, -.65), (.76, -.04, -.65)),
                     knee_pole=(0, -.42, -.91))),
        (0.70, dict(ground_pose(), pelvis=(.004, -.346, -.793), head_yaw=24,
                    hand_L=(.346, -1.025, .229), hand_R=(-.306, -1.020, .238))),
        (1.0, ground_pose()),
    ]


def tackle_drive():
    return [
        (0, pose(pelvis=(-.030, .010, -.180), chest_pitch=22, chest_yaw=-18,
                 foot_L=(.220, .070, .03, 4), foot_R=(-.245, .090, 0, 8),
                 hand_L=(.260, -.200, 1.19), hand_R=(-.245, -.310, 1.12))),
        (.125, pose(pelvis=(-.040, -.032, -.310), pelvis_pitch=24, chest_pitch=43, chest_yaw=-21,
                    foot_L=(.230, -.210, .06, -8), foot_R=(-.245, .175, 0, 20),
                    foot_yaw=(11, -12), hand_L=(.32, -.440, .99), hand_R=(-.305, -.441, 1.03))),
        (.3125, pose(pelvis=(.043, -.151, -.355), pelvis_pitch=31, chest_pitch=52,
                     chest_bank=10, chest_yaw=20, head_pitch=12,
                     foot_L=(.245, -.340, 0, 1), foot_R=(-.225, .205, .025, 29),
                     foot_yaw=(12, -11), hand_L=(.133, -.659, .962), hand_R=(-.272, -.716, .962),
                     elbows=((.61, -.31, -.72), (-.46, -.23, -.86)))),
        (.60, pose(pelvis=(.030, -.103, -.311), pelvis_pitch=24, chest_pitch=43, chest_yaw=10,
                   foot_L=(.245, -.340, 0, 5), foot_R=(-.220, -.100, .11, 21),
                   foot_yaw=(12, -8), hand_L=(.093, -.526, 1.03), hand_R=(-.145, -.498, 1.01))),
        (1, tackle_wrap()[-1][1]),
    ]


def tackle_miss():
    return [
        (0, ready()),
        (.14, pose(pelvis=(-.043, -.05, -.215), chest_pitch=29, chest_yaw=-24, head_yaw=-10,
                   foot_L=(.250, -.185, .035, -7), foot_R=(-.235, .240, 0, 15),
                   hand_L=(.175, -.315, 1.14), hand_R=(-.275, -.300, 1.12))),
        (10 / 34, pose(pelvis=(.055, -.17, -.290), pelvis_pitch=22, chest_pitch=45,
                       chest_bank=15, chest_yaw=24, head_yaw=17,
                       foot_L=(.275, -.285, 0, -7), foot_R=(-.215, .305, .035, 24),
                       foot_yaw=(15, -8), hand_L=(.388, -.865, 1.07), hand_R=(-.196, -.569, .99),
                       elbows=((.56, -.48, -.64), (-.45, -.18, -.88)),
                       palms=((-.55, -.23, -.80), (.77, -.28, -.58)))),
        (.52, pose(pelvis=(.090, -.15, -.272), chest_pitch=43, chest_bank=17, chest_yaw=26,
                   head_yaw=16, foot_L=(.275, -.285, 0, 0), foot_R=(-.130, -.12, .12, 11),
                   foot_yaw=(15, -7), hand_L=(.522, -.453, 1.01), hand_R=(-.195, -.507, .945),
                   palms=((-.38, -.21, -.89), (.71, -.28, -.62)))),
        (.74, pose(pelvis=(.055, -.06, -.195), chest_pitch=27, chest_bank=6, chest_yaw=-10,
                   foot_L=(.210, .100, .08, 20), foot_R=(-.170, -.295, 0, -10),
                   hand_L=(.270, -.195, 1.17), hand_R=(-.240, -.280, 1.15))),
        (1, ready()),
    ]


def wrap_drive_finish():
    # Split stance, shoulder into the waist, rear-leg push, knee to the turf.  The hips stay low against the
    # carrier, so the rear knee turns in under the body to reach the turf; it starts turning before it drops.
    stride = ((0, -1, 0), (0, -1, 0))
    kneel = ((0, -.55, .6), (.9, .25, -.35))
    return [
        (0.0, pose(pelvis=(.025, -.06, -.22), chest_pitch=33, chest_bank=-8, chest_yaw=11,
                   foot_L=(.23, -.18, .01, 8), foot_R=(-.20, .20, 0, 0),
                   hand_L=(.19, -.42, 1.12), hand_R=(-.17, -.49, 1.10), knee_pole=stride)),
        (.14, pose(pelvis=(.055, -.10, -.31), pelvis_yaw=10, chest_pitch=48, chest_bank=-14,
                   chest_yaw=15, head_pitch=10, head_bank=-12,
                   foot_L=(.24, -.33, 0, 0), foot_R=(-.18, .19, 0, 26),
                   hand_L=(.14, -.56, .95), hand_R=(-.11, -.57, .93), knee_pole=stride)),
        (.33, pose(pelvis=(.08, -.21, -.35), pelvis_pitch=17, chest_pitch=56, chest_bank=-15,
                   chest_yaw=17, head_pitch=16, head_bank=-16,
                   foot_L=(.24, -.33, 0, 8), foot_R=(-.16, -.08, .08, 42),
                   hand_L=(.14, -.65, .82), hand_R=(-.13, -.66, .80), knee_pole=kneel)),
        (.54, pose(pelvis=(.095, -.27, -.58), pelvis_pitch=30, pelvis_bank=-12, chest_pitch=70,
                   chest_bank=-9, chest_yaw=15, head_pitch=40, head_bank=-13,
                   foot_L=(.27, -.36, 0, 14), foot_R=(-.18, .11, .04, 74),
                   hand_L=(.18, -.66, .51), hand_R=(-.17, -.65, .48), knee_pole=kneel)),
        (.78, pose(pelvis=(.10, -.30, -.72), pelvis_pitch=40, pelvis_bank=-18, chest_pitch=77,
                   chest_bank=-8, chest_yaw=21, head_pitch=49, head_bank=-15,
                   foot_L=(.31, -.31, 0, 23), foot_R=(-.15, .16, .025, 105),
                   hand_L=(.21, -.65, .34), hand_R=(-.24, -.61, .26), knee_pole=kneel)),
        (1.0, pose(pelvis=(.095, -.29, -.74), pelvis_pitch=43, pelvis_bank=-16, chest_pitch=75,
                   chest_bank=-7, chest_yaw=22, head_pitch=49, head_bank=-15,
                   foot_L=(.31, -.30, 0, 21), foot_R=(-.15, .16, .02, 101),
                   hand_L=(.22, -.62, .32), hand_R=(-.26, -.58, .25), knee_pole=kneel)),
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
                     foot_L=(.175, .385, .18, 98), foot_R=(-.188, .444, .167, 110),
                     hand_L=(.324, -.944, .553), hand_R=(-.282, -.943, .553),
                     elbows=((.58, -.43, -.59), (-.58, -.43, -.59)),
                     knee_pole=(0, -.57, -.82))),
        (0.733, pose(pelvis=(.000, -.385, -.660), pelvis_pitch=72,
                     chest_pitch=85, head_pitch=55, head_yaw=12,
                     foot_L=(.173, .466, .048, 150), foot_R=(-.181, .502, .057, 158),
                     hand_L=(.339, -1.071, .249), hand_R=(-.313, -1.065, .257),
                     elbows=((.65, .12, .74), (-.67, .11, .73)),
                     palms=((-.17, -.05, -.98), (.17, -.05, -.98)),
                     knee_pole=(0, -.31, -.95))),
        (0.867, dict(ground_pose(), pelvis=(.004, -.369, -.801), head_yaw=26,
                     foot_L=(.16, .552, .006, 169), foot_R=(-.17, .556, .004, 173),
                     hand_L=(.348, -1.031, .231), hand_R=(-.298, -1.006, .233))),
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
        (0.141, pose(pelvis=(.000, -.371, -.649), pelvis_pitch=68,
                     chest_pitch=72, head_pitch=50, head_yaw=8,
                     foot_L=(.177, .475, 0, 115), foot_R=(-.171, .473, 0, 118),
                     hand_L=(.310, -.946, .161), hand_R=(-.300, -.924, .163),
                     elbows=((.75, .22, .62), (-.75, .22, .62)),
                     palms=((-.23, -.05, -.96), (.23, -.05, -.96)),
                     knee_pole=(0, -.37, -.93))),
        (0.449, pose(pelvis=(.000, -.320, -.520), pelvis_pitch=50,
                     chest_pitch=48, head_pitch=20, head_yaw=4,
                     foot_L=(.186, .384, 0, 83), foot_R=(-.198, -.211, .063, -18),
                     hand_L=(.300, -.741, .292), hand_R=(-.200, -.551, .457),
                     elbows=((.73, .17, .65), (-.55, .16, -.82)),
                     palms=((-.33, -.08, -.93), (.80, -.3, -.45)),
                     knee_pole=(0, -.79, .62))),
        (0.60, pose(pelvis=(.000, -.220, -.420), pelvis_pitch=30,
                    chest_pitch=30, head_pitch=10,
                    foot_L=(.193, .22, 0, 35), foot_R=(-.198, -.276, 0, 0),
                    foot_yaw=(10, -9),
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


def carrier_stride(**overrides):
    values = pose(pelvis=(.012, -.018, -.113), chest_pitch=20, chest_yaw=-5,
                  foot_L=(.184, -.17, 0, 0), foot_R=(-.175, .185, .035, 20),
                  foot_yaw=(8, -8), hand_R=(-.208, -.257, 1.17), hand_L=(.325, -.29, 1.19),
                  elbows=((.27, .02, -.95), (-.34, .01, -.94)),
                  palms=((-.72, -.29, -.55), (.87, -.38, -.08)), right_tuck=1)
    values.update(overrides)
    return values


def carrier_juke(side):
    # Sell the fake on the outside cleat, then push onto a new lead step.
    plant, cut = ("R", "L") if side > 0 else ("L", "R")

    def feet(outside, lead):
        return {f"foot_{plant}": (-side * outside[0], *outside[1:]),
                f"foot_{cut}": (side * lead[0], *lead[1:])}

    return [
        (0, carrier_stride()),
        (.18, carrier_stride(pelvis=(-side * .056, -.016, -.185), chest_pitch=24, chest_bank=-side * 11,
                             hand_L=(.35 - side * .035, -.285, 1.17),
                             **feet((.28, -.16, .046, -7), (.17, .10, 0, 13)))),
        (1 / 3, carrier_stride(pelvis=(-side * .097, -.046, -.255), pelvis_bank=-side * 5,
                               chest_pitch=27, chest_bank=-side * 15, chest_yaw=-side * 11,
                               foot_yaw=(9 + side * 12, -9 + side * 12),
                               hand_L=(.373 - side * .064, -.271, 1.135),
                               **feet((.325, -.18, 0, 0), (.143, .06, .09, 14)))),
        (7 / 12, carrier_stride(pelvis=(side * .056, -.067, -.191), pelvis_yaw=side * 18,
                                chest_pitch=28, chest_bank=side * 16, chest_yaw=side * 18,
                                head_yaw=side * 13, foot_yaw=(10 + side * 17, -9 + side * 14),
                                hand_L=(.365 + side * .048, -.354, 1.21),
                                **feet((.325, -.18, 0, 26), (.273, -.23, .074, -9)))),
        (.81, carrier_stride(pelvis=(side * .077, -.057, -.117), chest_pitch=23, chest_bank=side * 10,
                             foot_yaw=(7 + side * 12, -8 + side * 11),
                             hand_L=(.32 + side * .057, -.304, 1.25),
                             **feet((.18, .21, .095, 25), (.274, -.29, 0, 1)))),
        (1, carrier_stride()),
    ]


def carrier_spin(side):
    # Anchor the ball of the inside boot near the rotation axis until the exit step.
    plant, swing = ("L", "R") if side > 0 else ("R", "L")

    def feet(pivot, outside):
        return {f"foot_{plant}": (side * pivot[0], *pivot[1:]),
                f"foot_{swing}": (-side * outside[0], *outside[1:])}

    pivot = (-.020, .110, 0, 24)
    return [
        (0, carrier_stride()),
        (.20, carrier_stride(turn=side * 28, pelvis=(side * .035, -.018, -.179), chest_pitch=22,
                             chest_yaw=side * 22, head_yaw=side * 27, foot_yaw=(8, -8),
                             hand_L=(.075, -.319, 1.13),
                             **feet(pivot, (.202, -.19, .087, -7)))),
        (.50, carrier_stride(turn=side * 180, pelvis=(side * .029, -.018, -.176), chest_pitch=24,
                             chest_yaw=side * 17, head_yaw=side * 28, foot_yaw=(8, -8),
                             hand_L=(.069, -.316, 1.132),
                             **feet(pivot, (.175, -.035, .142, 11)))),
        (.70, carrier_stride(turn=side * 273, pelvis=(side * .018, -.021, -.14), chest_pitch=23,
                             chest_yaw=side * 15, head_yaw=side * 30, foot_yaw=(13, -13),
                             hand_L=(.175, -.342, 1.21),
                             **feet((.135, .24, .09, 30), (.22, -.24, .051, -8)))),
        (26 / 30, carrier_stride(turn=side * 335, pelvis=(side * .016, -.033, -.127), chest_pitch=24,
                                 chest_yaw=side * 9, head_yaw=side * 14,
                                 hand_L=(.295, -.315, 1.24),
                                 **feet((.156, .18, .11, 25), (.22, -.25, 0, 0)))),
        (1, carrier_stride(turn=side * 360)),
    ]


def carrier_stiff_arm():
    return [
        (0, carrier_stride()),
        (.14, carrier_stride(pelvis=(.016, -.026, -.135), chest_pitch=23, chest_yaw=-10,
                             foot_L=(.198, -.215, .046, -6), foot_R=(-.186, .18, 0, 12),
                             hand_L=(.375, -.367, 1.28))),
        (11 / 36, carrier_stride(pelvis=(.04, -.061, -.145), chest_pitch=22, chest_bank=5, chest_yaw=12,
                                 foot_L=(.208, -.290, 0, 0), foot_R=(-.186, .225, 0, 24),
                                 foot_yaw=(17, -4), hand_L=(.525, -.654, 1.337),
                                 elbows=((.48, -.18, -.86), (-.34, -.01, -.94)),
                                 palms=((.24, -.85, -.44), (.82, -.50, -.11)))),
        (.56, carrier_stride(pelvis=(.045, -.052, -.126), chest_pitch=24, chest_bank=6, chest_yaw=10,
                             foot_L=(.208, -.29, 0, 11), foot_R=(-.177, -.19, .15, -4),
                             foot_yaw=(17, -5), hand_L=(.497, -.61, 1.29),
                             palms=((.21, -.78, -.59), (.85, -.50, -.09)))),
        (.76, carrier_stride(pelvis=(.019, -.05, -.115), chest_pitch=24,
                             foot_L=(.19, .145, .12, 23), foot_R=(-.185, -.28, 0, -5),
                             hand_L=(.343, -.35, 1.21))),
        (1, carrier_stride()),
    ]


def carrier_truck():
    return [
        (0, carrier_stride()),
        (.14, carrier_stride(pelvis=(-.01, -.036, -.183), chest_pitch=31, chest_yaw=-8,
                             foot_L=(.205, -.19, .065, -7), foot_R=(-.185, .16, 0, 14),
                             hand_L=(.211, -.39, 1.105))),
        (8 / 27, carrier_stride(pelvis=(.028, -.114, -.264), pelvis_pitch=18, chest_pitch=43,
                                chest_bank=-4, chest_yaw=18, head_pitch=4, foot_yaw=(12, -3),
                                foot_L=(.205, -.34, 0, 0), foot_R=(-.187, .255, 0, 29),
                                hand_L=(.174, -.512, 1.022),
                                elbows=((.39, -.04, -.91), (-.38, -.04, -.92)))),
        (14 / 27, carrier_stride(pelvis=(.033, -.159, -.222), pelvis_pitch=16, chest_pitch=40,
                                 chest_bank=-4, chest_yaw=19, head_pitch=5, foot_yaw=(12, -4),
                                 foot_L=(.205, -.34, 0, 18), foot_R=(-.168, -.135, .15, -7),
                                 hand_L=(.183, -.52, 1.089))),
        (.78, carrier_stride(pelvis=(.025, -.078, -.161), chest_pitch=30, chest_yaw=-7,
                             foot_L=(.177, .135, .114, 20), foot_R=(-.18, -.30, 0, -5),
                             hand_L=(.249, -.354, 1.2))),
        (1, carrier_stride()),
    ]


def carrier_dive():
    return [
        (0, carrier_stride()),
        (.13, carrier_stride(pelvis=(.012, -.043, -.20), pelvis_pitch=13, chest_pitch=32,
                             foot_L=(.183, -.136, 0, 0), foot_R=(-.175, .20, 0, 24),
                             hand_L=(.29, -.359, 1.106), hand_R=(-.193, -.33, 1.075), right_tuck=.68)),
        (9 / 34, carrier_stride(pelvis=(.012, -.186, -.215), pelvis_pitch=34, chest_pitch=50,
                                chest_yaw=-7, head_pitch=17, knee_pole=(0, -.83, -.56),
                                foot_L=(.166, .155, .236, 52), foot_R=(-.170, .438, .24, 72),
                                hand_L=(.272, -.615, .994), hand_R=(-.233, -.83, 1.033), right_tuck=0,
                                elbows=((.32, -.25, -.88), (-.50, -.49, -.58)),
                                palms=((-.62, -.16, -.74), (-.31, -.28, -.90)))),
        (16 / 34, carrier_stride(pelvis=(.013, -.332, -.455), pelvis_pitch=64, chest_pitch=72,
                                 chest_yaw=-6, head_pitch=39, knee_pole=(0, -.44, -.90),
                                 foot_L=(.142, .508, .261, 138), foot_R=(-.155, .555, .24, 146),
                                 foot_yaw=(5, -5), hand_L=(.322, -.889, .524), hand_R=(-.226, -1.285, .606), right_tuck=0,
                                 elbows=((.62, -.18, -.68), (-.68, -.42, -.30)),
                                 palms=((-.12, -.10, -.98), (-.18, -.16, -.97)))),
        (21 / 34, carrier_stride(pelvis=(.01, -.378, -.762), pelvis_pitch=78, chest_pitch=86,
                                 head_pitch=65, head_yaw=-11, knee_pole=(0, -.21, -.98),
                                 foot_L=(.168, .49, .065, 161), foot_R=(-.170, .516, .054, 167),
                                 hand_L=(.367, -.965, .224), hand_R=(-.23, -1.184, .301), right_tuck=0,
                                 elbows=((.66, .05, .65), (-.66, -.39, -.10)),
                                 palms=((-.11, -.07, -.99), (-.18, -.17, -.97)))),
        (.82, dict(ground_pose(), hand_L=(.364, -1.006, .239), hand_R=(-.251, -1.039, .262))),
        (1, ground_pose()),
    ]


def slide_down(breath=0):
    # Heels skim the ground in front, feet stay aligned with their knees.
    return carrier_stride(pelvis=(-.021, .008, -.847), pelvis_pitch=-42, pelvis_bank=-5, pelvis_yaw=-5,
                          chest_pitch=-74 + breath, chest_bank=-7, chest_yaw=-7,
                          head_pitch=-46, head_yaw=3, knee_pole=(0, -.21, .98),
                          foot_L=(.187, -.688, 0, -16), foot_R=(-.149, -.771, 0, -20),
                          foot_yaw=(12, -13), hand_L=(.12, -.08, .407 + .009 * breath),
                          hand_R=(-.114, -.082, .385 + .009 * breath), right_tuck=0,
                          elbows=((.46, .2, -.84), (-.43, .22, -.86)),
                          palms=((-.83, .0, -.54), (.87, .0, -.49)))


def carrier_slide():
    return [
        (0, carrier_stride()),
        (7 / 30, carrier_stride(pelvis=(-.009, .008, -.284), pelvis_pitch=-14, chest_pitch=-15,
                                foot_L=(.181, -.372, .072, -12), foot_R=(-.175, .177, 0, 2),
                                hand_L=(.12, -.255, .995), hand_R=(-.16, -.213, .983), right_tuck=.4)),
        (16 / 30, carrier_stride(pelvis=(-.033, .005, -.65), pelvis_pitch=-36, pelvis_bank=-6,
                                 chest_pitch=-49, chest_bank=-8, head_pitch=-23, knee_pole=(0, -.32, .94),
                                 foot_L=(.185, -.61, 0, -16), foot_R=(-.160, -.672, .08, -22),
                                 foot_yaw=(11, -12), hand_L=(.112, -.181, .638),
                                 hand_R=(-.116, -.151, .619), right_tuck=0)),
        (1, slide_down()),
    ]


# --- Position stances, special teams and dead-ball reactions -----------------
#
# Stances are breathing loops: every key is sampled from a breath wave (two
# breaths per loop) and a slower weight shift (one per loop), so the seam is
# exact and no two channels peak together.  Feet never slide; the shift lives in
# the pelvis, chest and arms.  The client turns the head toward the ball on top.

def cycle(build, keys=12, breaths=2):
    from math import cos, pi, sin
    frames = []
    for index in range(keys + 1):
        t = index / keys
        frames.append((t, build(sin(2 * pi * breaths * t), sin(2 * pi * t), cos(2 * pi * t))))
    return frames


def wr_pose(breath, shift, sweep):
    # Two-point release stance: inside foot up, weight over the front cleat, back heel off the turf,
    # opposite arm cocked forward and the near arm back like a sprinter in the blocks.
    return pose(pelvis=(.028 + .008 * shift, -.050, -.235 + .006 * breath),
                pelvis_pitch=26, pelvis_yaw=-5 + 1.2 * shift, pelvis_bank=-1.5,
                chest_pitch=40 + 1.6 * breath, chest_yaw=-3 + 1.5 * shift, chest_bank=-1 + .8 * sweep,
                head_pitch=4 - 1.2 * breath, head_yaw=-3 + 2 * sweep,
                foot_L=(.125, -.185, 0, 0), foot_R=(-.150, .215, 0, 31),
                foot_yaw=(-4, 6),
                hand_L=(.235, .060, .960 + .010 * breath),
                hand_R=(-.040 + .006 * shift, -.395, .805 + .012 * breath))


def wr_stance():
    return cycle(wr_pose)


def rb_pose(breath, shift, sweep):
    # Two-point back: square base, hips loaded, forearms resting on the thighs just above the knees.
    return pose(pelvis=(.006 * shift, .035, -.235 + .006 * breath),
                pelvis_pitch=30, pelvis_yaw=1.0 * shift,
                chest_pitch=43 + 1.8 * breath, chest_yaw=1.4 * shift, chest_bank=.8 * sweep,
                head_pitch=2 - 1.4 * breath, head_yaw=2 * sweep,
                foot_L=(.205, -.010, 0, 0), foot_R=(-.205, .010, 0, 0),
                foot_yaw=(7, -7),
                hand_L=(.185, -.245, .655 + .008 * breath),
                hand_R=(-.185, -.245, .655 + .008 * breath))


def rb_stance():
    return cycle(rb_pose)


def te_pose(breath, shift, sweep):
    # Three-point tight end: right hand on the turf under the eyes, back flat, left forearm on the thigh,
    # hips a little higher than a lineman's, to release or block.
    return pose(pelvis=(.010 + .006 * shift, .050, -.445 + .006 * breath),
                pelvis_pitch=36, pelvis_bank=-2 + .6 * shift, pelvis_yaw=-3,
                chest_pitch=64 + 1.4 * breath, chest_bank=-2 + .8 * shift, chest_yaw=-4 + 1.0 * sweep,
                head_pitch=8 - breath, head_yaw=1 + 1.5 * sweep,
                foot_L=(.215, -.215, 0, -2), foot_R=(-.225, .245, 0, 17),
                hand_L=(.230 + .006 * shift, -.300, .610 + .008 * breath),
                hand_R=(-.165, -.430, .250))


def te_stance():
    return cycle(te_pose)


def lb_pose(breath, shift, sweep):
    # Linebacker: wide, square, heels light, hands up and loaded at the numbers to take on a blocker.
    return pose(pelvis=(.010 * shift, .030, -.250 + .008 * breath),
                pelvis_pitch=21, pelvis_yaw=1.5 * sweep, pelvis_bank=.8 * shift,
                chest_pitch=30 + 1.6 * breath, chest_yaw=3 * sweep, chest_bank=1.0 * shift,
                head_pitch=2 - breath, head_yaw=5 * sweep,
                foot_L=(.255, -.020, 0, 7), foot_R=(-.255, .020, 0, 7),
                foot_yaw=(6, -6),
                hand_L=(.185 + .010 * sweep, -.345, .985 + .012 * breath),
                hand_R=(-.185 + .010 * sweep, -.345, .985 + .012 * breath))


def lb_stance():
    return cycle(lb_pose)


def db_pose(breath, shift, sweep):
    # Off-man corner: narrow stagger, outside foot back, deep knee bend, chest over the toes, hands loose.
    return pose(pelvis=(.012 * shift, -.010, -.285 + .007 * breath),
                pelvis_pitch=28, pelvis_yaw=-3 + 1.2 * shift,
                chest_pitch=40 + 1.6 * breath, chest_yaw=-2 + 1.6 * shift, chest_bank=.8 * sweep,
                head_pitch=4 - breath, head_yaw=2 * sweep,
                foot_L=(.130, -.125, 0, 8), foot_R=(-.150, .215, 0, 24),
                foot_yaw=(-2, 5),
                hand_L=(.150 + .006 * shift, -.330, .770 + .010 * breath),
                hand_R=(-.135 + .006 * shift, -.300, .815 + .010 * breath))


def db_stance():
    return cycle(db_pose)


def safety_pose(breath, shift, sweep):
    # Deep safety: taller two-point read stance, hands relaxed at the thighs, eyes sweeping the backfield.
    return pose(pelvis=(.010 * shift, .010, -.165 + .006 * breath),
                pelvis_pitch=13, pelvis_yaw=2 * sweep,
                chest_pitch=24 + 1.6 * breath, chest_yaw=5 * sweep, chest_bank=1.0 * shift,
                head_pitch=1 - breath, head_yaw=13 * sweep,
                foot_L=(.170, -.070, 0, 2), foot_R=(-.170, .100, 0, 9),
                foot_yaw=(5, -6),
                hand_L=(.235, -.135, .885 + .010 * breath),
                hand_R=(-.235, -.120, .885 + .010 * breath))


def safety_stance():
    return cycle(safety_pose, keys=16)


def kicker_pose(breath, shift, sweep):
    # Kicker at the mark: tall and loose, plant foot forward, eyes down on the spot, arms hanging.
    return pose(pelvis=(.004 + .008 * shift, .010, -.065 + .005 * breath),
                pelvis_pitch=6, pelvis_yaw=4,
                chest_pitch=15 + 1.4 * breath, chest_yaw=3 + 1.2 * shift, chest_bank=.8 * shift,
                head_pitch=16 - breath, head_yaw=-4 + 2 * sweep,
                foot_L=(.105, -.150, 0, 0), foot_R=(-.130, .170, 0, 10),
                foot_yaw=(-4, 9),
                hand_L=(.300, -.085, .945 + .010 * breath),
                hand_R=(-.285, .015, .965 + .010 * breath))


def kicker_ready():
    return cycle(kicker_pose)


def punter_pose(breath, shift, sweep):
    # Punter waiting on the snap: square to the snapper, knees soft, both hands out as a target.
    return pose(pelvis=(.006 * shift, .010, -.120 + .005 * breath),
                pelvis_pitch=10,
                chest_pitch=22 + 1.4 * breath, chest_bank=.8 * shift,
                head_pitch=8 - breath, head_yaw=2 * sweep,
                foot_L=(.150, -.100, 0, 0), foot_R=(-.170, .140, 0, 6),
                foot_yaw=(3, -4),
                hand_L=(.150, -.415, 1.035 + .010 * breath),
                hand_R=(-.150, -.415, 1.035 + .010 * breath))


def punter_ready():
    return cycle(punter_pose)


# The live field goal unit puts the holder 0.70 m to the right of the spot and 0.15 m behind it
# (LiveKickPlay.PlaceKick), so in rig space the spot is at x +0.70, y -0.15: to the holder's left.
HOLD_SPOT = (.700, -.150)


def holder_pose(breath=0.0, reach=0.0, hold=0.0):
    # Down on the right knee, left foot planted toward the line, body leaning over the spot.
    # reach: left hand on the spot and right hand up as the snapper's target (0) -> both hands at the
    # catch point (1).  hold: ball down, left fingertip on the point of the ball, right hand clear.
    spot_x, spot_y = HOLD_SPOT
    target = (.330 - .02 * reach, -.470 + .06 * reach, .705 + .010 * breath)
    catch = (.500, -.300, .610)
    lefts = ((spot_x - .155, spot_y - .020, .370), catch, (spot_x - .150, spot_y + .010, .405))
    rights = (target, (.380, -.330, .620), (.240, -.330, .600))
    weight = (1 - hold) * (1 - reach), reach * (1 - hold), hold
    hand_L = tuple(sum(w * hand[axis] for w, hand in zip(weight, lefts)) for axis in range(3))
    hand_R = tuple(sum(w * hand[axis] for w, hand in zip(weight, rights)) for axis in range(3))
    return pose(pelvis=(.165 + .030 * hold, -.050, -.480 + .006 * breath),
                pelvis_pitch=6, pelvis_bank=8 + 4 * hold, pelvis_yaw=10,
                chest_pitch=30 + 1.4 * breath + 8 * hold, chest_bank=17 + 8 * hold - 4 * reach,
                chest_yaw=16 + 8 * hold,
                head_pitch=10 + 14 * hold - 4 * reach, head_yaw=4 + 10 * hold,
                foot_L=(.300, -.290, 0, 0), foot_R=(-.080, .395, 0, 74),
                foot_yaw=(-14, 4),
                hand_L=hand_L, hand_R=hand_R,
                knee_pole=(0, -.85, -.53))


def holder_kneel():
    return cycle(lambda breath, shift, sweep: holder_pose(breath))


def holder_place():
    # Live place-kick clock (one frame per 60 Hz tick): snap in the hands at 20, the ball down on the
    # spot at 30, and the fingertip holds it there through the strike at 78.
    frame = 1 / 84
    return [
        (0.0, holder_pose()),
        (11 * frame, holder_pose(reach=.75)),
        (20 * frame, holder_pose(reach=1)),
        (26 * frame, holder_pose(reach=.45, hold=.62)),
        (30 * frame, holder_pose(hold=1)),
        (52 * frame, holder_pose(hold=1, breath=.5)),
        (1.0, holder_pose(hold=1)),
    ]


def snapper_pose(breath=0.0, snap=0.0, rise=0.0):
    # Long snapper: wide base, hips high, back flat, head down looking back between the legs.
    # snap: hands whipped back through the legs.  rise: the head up and hands into pass protection.
    base = pose(pelvis=(.000, .090, -.340 + .006 * breath),
                pelvis_pitch=58, chest_pitch=82 + 1.2 * breath, chest_bank=0,
                head_pitch=118 - 2 * breath,
                foot_L=(.330, -.020, 0, 4), foot_R=(-.330, .020, 0, 4),
                foot_yaw=(10, -10),
                hand_L=(.055, -.405, .315), hand_R=(-.060, -.290, .255),
                knee_pole=(0, -1, 0))
    whip = dict(hand_L=(.060, .040, .470), hand_R=(-.060, .070, .440), head_pitch=96, chest_pitch=80)
    up = ol_pose(0)
    values = dict(base)
    for key, value in whip.items():
        values[key] = blend(base[key], value, snap)
    for key in ("pelvis", "pelvis_pitch", "chest_pitch", "head_pitch", "foot_L", "foot_R", "hand_L", "hand_R",
                "foot_yaw"):
        values[key] = blend(values[key], up[key], rise)
    return values


def blend(a, b, w):
    if isinstance(a, tuple):
        return tuple(x + (y - x) * w for x, y in zip(a, b))
    return a + (b - a) * w


def snapper_stance():
    return cycle(lambda breath, shift, sweep: snapper_pose(breath))


def long_snap():
    return [
        (0.0, snapper_pose()),
        (0.10, snapper_pose(snap=.35)),
        (0.24, snapper_pose(snap=1)),
        (0.45, snapper_pose(snap=.55, rise=.45)),
        (0.72, snapper_pose(snap=.1, rise=.92)),
        (1.0, snapper_pose(rise=1)),
    ]


def celebrate_score():
    # Scorer: gather, swing the arms forward into a leap with the ball punched overhead in the right hand and
    # the left arm open in a V, land, then flex and roar.
    gather = pose(pelvis=(.010, .020, -.255), pelvis_pitch=14, chest_pitch=30, head_pitch=-6,
                  foot_L=(.170, -.060, 0, 4), foot_R=(-.170, .060, 0, 6),
                  hand_L=(.250, .180, .930), hand_R=(-.250, .190, .930))
    air = pose(pelvis=(.000, .010, .150), pelvis_pitch=-4, chest_pitch=-2, head_pitch=-24,
               foot_L=(.150, .040, .150, 18), foot_R=(-.150, .110, .110, 26),
               hand_L=(.400, -.100, 1.990), hand_R=(-.160, -.090, 2.060),
               knee_pole=(0, -1, 0))
    land = pose(pelvis=(.000, .020, -.215), pelvis_pitch=10, chest_pitch=16, head_pitch=-12,
                foot_L=(.200, -.050, 0, 0), foot_R=(-.200, .070, 0, 0),
                hand_L=(.300, -.150, 1.700), hand_R=(-.190, -.110, 1.800))
    flex = pose(pelvis=(.000, .040, -.215), pelvis_pitch=4, chest_pitch=-6, chest_yaw=-6, head_pitch=-20,
                head_yaw=-6,
                foot_L=(.235, -.050, 0, 0), foot_R=(-.235, .070, 0, 0),
                hand_L=(.360, -.180, 1.420), hand_R=(-.360, -.190, 1.430))
    roar = pose(pelvis=(.000, .040, -.235), pelvis_pitch=6, chest_pitch=-10, chest_yaw=6, head_pitch=-26,
                head_yaw=4,
                foot_L=(.235, -.050, 0, 0), foot_R=(-.235, .070, 0, 0),
                hand_L=(.330, -.230, 1.260), hand_R=(-.330, -.240, 1.270))
    return [
        (0.0, ready()),
        (0.11, gather),
        (0.19, pose(pelvis=(.000, .010, .020), pelvis_pitch=4, chest_pitch=8, head_pitch=-16,
                    foot_L=(.160, .000, .020, 30), foot_R=(-.160, .060, .010, 34),
                    hand_L=(.240, -.460, 1.300), hand_R=(-.220, -.440, 1.360))),
        (0.27, air),
        (0.36, pose(pelvis=(.000, .010, .060), pelvis_pitch=-2, chest_pitch=2, head_pitch=-22,
                    foot_L=(.170, .000, .050, 10), foot_R=(-.170, .060, .040, 14),
                    hand_L=(.390, -.110, 1.970), hand_R=(-.170, -.090, 2.040))),
        (0.43, land),
        (0.56, pose(pelvis=(.000, .030, -.150), pelvis_pitch=6, chest_pitch=6, head_pitch=-14,
                    foot_L=(.230, -.050, 0, 0), foot_R=(-.230, .070, 0, 0),
                    hand_L=(.330, -.160, 1.640), hand_R=(-.250, -.140, 1.800))),
        (0.68, flex),
        (0.80, roar),
        (0.90, flex),
        (1.0, pose(pelvis=(.000, .030, -.160), chest_pitch=8, head_pitch=-6,
                   foot_L=(.230, -.050, 0, 0), foot_R=(-.230, .070, 0, 0),
                   hand_L=(.300, -.150, 1.150), hand_R=(-.300, -.140, 1.160))),
    ]


def celebrate_team():
    # Teammates: both arms up for the score, a hop, then two fist pumps.
    up = dict(hand_L=(.200, -.070, 2.040), hand_R=(-.200, -.070, 2.040))
    return [
        (0.0, ready()),
        (0.12, pose(pelvis=(.000, .020, -.210), pelvis_pitch=12, chest_pitch=24, head_pitch=-4,
                    foot_L=(.190, -.040, 0, 0), foot_R=(-.190, .040, 0, 0),
                    hand_L=(.200, -.340, 1.120), hand_R=(-.200, -.340, 1.120))),
        (0.26, pose(pelvis=(.000, .010, .080), pelvis_pitch=-2, chest_pitch=0, head_pitch=-20,
                    foot_L=(.170, .020, .080, 16), foot_R=(-.170, .040, .080, 16), **up)),
        (0.40, pose(pelvis=(.000, .020, -.170), pelvis_pitch=8, chest_pitch=10, head_pitch=-14,
                    foot_L=(.200, -.040, 0, 0), foot_R=(-.200, .040, 0, 0),
                    hand_L=(.205, -.080, 1.830), hand_R=(-.205, -.080, 1.830))),
        (0.54, pose(pelvis=(.000, .020, -.140), chest_pitch=6, head_pitch=-12,
                    foot_L=(.200, -.040, 0, 0), foot_R=(-.200, .040, 0, 0),
                    hand_L=(.210, -.090, 1.870), hand_R=(-.210, -.090, 1.870))),
        (0.64, pose(pelvis=(.000, .020, -.190), pelvis_pitch=8, chest_pitch=22, chest_yaw=-8, head_pitch=-4,
                    foot_L=(.200, -.040, 0, 0), foot_R=(-.200, .040, 0, 0),
                    hand_L=(.200, -.320, 1.140), hand_R=(-.220, -.360, 1.100))),
        (0.74, pose(pelvis=(.000, .020, -.150), pelvis_pitch=4, chest_pitch=12, chest_yaw=4, head_pitch=-10,
                    foot_L=(.200, -.040, 0, 0), foot_R=(-.200, .040, 0, 0),
                    hand_L=(.200, -.320, 1.160), hand_R=(-.250, -.220, 1.650))),
        (0.84, pose(pelvis=(.000, .020, -.190), pelvis_pitch=8, chest_pitch=22, chest_yaw=-8, head_pitch=-4,
                    foot_L=(.200, -.040, 0, 0), foot_R=(-.200, .040, 0, 0),
                    hand_L=(.200, -.320, 1.140), hand_R=(-.220, -.360, 1.100))),
        (1.0, ready()),
    ]


def dejected_pose(breath, shift, sweep):
    # Beaten defender: hands on the hips, head hung, heavy slow breaths and a weight shift onto one leg.
    return pose(pelvis=(.020 * shift, .040, -.085 + .005 * breath),
                pelvis_pitch=-2, pelvis_bank=2.5 * shift, pelvis_yaw=3 * sweep,
                chest_pitch=14 + 3.2 * breath, chest_bank=-1.5 * shift, chest_yaw=-2 * sweep,
                head_pitch=30 + 4 * breath, head_yaw=-6 * sweep, head_bank=2 * shift,
                foot_L=(.200, -.030, 0, 0), foot_R=(-.205, .050, 0, 0),
                foot_yaw=(9, -11),
                hand_L=(.245, .045, 1.065 + .010 * breath),
                hand_R=(-.245, .045, 1.065 + .010 * breath))


def dejected():
    return cycle(dejected_pose, keys=12, breaths=3)


KEYS = {
    "TackleWrap": tackle_wrap,
    "TackleDive": tackle_dive,
    "TackleDrive": tackle_drive,
    "TackleMiss": tackle_miss,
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
    "CarrierJukeLeft": lambda: carrier_juke(1),
    "CarrierJukeRight": lambda: carrier_juke(-1),
    "CarrierSpinLeft": lambda: carrier_spin(1),
    "CarrierSpinRight": lambda: carrier_spin(-1),
    "CarrierStiffArm": carrier_stiff_arm,
    "CarrierTruck": carrier_truck,
    "CarrierDive": carrier_dive,
    "CarrierSlide": carrier_slide,
    "CarrierSlideDown": lambda: [(0, slide_down()), (.5, slide_down(1)), (1, slide_down())],
    "WRStance": wr_stance,
    "RBStance": rb_stance,
    "TEStance": te_stance,
    "LBStance": lb_stance,
    "DBStance": db_stance,
    "SafetyStance": safety_stance,
    "KickerReady": kicker_ready,
    "PunterReady": punter_ready,
    "HolderKneel": holder_kneel,
    "HolderPlace": holder_place,
    "SnapperStance": snapper_stance,
    "LongSnap": long_snap,
    "CelebrateScore": celebrate_score,
    "CelebrateTeam": celebrate_team,
    "Dejected": dejected,
}


def bake_action(rig, boot_vertices, name):
    spec = CLIPS[name]
    frame_count, cyclic = spec["frames"], spec["loop"]
    keys = KEYS[name]()
    fit_limbs = name.startswith(("Carrier", "Tackle")) or name in ("Grounded", "FallForward", "GetUp")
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
    for name in CLIPS:
        errors[name] = bake_action(rig, boot_vertices, name)
    rig.animation_data.action = bpy.data.actions["TackleWrap"]
    bpy.context.scene.frame_set(1)
    return errors
