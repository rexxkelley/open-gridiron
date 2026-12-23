"""Render visual spot checks of the M3 contact poses from the saved source.

Opens player-contact.blend, builds a temporary studio and renders solo and
paired contact evidence to the directory after `--`.  The source file is never
saved.  A paired shot duplicates the character for presentation only; it does
not add paired animation data to the asset.
"""

from math import radians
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


def set_action(rig, name, frame):
    action = bpy.data.actions[name]
    if rig.animation_data is None:
        rig.animation_data_create()
    rig.animation_data.action = action
    rig.animation_data.action_slot = action.slots[0]
    bpy.context.scene.frame_set(frame)


def clone_character(rig):
    clone = rig.copy()
    bpy.context.collection.objects.link(clone)
    for child in list(rig.children):
        if child.type != "MESH":
            continue
        mesh = child.copy()
        mesh.data = child.data
        bpy.context.collection.objects.link(mesh)
        mesh.parent = clone
        mesh.matrix_parent_inverse = child.matrix_parent_inverse.copy()
        mesh.matrix_basis = child.matrix_basis.copy()
        for modifier in mesh.modifiers:
            if modifier.type == "ARMATURE":
                modifier.object = clone
    clone.rotation_mode = "XYZ"
    return clone


def shot(scene, camera, output, name, position, target, ortho, width=640, height=600):
    camera.data.type = "ORTHO"
    camera.data.ortho_scale = ortho
    camera.location = position
    point_at(camera, target)
    scene.render.resolution_x, scene.render.resolution_y = width, height
    scene.render.filepath = str(output / f"{name}.png")
    bpy.ops.render.render(write_still=True)


def solo(scene, camera, rig, output, name, clip, frame, position, target, ortho,
         width=480, height=600):
    set_action(rig, clip, frame)
    shot(scene, camera, output, name, position, target, ortho, width, height)


def main():
    output = Path(sys.argv[sys.argv.index("--") + 1])
    output.mkdir(parents=True, exist_ok=True)
    bpy.ops.wm.open_mainfile(filepath=str(SOURCE / "player-contact.blend"))
    scene, camera = studio()
    rig = bpy.data.objects["PlayerRig"]

    solo(scene, camera, rig, output, "m3-tackle-dive", "TackleDive", 30,
         (3.2, -3.0, 1.9), (0, -.55, .60), 2.7)
    solo(scene, camera, rig, output, "m3-stumble", "Stumble", 18,
         (2.6, -4.0, 1.8), (0, 0, .95), 2.35)
    solo(scene, camera, rig, output, "m3-broken-tackle", "BrokenTackle", 26,
         (2.8, -3.8, 1.8), (0, 0, .95), 2.35)
    solo(scene, camera, rig, output, "m3-fall-forward", "FallForward", 34,
         (3.0, -3.2, 1.6), (0, -.45, .55), 2.5)
    solo(scene, camera, rig, output, "m3-grounded", "Grounded", 1,
         (2.8, -2.8, 1.15), (0, -.45, .24), 2.35)
    solo(scene, camera, rig, output, "m3-get-up", "GetUp", 36,
         (2.9, -3.4, 1.6), (0, -.25, .60), 2.35)
    solo(scene, camera, rig, output, "m3-ol-stance", "OLStance", 16,
         (2.4, -3.8, 1.7), (0, 0, .95), 2.25)
    solo(scene, camera, rig, output, "m3-dl-stance", "DLStance", 16,
         (2.4, -3.8, 1.7), (0, 0, .92), 2.25)
    solo(scene, camera, rig, output, "m3-block-drive", "BlockDrive", 20,
         (2.8, -3.7, 1.7), (0, 0, .95), 2.3)
    solo(scene, camera, rig, output, "m3-bull-rush", "BullRush", 20,
         (2.8, -3.7, 1.7), (0, 0, .95), 2.3)
    solo(scene, camera, rig, output, "m3-block-shed", "BlockShed", 18,
         (2.8, -3.7, 1.8), (0, 0, 1.0), 2.45)
    solo(scene, camera, rig, output, "m3-catch-elevated", "CatchElevated", 30,
         (2.8, -3.4, 2.0), (0, -.1, 1.35), 2.7)
    solo(scene, camera, rig, output, "m3-pass-breakup", "PassBreakup", 28,
         (2.7, -3.6, 2.0), (0, -.05, 1.35), 2.7)
    solo(scene, camera, rig, output, "m3-carry-protect", "CarryProtect", 24,
         (2.6, -4.0, 1.7), (0, 0, .95), 2.3)

    # Position stances, special teams and score reactions.
    for name, clip, frame, target in (
            ("m3-wr-stance", "WRStance", 1, .80), ("m3-rb-stance", "RBStance", 1, .80),
            ("m3-te-stance", "TEStance", 1, .70), ("m3-lb-stance", "LBStance", 1, .85),
            ("m3-db-stance", "DBStance", 1, .80), ("m3-safety-stance", "SafetyStance", 1, .90),
            ("m3-kicker-ready", "KickerReady", 1, .95), ("m3-punter-ready", "PunterReady", 1, .95),
            ("m3-holder-kneel", "HolderKneel", 1, .60), ("m3-holder-place-down", "HolderReceive", 34, .60),
            ("m3-snapper-stance", "SnapperStance", 1, .60), ("m3-long-snap-release", "LongSnapFieldGoal", 9, .60),
            ("m3-celebrate-score-leap", "CelebrateScore", 38, 1.15), ("m3-celebrate-team-hop", "CelebrateTeam", 32, 1.10),
            ("m3-dejected", "Dejected", 1, .95)):
        solo(scene, camera, rig, output, name, clip, frame, (2.6, -3.9, 1.6), (0, -.1, target), 2.6)

    # Paired tackle: the defender wraps from behind.  The carrier root sits
    # 0.58 m forward so the measured wrist anchor (0, -0.47, 1.29) lands on the
    # carrier's back.  Both read the same scene frame.
    set_action(rig, "TackleWrap", 16)
    carrier = clone_character(rig)
    carrier.location = (0, -.58, 0)
    set_action(carrier, "CarryProtect", 16)
    scene.frame_set(16)
    bpy.context.view_layer.update()
    wrap = (rig.pose.bones["HandSocket.L"].matrix.translation
            + rig.pose.bones["HandSocket.R"].matrix.translation) * .5
    print(f"M3_PAIR_ANCHOR tackle-wrap: wrists ({wrap.x:.3f}, {wrap.y:.3f}, {wrap.z:.3f}) m, "
          f"carrier root y -0.580 m")
    shot(scene, camera, output, "m3-tackle-wrap-pair", (3.9, -2.0, 1.9),
         (0, -.28, 1.05), 2.65, 640, 560)

    # Paired dive: the falling carrier is 0.70 m ahead of the diving defender.
    set_action(rig, "TackleDive", 30)
    carrier.location = (0, -.70, 0)
    set_action(carrier, "FallForward", 30)
    scene.frame_set(30)
    bpy.context.view_layer.update()
    print("M3_PAIR_ANCHOR tackle-dive: defender impact at frame 30, carrier root y -0.700 m")
    shot(scene, camera, output, "m3-tackle-dive-pair", (3.8, -2.4, 1.7),
         (0, -.45, .70), 2.75, 640, 520)

    # Line battle: OL at the origin, DL 0.84 m forward and turned to face back.
    set_action(rig, "BlockEngage", 16)
    carrier.location = (0, -.84, 0)
    carrier.rotation_euler = (0, 0, radians(180))
    set_action(carrier, "BullRush", 16)
    scene.frame_set(16)
    bpy.context.view_layer.update()
    ol = (rig.pose.bones["HandSocket.L"].matrix.translation
          + rig.pose.bones["HandSocket.R"].matrix.translation) * .5
    dl = (carrier.pose.bones["HandSocket.L"].matrix.translation
          + carrier.pose.bones["HandSocket.R"].matrix.translation) * .5
    print(f"M3_PAIR_ANCHOR line-battle: OL wrists ({ol.x:.3f}, {ol.y:.3f}, {ol.z:.3f}) m, "
          f"DL wrists ({dl.x:.3f}, {dl.y:.3f}, {dl.z:.3f}) m")
    shot(scene, camera, output, "m3-line-battle", (4.2, -0.8, 1.8),
         (0, -.42, 1.02), 2.8, 640, 560)

    # Contested catch: receiver at the origin, defender in front facing back.
    set_action(rig, "CatchElevated", 30)
    carrier.location = (-.12, -.71, 0)
    carrier.rotation_euler = (0, 0, radians(180))
    set_action(carrier, "PassBreakup", 30)
    scene.frame_set(30)
    bpy.context.view_layer.update()
    catch = (rig.pose.bones["HandSocket.L"].matrix.translation
             + rig.pose.bones["HandSocket.R"].matrix.translation) * .5
    swat = carrier.pose.bones["HandSocket.R"].matrix.translation
    print(f"M3_PAIR_ANCHOR catch-contest: receiver wrists ({catch.x:.3f}, {catch.y:.3f}, "
          f"{catch.z:.3f}) m, defender right wrist ({swat.x:.3f}, {swat.y:.3f}, {swat.z:.3f}) m")
    shot(scene, camera, output, "m3-catch-contest", (3.9, -1.9, 2.0),
         (0, -.35, 1.38), 2.9, 640, 600)

    print(f"M3_EVIDENCE_RENDERED {output}")


if __name__ == "__main__":
    main()
