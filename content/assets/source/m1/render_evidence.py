"""Render studio evidence from the saved model without changing it."""

from pathlib import Path
import sys

import bpy
from mathutils import Vector


def point_at(obj, point):
    obj.rotation_euler = (Vector(point) - obj.location).to_track_quat("-Z", "Y").to_euler()


def main():
    output = Path(sys.argv[sys.argv.index("--") + 1])
    output.mkdir(parents=True, exist_ok=True)
    scene = bpy.context.scene
    rig = bpy.data.objects["PlayerRig"]
    bpy.ops.object.camera_add()
    camera = bpy.context.object
    camera.data.type = "ORTHO"
    camera.data.ortho_scale = 2.23
    scene.camera = camera
    scene.world = bpy.data.worlds.new("Studio")
    scene.world.use_nodes = True
    background = next(node for node in scene.world.node_tree.nodes if node.type == "BACKGROUND")
    background.inputs["Color"].default_value = (.105, .136, .17, 1)
    background.inputs["Strength"].default_value = .5
    bpy.ops.mesh.primitive_plane_add(size=200, location=(0, 0, -.004))
    floor = bpy.data.materials.new("Studio floor")
    floor.diffuse_color = (.055, .075, .092, 1)
    shader = next(node for node in floor.node_tree.nodes if node.type == "BSDF_PRINCIPLED")
    shader.inputs["Base Color"].default_value = floor.diffuse_color
    shader.inputs["Roughness"].default_value = .85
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
    scene.render.engine = "CYCLES"
    scene.cycles.samples = 12
    scene.cycles.use_denoising = True
    scene.render.resolution_x, scene.render.resolution_y = 480, 600
    scene.render.resolution_percentage = 100
    scene.render.image_settings.file_format = "PNG"
    review = "--model-review" in sys.argv
    if review:
        scene.render.resolution_x, scene.render.resolution_y = 550, 660
    shots = [
        ("front", (0, -4, 1.60), None, 1),
        ("three-quarter", (2.7, -4, 1.75), None, 1),
        ("rear", (0, 4, 1.58), None, 1),
    ]
    if rig.animation_data:
        shots.extend([
            ("jog-contact", (3.9, -.9, 1.35), "Jog", 1),
            ("jog-swing", (3.9, -.9, 1.35), "Jog", 8),
            ("sprint-flight", (3.9, -.9, 1.35), "Sprint", 9),
            ("brake-plant", (3.2, -2.1, 1.45), "Brake", 7),
            ("cut-left", (1.9, -4, 1.55), "CutLeft", 8),
            ("strafe-left", (1.9, -4, 1.55), "StrafeLeft", 5),
        ])
    if review:
        shots = [shots[1], shots[2],
                 ("helmet-detail", (1.15, -3.2, 1.94), None, 1),
                 ("uniform-detail", (1.25, -3.0, 1.65), None, 1),
                 ("cleat-detail", (1.2, -2.6, .54), None, 1),
                 ("sprint-flight", (3.9, -.9, 1.35), "Sprint", 9)]
    rig.data.pose_position = "REST"
    for name, position, clip, frame in shots:
        if clip:
            rig.data.pose_position = "POSE"
            action = bpy.data.actions[clip]
            rig.animation_data.action = action
            rig.animation_data.action_slot = action.slots[0]
        scene.frame_set(1 + (frame - 1) * scene.render.fps // 30)
        camera.location = position
        target, scale = {
            "helmet-detail": ((0, -.015, 1.714), .49),
            "uniform-detail": ((0, -.015, 1.275), .82),
            "cleat-detail": ((0, -.025, .21), .61),
        }.get(name, ((0, 0, .94), 2.23))
        camera.data.ortho_scale = scale
        point_at(camera, target)
        scene.render.filepath = str(output / f"{name}.png")
        bpy.ops.render.render(write_still=True)


if __name__ == "__main__":
    main()
