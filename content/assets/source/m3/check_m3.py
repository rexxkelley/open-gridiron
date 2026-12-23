"""Verify the M3 contact sources and the canonical GLB.

Checks the shared M1 hierarchy, all action names and ranges, phase
markers, root stationarity, socket stability, cleat grounding, loop seams,
contact-point measurements and the raw GLB structure.  Prints the measured
contact anchors used by the client and in the M3 asset document.
"""

import json
from math import atan2, cos, isclose, pi, radians
from pathlib import Path
import struct
import sys

import bpy
from mathutils import Vector

SOURCE = Path(__file__).resolve().parent
sys.dont_write_bytecode = True
sys.path.insert(0, str(SOURCE.parent / "m1"))
from player_surface_checks import check_surfaces

EXPORT = SOURCE.parents[1] / "export" / "m3"
SIDES = (("L", 1), ("R", -1))
# Hands over a base that is held, or drawn by something else: a deflection, a signal from a stand, a holder on his knee.
# After the whistle: over a man who is standing, so nothing below the chest moves.
GESTURES = {"AdjustGloves", "AdjustHelmet", "BrushOffJersey", "CommunicateAssignment", "DefensiveHeadNod", "FirstDownNod",
            "PassBreakupChestTap", "PassBreakupFingerWag", "PassBreakupPoint", "PassBreakupTeammateReaction", "PointToTeammate",
            "QBCommunicateReceiver", "QBEncourageTeammate", "ShakeOutArms", "TeammateBackPatSecond", "TeammateHandSlapFirst",
            "TeammateHandSlapSecond", "TeammateHelmetTapSecond", "TeammateLowFiveFirst", "TeammateLowFiveSecond"}
SMALL_GESTURES = {"FirstDownChestTap": ("Chest", "Head", "UpperArm.R", "Forearm.R"), "ReceiverHeadShake": ("Head",),
                  "ReceiverSelfTap": ("Head", "UpperArm.L", "Forearm.L", "UpperArm.R", "Forearm.R")}
# The other arm has the ball and stays where it is.
FREE_ARM = {"FirstDownPoint", "FirstDownArmSweep"}
HANDS_ONLY = {f"{clip}{side}" for side in ("", "Left") for clip in (
    "BlockDeflect", "QBRollLook", "QBPoint", "QBAudible", "QBProtection", "QBClap", "QBCadence", "KickoffSignal",
    "HolderKneel")}
JOINTS = ["Root", "Pelvis", "Chest", "Head", "HelmetSocket"]
PARENTS = {"Root": None, "Pelvis": "Root", "Chest": "Pelvis", "Head": "Chest",
           "HelmetSocket": "Head"}
for side in (".L", ".R"):
    for joint in ("UpperArm", "Forearm", "Thigh", "Shin", "Foot", "HandSocket", "ShoulderSocket"):
        JOINTS.append(joint + side)
    PARENTS.update({
        f"UpperArm{side}": "Chest", f"Forearm{side}": f"UpperArm{side}",
        f"HandSocket{side}": f"Forearm{side}", f"ShoulderSocket{side}": f"UpperArm{side}",
        f"Thigh{side}": "Pelvis", f"Shin{side}": f"Thigh{side}", f"Foot{side}": f"Shin{side}",
    })


def close(a, b, tolerance=1e-5):
    return abs(a - b) <= tolerance


def read_glb(path):
    contents = path.read_bytes()
    magic, version, length, json_length, chunk = struct.unpack_from("<4sIII4s", contents)
    assert (magic, version, length, chunk) == (b"glTF", 2, len(contents), b"JSON"), path
    payload = json.loads(contents[20:20 + json_length])
    bin_start = 20 + json_length + 8
    bin_length = struct.unpack_from("<I", contents, 20 + json_length)[0]
    binary = contents[bin_start:bin_start + bin_length]
    return payload, binary


def accessor(document, binary, index):
    accessor = document["accessors"][index]
    view = document["bufferViews"][accessor["bufferView"]]
    offset = view.get("byteOffset", 0) + accessor.get("byteOffset", 0)
    components = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4}[accessor["type"]]
    formats = {5120: "b", 5121: "B", 5122: "h", 5123: "H", 5125: "I", 5126: "f"}
    format_code = formats[accessor["componentType"]]
    size = struct.calcsize("<" + format_code) * components
    stride = view.get("byteStride", size)
    values = []
    for item in range(accessor["count"]):
        values.append(struct.unpack_from("<" + format_code * components, binary,
                                         offset + item * stride))
    return values


def boot_vertices(rig):
    boots = {side: [] for side, _ in SIDES}
    for child in rig.children:
        if child.type != "MESH":
            continue
        for side, _ in SIDES:
            if child.vertex_groups.get(f"Foot.{side}"):
                boots[side].extend(vertex.co.copy() for vertex in child.data.vertices)
    return boots


def hand_midpoint(rig):
    left = rig.pose.bones["HandSocket.L"].matrix.translation
    right = rig.pose.bones["HandSocket.R"].matrix.translation
    return (left + right) * .5


def source_check(animation):
    bpy.ops.wm.open_mainfile(filepath=str(SOURCE / "player-contact.blend"))
    scene = bpy.context.scene
    assert scene.unit_settings.system == "METRIC" and scene.unit_settings.scale_length == 1
    assert scene.render.fps == animation.FPS
    assert scene["m3_asset_id"] == "m3.player-contact"
    assert scene["m3_clip_count"] == len(animation.CLIPS)
    rig = bpy.data.objects["PlayerRig"]
    assert len(rig.data.bones) == 19
    assert {bone.name for bone in rig.data.bones} == set(JOINTS)
    for name, parent in PARENTS.items():
        actual = rig.data.bones[name].parent
        assert (actual.name if actual else None) == parent, name
    parts = [obj for obj in scene.objects if obj.type == "MESH"]
    assert len(parts) > 40
    assert {"Athlete skin, gloves and socks", "Removable helmet shell", "Fitted jersey over shoulder pads",
            "Padded game pants", "Molded cleat upper"} <= {part.name for part in parts}
    assert {material.name for material in bpy.data.materials} == {
        "Facemask", "Graphite", "Helmet", "Jersey", "JerseyTrim", "Markings", "Pants", "Skin"}
    assert rig.location.length < 1e-9 and rig.scale == Vector((1, 1, 1))
    assert {action.name for action in bpy.data.actions} == set(animation.CLIPS)
    boots = boot_vertices(rig)

    anchors = {}
    for action_name, spec in animation.CLIPS.items():
        frames, cyclic = spec["frames"], spec["loop"]
        duration = frames / animation.FPS
        action = bpy.data.actions[action_name]
        rig.animation_data.action = action
        rig.animation_data.action_slot = action.slots[0]
        assert tuple(action.frame_range) == (1, frames + 1), (action_name, action.frame_range)
        assert isclose((action.frame_range[1] - action.frame_range[0]) / animation.FPS, duration)
        curves = [curve for layer in action.layers for strip in layer.strips
                  for bag in strip.channelbags for curve in bag.fcurves]
        assert len(curves) == 97, (action_name, len(curves))
        assert all(len(curve.keyframe_points) == frames + 1 for curve in curves), action_name
        markers = {marker.name: int(marker.frame) for marker in action.pose_markers}
        assert markers == spec["phases"], (action_name, markers)
        first_pose = None
        ground_min = 1e9
        root_drift = 0.0
        socket_motion = 0.0
        marker_data = {}
        dive_limbs = [f"{joint}.{side}" for joint in ("UpperArm", "Forearm", "Thigh", "Shin") for side, _ in SIDES]
        previous_rotation = {}
        for step in range(frames + 1):
            scene.frame_set(step + 1)
            root = rig.pose.bones["Root"]
            root_drift = max(root_drift, root.matrix.translation.length)
            assert root.rotation_quaternion.angle < 1e-6
            for socket in ("HandSocket.R", "HandSocket.L", "HelmetSocket",
                           "ShoulderSocket.R", "ShoulderSocket.L"):
                bone = rig.pose.bones[socket]
                socket_motion = max(socket_motion, bone.location.length,
                                    bone.rotation_quaternion.angle)
            for side, _ in SIDES:
                foot = rig.pose.bones[f"Foot.{side}"]
                transform = foot.matrix @ foot.bone.matrix_local.inverted()
                ground_min = min(ground_min, min((transform @ vertex).z for vertex in boots[side]))
            if action_name in ("CarrierDive", "TackleDive"):
                for joint in dive_limbs:
                    rotation = rig.pose.bones[joint].rotation_quaternion.copy()
                    if joint in previous_rotation:
                        assert abs(rotation.dot(previous_rotation[joint])) > cos(radians(38 / 2)), (
                            action_name, joint, step + 1)
                    previous_rotation[joint] = rotation
            if step + 1 in spec["phases"].values():
                marker_data[step + 1] = {
                    "pelvis": rig.pose.bones["Pelvis"].head.copy(),
                    "head": rig.pose.bones["Head"].head.copy(),
                    "hands": hand_midpoint(rig),
                    "hand_r": rig.pose.bones["HandSocket.R"].matrix.translation.copy(),
                    "hand_l": rig.pose.bones["HandSocket.L"].matrix.translation.copy(),
                }
            if step == 0:
                first_pose = {bone.name: bone.matrix.copy() for bone in rig.pose.bones}
        assert root_drift < 1e-6, (action_name, root_drift)
        assert socket_motion < 1e-6, (action_name, socket_motion)
        assert ground_min > -.001, (action_name, ground_min)
        if cyclic:
            scene.frame_set(frames + 1)
            seam = max(abs(actual - first) for bone in rig.pose.bones
                       for row_actual, row_first in zip(bone.matrix, first_pose[bone.name])
                       for actual, first in zip(row_actual, row_first))
            assert seam < 1e-5, (action_name, seam)
        anchors[action_name] = marker_data
        detail = ", ".join(
            f"{name}@{frame}: pelvis z {data['pelvis'].z:.3f}, hands z {data['hands'].z:.3f}"
            for frame, data in marker_data.items() for name in
            [next(key for key, value in spec["phases"].items() if value == frame)])
        print(f"M3_SOURCE_PASS {action_name}: {duration:.3f} s, root drift {root_drift:.6f} m, "
              f"lowest sole {ground_min:.4f} m, {detail}")

    impact = animation.CLIPS["TackleWrap"]["phases"]["Impact"]
    wrap = anchors["TackleWrap"][impact]["hands"]
    engage = animation.CLIPS["BlockEngage"]["phases"]["Impact"]
    ol = anchors["BlockEngage"][engage]["hands"]
    contact = animation.CLIPS["BullRush"]["phases"]["Contact"]
    dl = anchors["BullRush"][contact]["hands"]
    catch = animation.CLIPS["CatchElevated"]["phases"]["Catch"]
    catch_hands = anchors["CatchElevated"][catch]["hands"]
    swat = animation.CLIPS["PassBreakup"]["phases"]["Swat"]
    swat_hand = anchors["PassBreakup"][swat]["hand_r"]
    print(f"M3_CONTACT_ANCHOR TackleWrap wrists: ({wrap.x:.3f}, {wrap.y:.3f}, {wrap.z:.3f}) m")
    print(f"M3_CONTACT_ANCHOR BlockEngage wrists: ({ol.x:.3f}, {ol.y:.3f}, {ol.z:.3f}) m")
    print(f"M3_CONTACT_ANCHOR BullRush wrists: ({dl.x:.3f}, {dl.y:.3f}, {dl.z:.3f}) m")
    print(f"M3_CONTACT_ANCHOR CatchElevated wrists: "
          f"({catch_hands.x:.3f}, {catch_hands.y:.3f}, {catch_hands.z:.3f}) m")
    print(f"M3_CONTACT_ANCHOR PassBreakup right wrist: "
          f"({swat_hand.x:.3f}, {swat_hand.y:.3f}, {swat_hand.z:.3f}) m")

    for clip, sign in (("CarrierSpinLeft", 1), ("CarrierSpinRight", -1)):
        action = bpy.data.actions[clip]
        rig.animation_data.action = action
        rig.animation_data.action_slot = action.slots[0]
        pelvis = rig.pose.bones["Pelvis"]
        rest_inverse = pelvis.bone.matrix_local.to_quaternion().inverted()
        previous = None
        total = 0.0
        phases = animation.CLIPS[clip]["phases"]
        pivot = rig.pose.bones["Foot.L" if sign > 0 else "Foot.R"]
        pivot_start = None
        for frame in range(1, animation.CLIPS[clip]["frames"] + 2):
            scene.frame_set(frame)
            forward = (pelvis.matrix.to_quaternion() @ rest_inverse) @ Vector((0, -1, 0))
            if previous is not None:
                total += atan2(previous.cross(forward).z, previous.dot(forward))
            previous = forward
            if frame == phases["Pivot"]:
                pivot_start = pivot.tail.copy()
            if phases["Pivot"] <= frame <= phases["Back"]:
                assert (pivot.tail - pivot_start).length < .065, (clip, frame)
        assert abs(total - sign * 2 * pi) < .01, (clip, total)

    # A spin comes all the way round, the way it is named, and a boot that is down stays down while he runs over it: it
    # may pivot, but one end of it holds the turf.
    import moves
    pelvis = rig.pose.bones["Pelvis"]
    rest_inverse = pelvis.bone.matrix_local.to_quaternion().inverted()
    for clip, speed in moves.SPEEDS.items():
        action = bpy.data.actions[clip]
        rig.animation_data.action = action
        rig.animation_data.action_slot = action.slots[0]
        previous, total, before, worst = None, 0.0, {}, 0.0
        for frame in range(1, animation.CLIPS[clip]["frames"] + 2):
            scene.frame_set(frame)
            forward = (pelvis.matrix.to_quaternion() @ rest_inverse) @ Vector((0, -1, 0))
            if previous is not None:
                total += atan2(previous.cross(forward).z, previous.dot(forward))
            previous = forward
            for side, _ in SIDES:
                foot = rig.pose.bones[f"Foot.{side}"]
                transform = foot.matrix @ foot.bone.matrix_local.inverted()
                sole = [transform @ vertex for vertex in boots[side]]
                gone = Vector((0, speed * (frame - 1) / animation.FPS))
                ends = [point.xy - gone for point in (foot.head, foot.tail)]
                down = min(point.z for point in sole) < .004
                if down and before.get(side) is not None:
                    worst = max(worst, min((now - then).length for now, then in zip(ends, before[side])) * animation.FPS)
                before[side] = ends if down else None
        assert worst < .9, (clip, worst)
        if clip.startswith("Spin"):
            assert abs(total - (2 * pi if clip.endswith("Left") else -2 * pi)) < .1, (clip, total)
        print(f"M3_PLANTED {clip}: worst boot speed on the turf {worst:.2f} m/s at {speed:.1f} m/s")

    for clip, phase, minimum_reach in (("CarrierDive", "Reach", .18), ("TackleDive", "Impact", .05)):
        action = bpy.data.actions[clip]
        rig.animation_data.action = action
        rig.animation_data.action_slot = action.slots[0]
        scene.frame_set(animation.CLIPS[clip]["phases"][phase])
        helmet = rig.pose.bones["HelmetSocket"].head
        wrist = rig.pose.bones["HandSocket.R"].head
        assert helmet.y - wrist.y > minimum_reach, (clip, helmet.y - wrist.y)

    # Check whole-mesh turf clearance as the runner lands and at the lowest poses.
    depsgraph = bpy.context.evaluated_depsgraph_get()
    for clip, marker in (("Grounded", "Settle"), ("FallForward", "Settle"),
                         ("TackleDive", "Settle"), ("GetUp", "Push"),
                         ("WrapDriveFinish", "KneeDown"), ("WrapDriveFinish", "Settle"),
                         ("WrapDrivenDown", "HipDown"), ("WrapDrivenDown", "Settle"),
                         ("WrapDrivenDownRight", "HipDown"), ("WrapDrivenDownRight", "Settle"),
                         ("CarrierDive", "Land"), ("CarrierDive", "Settle"),
                         ("CarrierSlide", "HeelDown"), ("CarrierSlide", "Settle"),
                         ("CarrierSlideDown", "Settle")):
        action = bpy.data.actions[clip]
        rig.animation_data.action = action
        rig.animation_data.action_slot = action.slots[0]
        scene.frame_set(animation.CLIPS[clip]["phases"][marker])
        bpy.context.view_layer.update()
        low = mesh_floor(rig, depsgraph)
        assert low > -.01, (clip, marker, low)
        print(f"M3_MESH_FLOOR {clip} {marker}: lowest evaluated vertex {low:.4f} m")

    for clip in ("CarrierDive", "CarrierSlide", "TackleDive", "FallForward", "GetUp", "DiveExtended", "DivePylon", "DiveLow",
                 "DiveThroughContact", "DiveFailed", "DiveRecovery", "HurdlePartialContact", "HurdleFailed"):
        action = bpy.data.actions[clip]
        rig.animation_data.action = action
        rig.animation_data.action_slot = action.slots[0]
        floor = float("inf")
        for frame in range(1, animation.CLIPS[clip]["frames"] + 2):
            scene.frame_set(frame)
            low = mesh_floor(rig, depsgraph)
            assert low > -.01, (clip, frame, low)
            floor = min(floor, low)
        print(f"M3_TURF_SWEEP {clip}: lowest evaluated vertex {floor:.4f} m")


def mesh_floor(rig, depsgraph):
    low = float("inf")
    for child in rig.children:
        if child.type != "MESH":
            continue
        evaluated = child.evaluated_get(depsgraph)
        mesh = evaluated.to_mesh()
        low = min(low, min((evaluated.matrix_world @ vertex.co).z for vertex in mesh.vertices))
        evaluated.to_mesh_clear()
    return low


def glb_check(animation):
    path = EXPORT / "player-contact.glb"
    document, binary = read_glb(path)
    assert len(document["skins"]) == 1 and len(document["skins"][0]["joints"]) == 19
    assert len(document["meshes"]) == 1 and len(document["meshes"][0]["primitives"]) == 8
    triangles = check_surfaces(document)
    assert len(document["buffers"]) == 1 and "uri" not in document["buffers"][0]
    assert len(document["animations"]) == len(animation.CLIPS)
    nodes = document["nodes"]
    node_by_name = {node.get("name"): index for index, node in enumerate(nodes)}
    assert set(JOINTS) <= set(node_by_name)
    animation_by_name = {item["name"]: item for item in document["animations"]}
    assert set(animation_by_name) == set(animation.CLIPS)
    for name, spec in animation.CLIPS.items():
        item = animation_by_name[name]
        expected = spec["frames"] / animation.FPS
        durations = [max(value[0] for value in accessor(document, binary, sampler["input"]))
                     for sampler in item["samplers"]]
        assert close(max(durations), expected, 1e-4), (name, max(durations))
        assert len(item["channels"]) == 57, (name, len(item["channels"]))
        sampled = set()
        for channel in item["channels"]:
            count = document["accessors"][
                item["samplers"][channel["sampler"]]["input"]]["count"]
            assert count in (2, spec["frames"] + 1), (name, count)
            if count == spec["frames"] + 1:
                target = channel["target"]
                sampled.add((document["nodes"][target["node"]]["name"], target["path"]))
        bare = name.removesuffix("Left")
        if bare in SMALL_GESTURES:
            # Standing still, with fewer joints than a whole gesture takes.
            swap = str.maketrans("LR", "RL") if name != bare else {}
            assert sampled == {(joint[:-1] + joint[-1].translate(swap), "rotation") for joint in SMALL_GESTURES[bare]}, (name, sampled)
        elif name == "CarrierSlideDown" or name in HANDS_ONLY or bare in GESTURES:
            # A held slide breathes above the hips while the cleats stay planted, and these are hands over a held base.
            assert sampled == {(joint, "rotation") for joint in
                               ("Chest", "Head", "UpperArm.L", "Forearm.L", "UpperArm.R", "Forearm.R")}, (name, sampled)
        elif name in ("CarrierJukeLeft", "CarrierJukeRight", "CarrierSpinLeft", "CarrierSpinRight",
                      "CarrierStiffArm", "CarrierStiffArmRight", "CarrierTruck") or bare in FREE_ARM:
            # The ball arm stays fixed relative to the chest. Require the moving limbs and body.
            free, ball = "RL" if name == "CarrierStiffArmRight" or name in FREE_ARM else "LR"
            moving = ["Chest", "Head", f"UpperArm.{free}", f"Forearm.{free}"]
            moving.extend(f"{joint}.{side}" for joint in ("Thigh", "Shin", "Foot") for side, _ in SIDES)
            assert {(joint, "rotation") for joint in moving} <= sampled, (name, sampled)
            assert ("Pelvis", "translation") in sampled
            assert not {(f"UpperArm.{ball}", "rotation"), (f"Forearm.{ball}", "rotation")} & sampled
        else:
            assert len(sampled) >= 12, (name, sampled)
        print(f"M3_GLB_CLIP {name}: {expected:.3f} s, {len(sampled)} sampled channels, "
              f"{len(item['channels']) - len(sampled)} constant channels")
        for channel in item["channels"]:
            assert channel["target"]["node"] in document["skins"][0]["joints"]
        for target_name in ("Root", "HandSocket.R", "HandSocket.L", "HelmetSocket"):
            for channel in item["channels"]:
                if channel["target"]["node"] != node_by_name[target_name]:
                    continue
                channel_path = channel["target"]["path"]
                values = accessor(document, binary, item["samplers"][channel["sampler"]]["output"])
                if channel_path == "scale":
                    continue
                deviation = max(max(abs(value[index] - values[0][index]) for index in range(len(value)))
                                for value in values)
                assert deviation < 1e-5, (name, target_name, channel_path, deviation)
                if channel_path == "translation" and target_name == "Root":
                    assert max(Vector(value).length for value in values) < 1e-6
    materials = [material["name"] for material in document["materials"]]
    assert len(materials) == 8 and "Jersey" in materials and "Helmet" in materials
    print(f"M3_GLB_PASS: 19-joint skin, 8 material primitives, {len(animation.CLIPS)} clips, "
          f"{triangles} triangles, embedded textile map, {path.stat().st_size} bytes; materials {materials}")
    print("M3_CHECKS_PASS")


def main():
    sys.dont_write_bytecode = True
    sys.path.insert(0, str(SOURCE))
    import animation
    source_check(animation)
    glb_check(animation)


if __name__ == "__main__":
    main()
