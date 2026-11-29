"""Append the M1 practice rig and mesh, author M2 actions and export the library.

The M1 source is read-only input. Appending copies its objects into the M2 source;
the M1 actions are removed and replaced by the gameplay actions in animation.py.
The saved M2 .blend keeps every editable mesh part, the 19-joint PracticeHumanoid
rig and the eight action datablocks. The GLB joins the parts into one skinned mesh.
"""

from pathlib import Path
import sys

import bmesh
import bpy
from mathutils import Vector

SOURCE = Path(__file__).resolve().parent
M1_BLEND = SOURCE.parent / "m1" / "player.blend"
EXPORT = SOURCE.parents[1] / "export" / "m2"
SIDES = (("L", 1), ("R", -1))


def append_m1():
    with bpy.data.libraries.load(str(M1_BLEND), link=False) as (available, loaded):
        loaded.objects = list(available.objects)
    collection = bpy.context.collection
    for obj in loaded.objects:
        collection.objects.link(obj)
    rig = bpy.data.objects["PlayerRig"]
    rig.animation_data_clear()
    for action in list(bpy.data.actions):
        bpy.data.actions.remove(action)
    for bone in rig.pose.bones:
        bone.rotation_mode = "QUATERNION"
    return rig


def boot_vertices(rig):
    boots = {side: [] for side, _ in SIDES}
    for child in rig.children:
        if child.type != "MESH":
            continue
        for side, _ in SIDES:
            if child.vertex_groups.get(f"Foot.{side}"):
                ankle = rig.data.bones[f"Foot.{side}"].head_local
                boots[side].extend(vertex.co - ankle for vertex in child.data.vertices)
    assert all(boots[side] for side, _ in SIDES)
    return boots


def apply_modifiers(rig):
    bpy.ops.object.select_all(action="DESELECT")
    for child in list(rig.children):
        if child.type != "MESH":
            continue
        bpy.context.view_layer.objects.active = child
        for modifier in list(child.modifiers):
            if modifier.type != "ARMATURE":
                bpy.ops.object.modifier_apply(modifier=modifier.name)


def export(rig):
    bpy.ops.object.select_all(action="DESELECT")
    parts = [child for child in rig.children if child.type == "MESH"]
    for part in parts:
        part.select_set(True)
    # Join onto a part that carries the build shape keys (Heavy, Lean, Pads) so they survive.
    bpy.context.view_layer.objects.active = next(
        (part for part in parts if part.data.shape_keys and "Pads" in part.data.shape_keys.key_blocks and
         "Heavy" in part.data.shape_keys.key_blocks), parts[0])
    bpy.ops.object.join()
    mesh = bpy.context.object
    mesh.name = "PlayerMesh"
    mesh.data.name = "PlayerMesh"
    # Triangulate in BMesh, which keeps shape key layers (a modifier cannot be applied with shape keys).
    combined = bmesh.new()
    combined.from_mesh(mesh.data)
    bmesh.ops.triangulate(combined, faces=combined.faces[:])
    combined.to_mesh(mesh.data)
    combined.free()
    bpy.ops.object.select_all(action="DESELECT")
    mesh.select_set(True)
    rig.select_set(True)
    bpy.context.view_layer.objects.active = rig
    EXPORT.mkdir(parents=True, exist_ok=True)
    bpy.ops.export_scene.gltf(
        filepath=str(EXPORT / "player-actions.glb"), export_format="GLB", use_selection=True,
        export_yup=True, export_animations=True, export_animation_mode="ACTIONS",
        export_frame_range=False, export_force_sampling=True, export_anim_slide_to_zero=True,
        export_def_bones=False, export_extras=True, export_tangents=True, export_morph=True, export_morph_normal=True,
    )
    print(f"M2_ACTIONS_EXPORTED: {len(mesh.data.polygons)} faces, {len(mesh.data.vertices)} vertices")


def main():
    sys.dont_write_bytecode = True
    sys.path.insert(0, str(SOURCE))
    import animation

    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.unit_settings.system = "METRIC"
    scene.unit_settings.scale_length = 1
    scene.render.fps = animation.FPS
    scene.frame_start, scene.frame_end = 1, 61
    scene["m2_asset_id"] = "m2.player-actions"
    scene["m2_rig_source"] = "content/assets/source/m1/player.blend"
    rig = append_m1()
    boots = boot_vertices(rig)
    errors = animation.animate(rig, boots)

    for screen in bpy.data.screens:
        for area in screen.areas:
            if area.type == "VIEW_3D":
                space = area.spaces.active
                space.shading.color_type = "MATERIAL"
                space.region_3d.view_location = (0, 0, .96)
                space.region_3d.view_rotation = Vector((-.52, 1, -.18)).to_track_quat("-Z", "Y")
                space.region_3d.view_distance = 3.0
    bpy.context.preferences.filepaths.save_version = 0
    bpy.ops.wm.save_as_mainfile(filepath=str(SOURCE / "player-actions.blend"), compress=True)

    for name, error in errors.items():
        print(f"M2_ACTION_REACH {name}: max wrist target error {error:.4f} m")
    apply_modifiers(rig)
    export(rig)


if __name__ == "__main__":
    main()
