"""Render frame strips from the saved football action libraries without saving the scene.

Run with Blender in background mode from the repository root. After -- give an
output directory and, optionally, the names of the clips to render.
"""

from math import pi
from pathlib import Path
import sys

import bpy
from mathutils import Vector

SOURCE = Path(__file__).resolve().parent
M2 = ("Throw", "ThrowBullet", "ThrowLob", "ThrowRunLeft", "ThrowRunRight")
M3 = ("CarrierJukeLeft", "CarrierJukeRight", "CarrierSpinLeft", "CarrierSpinRight",
      "CarrierStiffArm", "CarrierTruck", "CarrierDive", "CarrierSlide", "CarrierSlideDown",
      "TackleWrap", "TackleDive", "TackleDrive", "TackleMiss", "FallForward", "Grounded", "GetUp")


def duplicate_pose(template, frame, location, rotation):
    bpy.context.scene.frame_set(frame)
    copy = template.copy()
    copy.hide_render = False
    copy.animation_data_clear()
    bpy.context.collection.objects.link(copy)
    for bone in copy.pose.bones:
        bone.matrix_basis = template.pose.bones[bone.name].matrix_basis.copy()
    copy.location = location
    copy.rotation_mode = "XYZ"
    copy.rotation_euler.z = rotation
    meshes = []
    for part in template.children:
        if part.type != "MESH":
            continue
        mesh = part.copy()
        mesh.hide_render = False
        bpy.context.collection.objects.link(mesh)
        mesh.parent = copy
        mesh.matrix_parent_inverse = part.matrix_parent_inverse.copy()
        mesh.matrix_basis = part.matrix_basis.copy()
        for modifier in mesh.modifiers:
            if modifier.type == "ARMATURE":
                modifier.object = copy
        meshes.append(mesh)
    return [*meshes, copy]


def review(library, output, names):
    bpy.ops.wm.open_mainfile(filepath=str(SOURCE / library))
    template = bpy.data.objects["PlayerRig"]
    scene = bpy.context.scene
    scene.render.engine = "BLENDER_WORKBENCH"
    shade = scene.display.shading
    shade.light = "STUDIO"
    shade.color_type = "MATERIAL"
    shade.show_cavity = True
    shade.cavity_type = "BOTH"
    shade.show_shadows = True
    floor_material = bpy.data.materials.new("Turf reference")
    floor_material.diffuse_color = (.071, .101, .09, 1)
    floor_mesh = bpy.data.meshes.new("Turf reference")
    floor_mesh.from_pydata([(-1.34, -.90, 0), (1.34, -.90, 0),
                            (1.34, .75, 0), (-1.34, .75, 0)], [], [(0, 1, 2, 3)])
    floor_mesh.materials.append(floor_material)
    bpy.ops.object.camera_add(location=(0, -14, 7.1))
    camera = bpy.context.object
    target = Vector((0, 0, 2.1))
    camera.rotation_euler = (target - camera.location).to_track_quat("-Z", "Y").to_euler()
    camera.data.type = "ORTHO"
    scene.camera = camera
    scene.render.image_settings.file_format = "PNG"
    scene.render.resolution_percentage = 100
    for name in names:
        if name not in bpy.data.actions:
            continue
        action = bpy.data.actions[name]
        template.animation_data.action = action
        template.animation_data.action_slot = action.slots[0]
        last = round(action.frame_range[1])
        frames = {1, last, *[1 + round((last - 1) * i / 5) for i in range(1, 5)]}
        frames.update(marker.frame for marker in action.pose_markers)
        frames = sorted(frames)
        clones = []
        front_yaw = .47 if name.startswith("Throw") else -.44
        for index, frame in enumerate(frames):
            x = (index - (len(frames) - 1) / 2) * 2.85
            for height, yaw in ((2.45, front_yaw), (0, pi / 2)):
                clones.extend(duplicate_pose(template, frame, (x, 0, height), yaw))
                tile = bpy.data.objects.new("Turf reference", floor_mesh)
                bpy.context.collection.objects.link(tile)
                tile.location = (x, 0, height - .004)
                clones.append(tile)
        template.hide_render = True
        for child in template.children:
            child.hide_render = True
        camera.data.ortho_scale = 2.85 * len(frames)
        scene.render.resolution_x = 230 * len(frames)
        scene.render.resolution_y = 424
        scene.render.filepath = str(output / f"{name}.png")
        bpy.ops.render.render(write_still=True)
        print(f"FOOTBALL_FRAME_REVIEW {name}: {frames}; top=front three-quarter, bottom=right side")
        for obj in clones:
            bpy.data.objects.remove(obj, do_unlink=True)


if __name__ == "__main__":
    output_arg, *clips = sys.argv[sys.argv.index("--") + 1:]
    output = Path(output_arg).resolve()
    output.mkdir(parents=True, exist_ok=True)
    for lib, names in (("m2/player-actions.blend", M2), ("m3/player-contact.blend", M3)):
        selected = [name for name in names if not clips or name in clips]
        if selected:
            review(lib, output, selected)
