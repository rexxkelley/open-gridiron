"""Append the M1 practice rig and mesh, author the M3 contact library, export.

The M1 source is read-only input.  Appending copies its objects into this M3
source exactly as the M2 action build does; the M1 action datablocks are removed
and replaced with the M3 contact actions.  The saved .blend keeps every
editable mesh part, the 19-joint PracticeHumanoid rig and the action datablocks.
The GLB joins the parts into one skinned mesh with the same exporter settings as
M2 and embeds every action.

While authoring, ``-- --only Clip,Clip --out preview.glb`` bakes just those clips
into a preview GLB (no .blend is saved, the shipped export is untouched); view it
with the client's ``--tackle-lab --clips preview.glb``.
"""

from pathlib import Path
import sys

import addon_utils
import bmesh
import bpy
from mathutils import Vector

SOURCE = Path(__file__).resolve().parent
M1_BLEND = SOURCE.parent / "m1" / "player.blend"
EXPORT = SOURCE.parents[1] / "export" / "m3"
SIDES = (("L", 1), ("R", -1))


def gltf_version():
    for module in addon_utils.modules():
        if module.__name__ == "io_scene_gltf2":
            return ".".join(str(part) for part in module.bl_info.get("version", ()))
    return "unknown"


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


def export(rig, target=None):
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
    target = target or EXPORT / "player-contact.glb"
    bpy.ops.export_scene.gltf(
        filepath=str(target), export_format="GLB", use_selection=True,
        export_yup=True, export_animations=True, export_animation_mode="ACTIONS",
        export_frame_range=False, export_force_sampling=True, export_anim_slide_to_zero=True,
        export_def_bones=False, export_extras=True, export_tangents=True, export_morph=True, export_morph_normal=True,
    )
    print(f"M3_CONTACT_EXPORTED: {len(mesh.data.polygons)} faces, "
          f"{len(mesh.data.vertices)} vertices, {target.stat().st_size} bytes")


def main():
    sys.dont_write_bytecode = True
    sys.path.insert(0, str(SOURCE))
    import animation

    options = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    preview = Path(options[options.index("--out") + 1]) if "--out" in options else None
    if preview:
        wanted = options[options.index("--only") + 1].split(",")
        for name in [name for name in animation.CLIPS if name not in wanted]:
            del animation.CLIPS[name]

    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.unit_settings.system = "METRIC"
    scene.unit_settings.scale_length = 1
    scene.render.fps = animation.FPS
    scene.frame_start = 1
    scene.frame_end = 1 + max(spec["frames"] for spec in animation.CLIPS.values())
    scene["m3_asset_id"] = "m3.player-contact"
    scene["m3_rig_source"] = "content/assets/source/m1/player.blend"
    scene["m3_fps"] = animation.FPS
    scene["m3_clip_count"] = len(animation.CLIPS)
    scene["m3_author"] = "OpenGridiron technical art, AI-assisted under reproducible scripts"
    scene["m3_license"] = "CC BY 4.0"
    rig = append_m1()
    boots = boot_vertices(rig)
    # Every bone solve updates the scene; without the skinned meshes in it the bake takes seconds, not minutes.
    meshes = [obj for obj in scene.objects if obj.type == "MESH"]
    for mesh in meshes:
        mesh.hide_viewport = True
    errors = animation.animate(rig, boots)
    for mesh in meshes:
        mesh.hide_viewport = False
    if preview:
        apply_modifiers(rig)
        export(rig, preview)
        return

    for screen in bpy.data.screens:
        for area in screen.areas:
            if area.type == "VIEW_3D":
                space = area.spaces.active
                space.shading.color_type = "MATERIAL"
                space.region_3d.view_location = (0, -.2, .9)
                space.region_3d.view_rotation = Vector((-.52, 1, -.18)).to_track_quat("-Z", "Y")
                space.region_3d.view_distance = 3.2
    bpy.context.preferences.filepaths.save_version = 0
    bpy.ops.wm.save_as_mainfile(filepath=str(SOURCE / "player-contact.blend"), compress=True)

    print(f"M3_TOOLCHAIN: Blender {bpy.app.version_string} build {bpy.app.build_hash.decode()}, "
          f"glTF I/O {gltf_version()}, {animation.FPS} FPS")
    for name, spec in animation.CLIPS.items():
        print(f"M3_CLIP {name}: {spec['frames'] / animation.FPS:.3f} s, "
              f"{spec['frames']} frames, loop={spec['loop']}, "
              f"phases={spec['phases']}, max wrist error {errors[name]:.4f} m")
    apply_modifiers(rig)
    export(rig)


if __name__ == "__main__":
    main()
