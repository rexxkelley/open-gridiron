"""Check the saved Blender source and the raw glTF data without reorienting it."""

import json
from pathlib import Path
import struct

import bpy
from mathutils import Vector


EXPORT = Path(__file__).resolve().parents[2] / "export" / "m0-a"
ORIGIN = (0, 0, 0)


def near(value, expected):
    assert (Vector(value) - Vector(expected)).length < 0.0001, (value, expected)


def limits(name):
    obj = bpy.data.objects[name]
    points = [obj.matrix_world @ Vector(corner) for corner in obj.bound_box]
    return tuple(tuple(extreme(point[axis] for point in points) for axis in range(3))
                 for extreme in (min, max))


def glb(name):
    with (EXPORT / f"{name}.glb").open("rb") as file:
        magic, version, _ = struct.unpack("<4sII", file.read(12))
        size, kind = struct.unpack("<I4s", file.read(8))
        assert (magic, version, kind) == (b"glTF", 2, b"JSON")
        return json.loads(file.read(size))


def check_source():
    scene = bpy.context.scene
    assert scene.unit_settings.system == "METRIC" and scene.unit_settings.scale_length == 1
    scene.frame_set(1)
    lo, hi = limits("MeterCube")
    near(Vector(hi) - Vector(lo), (1, 1, 1))
    near(lo, (-1.15, 0.15, 0))
    for name, position in (("GroundOrigin", ORIGIN), ("ForwardTip", (0, -1, 0)), ("LeftTip", (1, 0, 0))):
        near(bpy.data.objects[name].location, position)
    rig = bpy.data.objects["PlayerRig"]
    near(rig.matrix_world.translation, ORIGIN)
    near(rig.scale, (1, 1, 1))
    near(rig.data.bones["Root"].head_local, ORIGIN)
    assert len(rig.data.bones) == 19
    for side in ("L", "R"):
        assert abs(limits(f"Sole.{side}")[0][2]) < 0.0001
    assert abs(limits("Helmet")[1][2] - 1.9) < 0.0001
    chest = rig.pose.bones["Chest"]
    assert abs(chest.rotation_euler.x) < 0.0001
    scene.frame_set(31)
    assert abs(chest.rotation_euler.x) > 0.05
    scene.frame_set(61)
    assert abs(chest.rotation_euler.x) < 0.0001
    print("Blender source: 1 m cube; ground (0,0,0); forward -Y; left +X; 1.9 m rig; Idle changes chest.")


def check_exports():
    data = glb("calibration")
    nodes = {node["name"]: node for node in data["nodes"]}
    for name, position in (("GroundOrigin", ORIGIN), ("ForwardTip", (0, 0, 1)), ("LeftTip", (1, 0, 0))):
        assert "matrix" not in nodes[name]
        near(nodes[name].get("translation", ORIGIN), position)
    for name, low, high in (
        ("MeterCube", (-1.15, 0, -1.15), (-0.15, 1, -0.15)),
        ("ForwardArrow", (-0.09, 0.015, 0.16), (0.09, 0.015, 1)),
        ("LeftArrow", (0.16, 0.015, -0.09), (1, 0.015, 0.09)),
    ):
        node = nodes[name]
        assert not {"matrix", "rotation", "scale"}.intersection(node)
        primitive, = data["meshes"][node["mesh"]]["primitives"]
        points = data["accessors"][primitive["attributes"]["POSITION"]]
        offset = Vector(node.get("translation", ORIGIN))
        near(Vector(points["min"]) + offset, low)
        near(Vector(points["max"]) + offset, high)
        assert "material" in primitive
    data = glb("player")
    assert len(data["skins"][0]["joints"]) == 19
    root = next(node for node in data["nodes"] if node["name"] == "PlayerGroundOrigin")
    near(root.get("translation", ORIGIN), ORIGIN)
    idle, = data["animations"]
    assert idle["name"] == "Idle"
    duration = max(data["accessors"][sampler["input"]]["max"][0] for sampler in idle["samplers"])
    assert abs(duration - 2) < 0.0001, duration
    print(f'Raw GLB: {data["asset"]["generator"]}; 1 m cube; ground (0,0,0); forward +Z; left +X; 19 joints; Idle {duration:.3f} s.')


check_source()
check_exports()
