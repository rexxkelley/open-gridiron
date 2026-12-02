"""Verify the M2 football and gameplay-action sources plus their raw GLBs."""

import json
from math import isclose
from pathlib import Path
import struct
import sys

import bpy
from mathutils import Vector

SOURCE = Path(__file__).resolve().parent
sys.dont_write_bytecode = True
sys.path.insert(0, str(SOURCE.parent / "m1"))
from player_surface_checks import check_surfaces

EXPORT = SOURCE.parents[1] / "export" / "m2"
SIDES = (("L", 1), ("R", -1))
CLIPS = {
    "PreSnap": (60, True, 2.0),
    "ReceiveSnap": (24, False, 0.8),
    "Dropback": (36, False, 1.2),
    "Carry": (24, True, 0.8),
    "Throw": (30, False, 1.0),
    "ThrowBullet": (24, False, 0.8),
    "ThrowLob": (33, False, 1.1),
    "ThrowRunLeft": (21, False, 0.7),
    "ThrowRunRight": (21, False, 0.7),
    "CatchRun": (36, False, 1.2),
    "CatchHigh": (27, False, 0.9),
    "CatchLow": (27, False, 0.9),
}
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


def bounds(points):
    return (Vector((min(point.x for point in points), min(point.y for point in points),
                    min(point.z for point in points))),
            Vector((max(point.x for point in points), max(point.y for point in points),
                    max(point.z for point in points))))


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


def node_matrix(document, node):
    if "matrix" in node:
        m = node["matrix"]
        return ((m[0], m[4], m[8], m[12]), (m[1], m[5], m[9], m[13]),
                (m[2], m[6], m[10], m[14]), (m[3], m[7], m[11], m[15]))
    translation = node.get("translation", (0, 0, 0))
    rotation = node.get("rotation", (0, 0, 0, 1))
    scale = node.get("scale", (1, 1, 1))
    x, y, z, w = rotation
    r = ((1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w), 0),
         (2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w), 0),
         (2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y), 0),
         (0, 0, 0, 1))
    return tuple(tuple(r[row][column] * scale[column] for column in range(3)) + (translation[row],)
                 for row in range(3)) + ((0, 0, 0, 1),)


def transform(matrix, point):
    return Vector((sum(matrix[row][column] * (point[column] if column < 3 else 1)
                       for column in range(4)) for row in range(3)))


def world_matrices(document):
    matrices = {}
    scene = document["scenes"][document.get("scene", 0)]
    pending = [(index, ((1, 0, 0, 0), (0, 1, 0, 0), (0, 0, 1, 0), (0, 0, 0, 1)))
               for index in scene["nodes"]]
    while pending:
        index, parent = pending.pop()
        matrix = node_matrix(document, document["nodes"][index])
        combined = tuple(tuple(sum(parent[row][k] * matrix[k][column] for k in range(4))
                               for column in range(4)) for row in range(4))
        matrices[index] = combined
        pending.extend((child, combined) for child in document["nodes"][index].get("children", []))
    return matrices


def football_check():
    bpy.ops.wm.open_mainfile(filepath=str(SOURCE / "football.blend"))
    scene = bpy.context.scene
    assert scene.unit_settings.system == "METRIC" and scene.unit_settings.scale_length == 1
    meshes = [obj for obj in scene.objects if obj.type == "MESH"]
    assert len(meshes) >= 17
    materials = {material.name for material in bpy.data.materials}
    assert materials == {"FootballLeather", "FootballPanelSeam", "FootballStripe",
                         "FootballLaceBed", "FootballLace"}
    for obj in meshes:
        assert obj.location.length < 1e-9 and obj.scale == Vector((1, 1, 1))
    body = bpy.data.objects["Football leather"]
    body_min, body_max = bounds([vertex.co for vertex in body.data.vertices])
    assert close(body_min.x, -body_max.x) and close(body_min.y, -body_max.y)
    assert close(body_min.z, -body_max.z)
    assert close(body_max.y - body_min.y, .280, 2e-3)
    assert close(body_max.x - body_min.x, .169, 1e-3)
    assert close(body_max.z - body_min.z, .169, 1e-3)
    laces = [obj for obj in meshes if obj.name.startswith("Football lace ")
             and "bed" not in obj.name and "rail" not in obj.name]
    assert len(laces) == 9
    points = [vertex.co for obj in laces for vertex in obj.data.vertices]
    assert min(point.z for point in points) > .075
    stripes = [obj for obj in meshes if obj.name.startswith("Football stripe")]
    assert len(stripes) == 4

    document, binary = read_glb(EXPORT / "football.glb")
    assert len(document["meshes"]) == 1 and len(document["meshes"][0]["primitives"]) == 5
    assert not document.get("animations") and not document.get("skins") and not document.get("images")
    assert len(document["buffers"]) == 1 and "uri" not in document["buffers"][0]
    matrices = world_matrices(document)
    node_index = next(index for index, node in enumerate(document["nodes"]) if "mesh" in node)
    positions = []
    primitive_bounds = {}
    for primitive in document["meshes"][0]["primitives"]:
        accessor_data = document["accessors"][primitive["attributes"]["POSITION"]]
        for corner in ((accessor_data["min"][0], accessor_data["min"][1], accessor_data["min"][2]),
                       (accessor_data["min"][0], accessor_data["min"][1], accessor_data["max"][2]),
                       (accessor_data["min"][0], accessor_data["max"][1], accessor_data["min"][2]),
                       (accessor_data["min"][0], accessor_data["max"][1], accessor_data["max"][2]),
                       (accessor_data["max"][0], accessor_data["min"][1], accessor_data["min"][2]),
                       (accessor_data["max"][0], accessor_data["min"][1], accessor_data["max"][2]),
                       (accessor_data["max"][0], accessor_data["max"][1], accessor_data["min"][2]),
                       (accessor_data["max"][0], accessor_data["max"][1], accessor_data["max"][2])):
            positions.append(transform(matrices[node_index], corner))
        primitive_bounds[document["materials"][primitive["material"]]["name"]] = accessor_data
    low, high = bounds(positions)
    assert close(low.z, -.140, 1e-3) and close(high.z, .140, 1e-3)
    leather = primitive_bounds["FootballLeather"]
    assert close(leather["min"][0], -.0845, 1e-3) and close(leather["max"][0], .0845, 1e-3)
    assert close(leather["min"][1], -.0845, 1e-3) and close(leather["max"][1], .0845, 1e-3)
    assert low.x > -.090 and high.x < .090 and low.y > -.090 and high.y < .090
    lace = primitive_bounds["FootballLace"]
    assert lace["min"][1] > .080 and lace["max"][1] < .090
    assert len(document["materials"]) == 5
    print(f"M2_FOOTBALL_BLENDER_PASS: 5 materials, long axis {high.z - low.z:.3f} m, "
          f"leather diameter {leather['max'][0] - leather['min'][0]:.3f} m, origin centred")


def boot_vertices(rig):
    boots = {side: [] for side, _ in SIDES}
    for child in rig.children:
        if child.type != "MESH":
            continue
        for side, _ in SIDES:
            if child.vertex_groups.get(f"Foot.{side}"):
                boots[side].extend(vertex.co.copy() for vertex in child.data.vertices)
    return boots


def action_check():
    bpy.ops.wm.open_mainfile(filepath=str(SOURCE / "player-actions.blend"))
    scene = bpy.context.scene
    assert scene.unit_settings.system == "METRIC" and scene.unit_settings.scale_length == 1
    assert scene.render.fps == 30
    rig = bpy.data.objects["PlayerRig"]
    assert len(rig.data.bones) == 19
    assert {bone.name for bone in rig.data.bones} == set(JOINTS)
    for name, parent in PARENTS.items():
        actual = rig.data.bones[name].parent
        assert (actual.name if actual else None) == parent, name
    assert rig.location.length < 1e-9 and rig.scale == Vector((1, 1, 1))
    assert {action.name for action in bpy.data.actions} == set(CLIPS)
    boots = boot_vertices(rig)
    for action_name, (frames, cyclic, duration) in CLIPS.items():
        action = bpy.data.actions[action_name]
        rig.animation_data.action = action
        rig.animation_data.action_slot = action.slots[0]
        assert tuple(action.frame_range) == (1, frames + 1), action_name
        assert isclose((action.frame_range[1] - action.frame_range[0]) / 30, duration)
        first_pose = None
        ground_min = 1e9
        root_drift = 0.0
        socket_motion = 0.0
        hand_path = []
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
            hand_path.append(rig.pose.bones["HandSocket.R"].matrix.translation.copy())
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
        travel = max((point - hand_path[0]).length for point in hand_path)
        heights = [point.z for point in hand_path]
        if action_name == "ReceiveSnap":
            assert travel > .15
        if action_name.startswith("Throw") or action_name == "CatchRun":
            assert travel > .25
        if action_name.startswith("Throw"):
            # The client fits the ball to the simulation's release origin on the release frame (0.20 m ahead,
            # 0.16 m right, 82% of the height). The authored wrist meets it, so the presented arm is the authored
            # one: well ahead of the shoulder, elbow up and forearm rising, after a cocked ball behind the ear.
            release = {"Throw": 12, "ThrowBullet": 10, "ThrowLob": 14}.get(action_name, 11)
            assert action.pose_markers["Release"].frame == release
            point = hand_path[release - 1]
            cocked = max(p.z for p in hand_path[:release - 1])
            scene.frame_set(release)
            shoulder = rig.pose.bones["UpperArm.R"]
            forearm = rig.pose.bones["Forearm.R"]
            target = Vector((-.165, -.17, 1.483))
            assert (point - target).length < .03, (action_name, point, target)
            assert shoulder.head.y - point.y > .28, (action_name, shoulder.head.y - point.y)
            assert forearm.head.z > shoulder.head.z - .13, (action_name, forearm.head.z, shoulder.head.z)
            assert point.z > forearm.head.z + .08, (action_name, point.z, forearm.head.z)
            assert cocked > (1.64 if action_name == "ThrowLob" else 1.55), (action_name, cocked)
            plant = "R" if action_name == "ThrowRunRight" else "L"
            foot = rig.pose.bones[f"Foot.{plant}"]
            deform = foot.matrix @ foot.bone.matrix_local.inverted()
            assert abs(min((deform @ vertex).z for vertex in boots[plant])) < .005, action_name
            if action_name.startswith("ThrowRun"):
                scene.frame_set(6)
                assert rig.pose.bones["HandSocket.R"].head.z > forearm.head.z + .08, action_name
            print(f"M2_RELEASE {action_name}: frame {release}, wrist {(point - target).length * 100:.1f} cm from "
                  f"the release target, cocked wrist height {cocked:.3f} m")
        if action_name == "CatchHigh":
            assert max(heights) > 1.75
        if action_name == "CatchLow":
            assert min(heights) < .8
        print(f"M2_ACTION_SOURCE_PASS {action_name}: {duration:.3f} s, root drift {root_drift:.6f} m, "
              f"right-hand travel {travel:.3f} m, lowest sole {ground_min:.4f} m")

    document, binary = read_glb(EXPORT / "player-actions.glb")
    assert len(document["skins"]) == 1 and len(document["skins"][0]["joints"]) == 19
    assert len(document["meshes"]) == 1 and len(document["meshes"][0]["primitives"]) == 8
    triangles = check_surfaces(document)
    assert len(document["buffers"]) == 1 and "uri" not in document["buffers"][0]
    assert len(document["animations"]) == len(CLIPS)
    nodes = document["nodes"]
    node_by_name = {node.get("name"): index for index, node in enumerate(nodes)}
    assert set(JOINTS) <= set(node_by_name)
    animation_by_name = {animation["name"]: animation for animation in document["animations"]}
    assert set(animation_by_name) == set(CLIPS)
    for name, animation in animation_by_name.items():
        expected = CLIPS[name][2]
        durations = []
        for sampler in animation["samplers"]:
            times = [value[0] for value in accessor(document, binary, sampler["input"])]
            durations.append(max(times))
        assert close(max(durations), expected, 1e-4), (name, max(durations))
        assert len(animation["channels"]) == 57
        for channel in animation["channels"]:
            node = channel["target"]["node"]
            assert node in document["skins"][0]["joints"]
        for target_name in ("Root", "HandSocket.R", "HandSocket.L", "HelmetSocket"):
            for channel in animation["channels"]:
                if channel["target"]["node"] != node_by_name[target_name]:
                    continue
                path = channel["target"]["path"]
                values = accessor(document, binary, animation["samplers"][channel["sampler"]]["output"])
                if path == "scale":
                    continue
                deviation = max(max(abs(value[i] - values[0][i]) for i in range(len(value)))
                                for value in values)
                assert deviation < 1e-5, (name, target_name, path, deviation)
                if path == "translation" and target_name == "Root":
                    assert max(Vector(value).length for value in values) < 1e-6
    print(f"M2_ACTIONS_GLB_PASS: M1 19-joint hierarchy, {len(CLIPS)} clips, 5 stationary sockets, "
          f"{triangles} triangles, embedded textile map")
    print("M2_CHECKS_PASS")


def main():
    football_check()
    action_check()


if __name__ == "__main__":
    main()
