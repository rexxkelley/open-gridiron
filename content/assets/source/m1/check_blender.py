"""Check source weights, contact and loop seams, and the exported GLB structure."""

import json
from pathlib import Path
import struct
import sys

import bmesh
import bpy

SOURCE = Path(__file__).resolve().parent
sys.dont_write_bytecode = True
sys.path.insert(0, str(SOURCE))
from locomotion import GAITS, SIDES, TRANSITIONS
from player_surface_checks import check_surfaces


def check():
    rig = bpy.data.objects["PlayerRig"]
    scene = bpy.context.scene
    assert scene.unit_settings.system == "METRIC" and scene.unit_settings.scale_length == 1
    assert scene.render.fps == 60
    assert len(rig.data.bones) == 19
    assert all(bone.use_deform != ("Socket" in bone.name) for bone in rig.data.bones)
    assert rig.data.bones["Root"].head_local.length == 0
    pants = bmesh.new()
    try:
        pants.from_mesh(bpy.data.objects["Padded game pants"].data)
        assert all(edge.is_manifold or edge.is_boundary for edge in pants.edges), "Pants shell must be clean"
        # One connected shell: both legs share a welded crotch and seat.
        pants.verts.ensure_lookup_table()
        seen, stack = set(), [pants.verts[0]]
        while stack:
            vertex = stack.pop()
            if vertex.index not in seen:
                seen.add(vertex.index)
                stack.extend(edge.other_vert(vertex) for edge in vertex.link_edges)
        assert len(seen) == len(pants.verts), "The pants must share a welded crotch and waist"
    finally:
        pants.free()
    boots = {side: [] for side, _ in SIDES}
    for obj in rig.children:
        assert obj.type == "MESH" and obj.modifiers.get("Skin").object == rig
        for vertex in obj.data.vertices:
            assert abs(sum(g.weight for g in vertex.groups) - 1) < 1e-6
            assert all(rig.data.bones[obj.vertex_groups[g.group].name].use_deform for g in vertex.groups)
        for side, _ in SIDES:
            if obj.vertex_groups.get(f"Foot.{side}"):
                boots[side].extend(v.co.copy() for v in obj.data.vertices)

    frames = {"Idle": 60, **{name: row[0] for name, row in GAITS.items()},
              **{name: row[0] for name, row in TRANSITIONS.items()}}
    for name, count in frames.items():
        count *= 2
        action = bpy.data.actions[name]
        rig.animation_data.action = action
        rig.animation_data.action_slot = action.slots[0]
        assert tuple(action.frame_range) == (1, count + 1)
        first_pose = {}
        lowest, contact_error, highest = 1, 0, 0
        for step in range(count + 1):
            scene.frame_set(step + 1)
            root = rig.pose.bones["Root"]
            assert root.head.length < 1e-6 and root.rotation_quaternion.angle < 1e-6
            separation = rig.pose.bones["Foot.L"].head.x - rig.pose.bones["Foot.R"].head.x
            if name.startswith("Strafe"):
                assert .12 <= separation <= 1.25, (name, step, separation)
            elif name in ("Walk", "Jog", "Run", "Sprint"):
                assert separation >= .22, (name, step, separation)
            for bone in rig.pose.bones:
                pose = bone.matrix.copy()
                if step == 0:
                    first_pose[bone.name] = pose
                if step == count and name not in TRANSITIONS:
                    assert max(abs(a - b) for actual, first in zip(pose, first_pose[bone.name])
                               for a, b in zip(actual, first)) < 1e-5, (name, bone.name)
            for side, sign in SIDES:
                foot = rig.pose.bones[f"Foot.{side}"]
                transform = foot.matrix @ foot.bone.matrix_local.inverted()
                height = min((transform @ vertex).z for vertex in boots[side])
                lowest, highest = min(lowest, height), max(highest, height)
                if name in GAITS:
                    phase = (step / count + (0 if sign == 1 else .5)) % 1
                    contact = phase <= GAITS[name][2]
                else:
                    contact = name == "Idle"
                if contact:
                    contact_error = max(contact_error, abs(height))
        assert lowest > -.001 and contact_error < .001, (name, lowest, contact_error)
        assert name == "Idle" or highest > .07, (name, highest)
        print(f"{name}: sampled sole Z {lowest:.5f} to {highest:.5f} m; stance error {contact_error:.5f} m")

    glb = SOURCE.parents[1] / "export" / "m1" / "player.glb"
    contents = glb.read_bytes()
    magic, version, length, json_length, chunk = struct.unpack_from("<4sIII4s", contents)
    assert (magic, version, length, chunk) == (b"glTF", 2, len(contents), b"JSON")
    exported = json.loads(contents[20:20 + json_length])
    assert len(exported["meshes"]) == len(exported["skins"]) == len(exported["buffers"]) == 1
    assert "uri" not in exported["buffers"][0]
    assert len(exported["skins"][0]["joints"]) == 19
    assert {clip["name"] for clip in exported["animations"]} == set(frames)
    primitives = exported["meshes"][0]["primitives"]
    assert len(primitives) == 8
    assert all({"JOINTS_0", "WEIGHTS_0"} <= part["attributes"].keys() for part in primitives)
    triangles = check_surfaces(exported)
    print(f"M1_PLAYER_BLENDER_PASS: {len(primitives)} surfaces, {triangles} triangles, {len(contents)} bytes")


check()
