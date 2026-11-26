"""Author and export the original M0-A calibration assets in background Blender."""

from math import radians
from pathlib import Path

import bpy


SOURCE = Path(__file__).resolve().parent
EXPORT = SOURCE.parents[1] / "export" / "m0-a"


def material(name, color):
    result = bpy.data.materials.new(name)
    result.diffuse_color = (*color, 1)
    shader = next(node for node in result.node_tree.nodes if node.type == "BSDF_PRINCIPLED")
    shader.inputs["Base Color"].default_value = result.diffuse_color
    shader.inputs["Roughness"].default_value = 0.72
    return result


def shape(name, center, size, color, rounded=False):
    if rounded:
        bpy.ops.mesh.primitive_uv_sphere_add(segments=16, ring_count=8, location=center)
    else:
        bpy.ops.mesh.primitive_cube_add(size=2, location=center)
    obj = bpy.context.object
    obj.name = name
    obj.dimensions = size
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    obj.data.materials.append(color)
    for face in obj.data.polygons:
        face.use_smooth = rounded
    return obj


def marker(name, position, parent=None):
    obj = bpy.data.objects.new(name, None)
    bpy.context.collection.objects.link(obj)
    obj.parent = parent
    obj.location = position
    obj.empty_display_size = 0.075
    return obj


def arrow(name, along_left, color):
    outline = [(0.16, -0.03), (0.79, -0.03), (0.79, -0.09), (1, 0),
               (0.79, 0.09), (0.79, 0.03), (0.16, 0.03)]
    vertices = [(a, b, 0.015) if along_left else (b, -a, 0.015) for a, b in outline]
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata(vertices, [], [list(range(len(vertices)))])
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(obj)
    obj.data.materials.append(color)


def calibration():
    shape("MeterCube", (-0.65, 0.65, 0.5), (1, 1, 1),
          material("MeterIvory", (0.75, 0.74, 0.65)))
    shape("GroundDisc", (0, 0, 0.01), (0.17, 0.17, 0.02),
          material("GroundAmber", (0.95, 0.48, 0.05)), rounded=True)
    arrow("ForwardArrow", False, material("ForwardCyan", (0.02, 0.7, 0.76)))
    arrow("LeftArrow", True, material("LeftCoral", (0.92, 0.13, 0.1)))
    marker("GroundOrigin", (0, 0, 0))
    marker("ForwardTip", (0, -1, 0))
    marker("LeftTip", (1, 0, 0))


def player():
    navy = material("Slate", (0.026, 0.048, 0.075))
    teal = material("JerseyTeal", (0.018, 0.31, 0.30))
    amber = material("HelmetAmber", (0.97, 0.43, 0.045))
    silver = material("MaskSilver", (0.51, 0.64, 0.66))

    rig_data = bpy.data.armatures.new("CalibrationHumanoid")
    rig = bpy.data.objects.new("PlayerRig", rig_data)
    bpy.context.collection.objects.link(rig)
    rig.show_in_front = True
    bpy.context.view_layer.objects.active = rig
    bpy.ops.object.mode_set(mode="EDIT")

    def bone(name, head, tail, parent=None):
        joint = rig_data.edit_bones.new(name)
        joint.head, joint.tail = head, tail
        if parent:
            joint.parent = rig_data.edit_bones[parent]

    bone("Root", (0, 0, 0), (0, 0, 0.2))
    bone("Pelvis", (0, 0, 0.91), (0, 0, 1.1), "Root")
    bone("Chest", (0, 0, 1.1), (0, 0, 1.55), "Pelvis")
    bone("Head", (0, 0, 1.55), (0, 0, 1.9), "Chest")
    for side, sign in (("L", 1), ("R", -1)):
        bone(f"UpperArm.{side}", (sign * 0.27, 0, 1.46), (sign * 0.36, 0, 1.2), "Chest")
        bone(f"Forearm.{side}", (sign * 0.36, 0, 1.2), (sign * 0.4, -0.05, 0.96), f"UpperArm.{side}")
        bone(f"Thigh.{side}", (sign * 0.135, 0, 0.95), (sign * 0.145, -0.02, 0.56), "Pelvis")
        bone(f"Shin.{side}", (sign * 0.145, -0.02, 0.56), (sign * 0.155, 0, 0.14), f"Thigh.{side}")
        bone(f"Foot.{side}", (sign * 0.155, 0, 0.14), (sign * 0.155, -0.17, 0.07), f"Shin.{side}")
        for name, point, parent in (
            ("ShoulderSocket", (sign * 0.28, 0, 1.47), f"UpperArm.{side}"),
            ("HandSocket", (sign * 0.4, -0.05, 0.96), f"Forearm.{side}"),
        ):
            bone(f"{name}.{side}", point, (point[0], point[1], point[2] + 0.07), parent)
    bone("HelmetSocket", (0, 0, 1.63), (0, 0, 1.72), "Head")
    bpy.ops.object.mode_set(mode="OBJECT")
    for joint in rig_data.bones:
        joint.use_deform = "Socket" not in joint.name

    def part(name, joint, center, size, color, rounded=True):
        obj = shape(name, center, size, color, rounded)
        obj.parent = rig
        weights = obj.vertex_groups.new(name=joint)
        weights.add(list(range(len(obj.data.vertices))), 1.0, "REPLACE")
        deform = obj.modifiers.new("Skin", "ARMATURE")
        deform.object = rig

    part("HipPads", "Pelvis", (0, 0, 0.99), (0.43, 0.29, 0.28), navy)
    part("Jersey", "Chest", (0, 0, 1.28), (0.52, 0.36, 0.56), teal)
    part("Collar", "Chest", (0, 0, 1.48), (0.28, 0.25, 0.17), navy)
    part("Helmet", "Head", (0, 0, 1.73), (0.29, 0.32, 0.34), amber)
    part("HelmetVisor", "Head", (0, -0.134, 1.72), (0.228, 0.103, 0.103), navy)
    for index, height in enumerate((1.654, 1.608), start=1):
        part(f"MaskBar{index}", "Head", (0, -0.172, height), (0.215, 0.022, 0.017), silver, False)

    for side, sign in (("L", 1), ("R", -1)):
        part(f"ShoulderPad.{side}", f"UpperArm.{side}", (sign * 0.273, 0, 1.44), (0.274, 0.382, 0.24), teal)
        part(f"PadCap.{side}", f"UpperArm.{side}", (sign * 0.288, 0, 1.52), (0.23, 0.31, 0.10), amber)
        part(f"Sleeve.{side}", f"UpperArm.{side}", (sign * 0.324, 0, 1.305), (0.172, 0.174, 0.29), navy)
        part(f"Forearm.{side}", f"Forearm.{side}", (sign * 0.377, -0.024, 1.11), (0.131, 0.15, 0.245), teal)
        part(f"Glove.{side}", f"Forearm.{side}", (sign * 0.4, -0.053, 0.984), (0.119, 0.124, 0.135), navy)
        part(f"ThighPad.{side}", f"Thigh.{side}", (sign * 0.136, 0, 0.774), (0.235, 0.26, 0.46), navy)
        part(f"KneePad.{side}", f"Shin.{side}", (sign * 0.15, -0.065, 0.546), (0.184, 0.202, 0.19), teal)
        part(f"Socks.{side}", f"Shin.{side}", (sign * 0.153, 0, 0.322), (0.16, 0.173, 0.448), navy)
        part(f"Cleat.{side}", f"Foot.{side}", (sign * 0.155, -0.069, 0.096), (0.159, 0.271, 0.151), navy)
        part(f"Sole.{side}", f"Foot.{side}", (sign * 0.155, -0.07, 0.014), (0.162, 0.27, 0.028), silver, False)

    for frame, amount in ((1, 0), (31, 1), (61, 0)):
        for name, degrees in (("Chest", 3), ("Head", -2), ("UpperArm.L", 4), ("UpperArm.R", 4)):
            pose = rig.pose.bones[name]
            pose.rotation_mode = "XYZ"
            pose.rotation_euler.x = radians(degrees * amount)
            pose.keyframe_insert(data_path="rotation_euler", frame=frame, group=name)
    rig.animation_data.action.name = "Idle"
    marker("PlayerGroundOrigin", (0, 0, 0), rig)


def main():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.unit_settings.system = "METRIC"
    scene.unit_settings.scale_length = 1.0
    scene.render.fps = 30
    scene.frame_start, scene.frame_end = 1, 61
    EXPORT.mkdir(parents=True, exist_ok=True)
    for name, create in (("calibration", calibration), ("player", player)):
        collection = bpy.data.collections.new(name)
        scene.collection.children.link(collection)
        bpy.context.view_layer.active_layer_collection = bpy.context.view_layer.layer_collection.children[name]
        create()
        scene.frame_set(1)
        bpy.ops.object.select_all(action="DESELECT")
        for obj in collection.objects:
            obj.select_set(True)
        bpy.ops.export_scene.gltf(
            filepath=str(EXPORT / f"{name}.glb"), export_format="GLB", use_selection=True,
            export_yup=True, export_animations=(name == "player"), export_animation_mode="ACTIONS",
            export_frame_range=True, export_force_sampling=True, export_anim_slide_to_zero=True,
            export_def_bones=False,
        )
    bpy.ops.object.select_all(action="DESELECT")
    bpy.context.view_layer.layer_collection.children["calibration"].hide_viewport = True
    rig = bpy.data.objects["PlayerRig"]
    rig.select_set(True)
    bpy.context.view_layer.objects.active = rig
    bpy.context.preferences.filepaths.save_version = 0
    bpy.ops.wm.save_as_mainfile(filepath=str(SOURCE / "m0-a.blend"), compress=True)


if __name__ == "__main__":
    main()
