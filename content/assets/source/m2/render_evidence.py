"""Render visual spot checks from the saved M2 sources without modifying them."""

from pathlib import Path
import sys

import bpy
from mathutils import Vector

SOURCE = Path(__file__).resolve().parent


def point_at(obj, point):
    obj.rotation_euler = (Vector(point) - obj.location).to_track_quat("-Z", "Y").to_euler()


def studio(background=(.105, .136, .17, 1), floor_color=(.055, .075, .092, 1)):
    scene = bpy.context.scene
    scene.world = bpy.data.worlds.new("Studio")
    scene.world.use_nodes = True
    shader = next(node for node in scene.world.node_tree.nodes if node.type == "BACKGROUND")
    shader.inputs["Color"].default_value = background
    shader.inputs["Strength"].default_value = .5
    bpy.ops.mesh.primitive_plane_add(size=200, location=(0, 0, -.004))
    floor = bpy.data.materials.new("Studio floor")
    floor.diffuse_color = floor_color
    floor_shader = next(node for node in floor.node_tree.nodes if node.type == "BSDF_PRINCIPLED")
    floor_shader.inputs["Base Color"].default_value = floor.diffuse_color
    floor_shader.inputs["Roughness"].default_value = .85
    bpy.context.object.data.materials.append(floor)
    for location, power, size, color in (
        ((-3, -4, 5), 530, 4, (1, .84, .71)),
        ((2.5, -2, 2.6), 260, 3, (.67, .84, 1)),
        ((.4, 3, 4), 700, 2.3, (.73, .85, 1)),
    ):
        bpy.ops.object.light_add(type="AREA", location=location)
        light = bpy.context.object
        light.data.energy, light.data.size, light.data.color = power, size, color
        point_at(light, (0, 0, .95))
    bpy.ops.object.camera_add()
    camera = bpy.context.object
    scene.camera = camera
    scene.render.engine = "CYCLES"
    scene.cycles.samples = 16
    scene.cycles.use_denoising = True
    scene.render.image_settings.file_format = "PNG"
    scene.render.resolution_percentage = 100
    return scene, camera


def football(output):
    bpy.ops.wm.open_mainfile(filepath=str(SOURCE / "football.blend"))
    # The canonical origin is the geometric centre, so lift the studio copy by
    # the half length only for presentation and screenshots.
    for obj in bpy.context.scene.objects:
        if obj.type == "MESH":
            obj.location.z += 0.0845
    scene, camera = studio()
    camera.data.type = "ORTHO"
    scene.render.resolution_x, scene.render.resolution_y = 600, 600
    shots = [
        ("football-three-quarter", (0.31, -0.43, 0.25), 0.40),
        ("football-laces", (0.02, -0.16, 0.52), 0.37),
        ("football-end", (0.42, -0.15, 0.06), 0.36),
    ]
    for name, position, scale in shots:
        camera.location = position
        camera.data.ortho_scale = scale
        point_at(camera, (0, 0, 0.0845))
        scene.render.filepath = str(output / f"{name}.png")
        bpy.ops.render.render(write_still=True)


def actions(output):
    bpy.ops.wm.open_mainfile(filepath=str(SOURCE / "player-actions.blend"))
    scene, camera = studio()
    camera.data.type = "ORTHO"
    camera.data.ortho_scale = 2.35
    scene.render.resolution_x, scene.render.resolution_y = 480, 600
    rig = bpy.data.objects["PlayerRig"]
    shots = [
        ("receive-snap", "ReceiveSnap", 18, (2.5, -4, 1.75)),
        ("throw-windup", "Throw", 7, (-2.8, -3.8, 1.75)),
        ("throw-release", "Throw", 19, (-3.2, -3.4, 1.75)),
        ("throw-release-side", "Throw", 19, (-4.2, 0.0, 1.55)),
        ("catch-run", "CatchRun", 12, (2.9, -3.7, 1.75)),
        ("catch-high", "CatchHigh", 7, (2.5, -4, 1.85)),
        ("catch-low", "CatchLow", 7, (2.6, -3.8, 1.45)),
        ("carry-contact", "Carry", 1, (-3.6, -1.5, 1.55)),
        ("dropback-set", "Dropback", 31, (2.5, -4, 1.70)),
    ]
    for name, clip, frame, position in shots:
        action = bpy.data.actions[clip]
        rig.animation_data.action = action
        rig.animation_data.action_slot = action.slots[0]
        scene.frame_set(frame)
        camera.location = position
        point_at(camera, (0, 0, .96))
        scene.render.filepath = str(output / f"{name}.png")
        bpy.ops.render.render(write_still=True)


def main():
    output = Path(sys.argv[sys.argv.index("--") + 1])
    output.mkdir(parents=True, exist_ok=True)
    football(output)
    actions(output)
    print(f"M2_EVIDENCE_RENDERED {output}")


if __name__ == "__main__":
    main()
