"""Build the original M1 practice uniform and export its editable source and GLB."""

from math import cos, pi, sin
from pathlib import Path
import sys

import bpy
from mathutils import Quaternion, Vector

SOURCE = Path(__file__).resolve().parent
EXPORT = SOURCE.parents[1] / "export" / "m1"
SIDES = (("L", 1), ("R", -1))


def material(name, rgb, roughness, metal=0):
    mat = bpy.data.materials.new(name)
    mat.diffuse_color = (*rgb, 1)
    shader = next(node for node in mat.node_tree.nodes if node.type == "BSDF_PRINCIPLED")
    shader.inputs["Base Color"].default_value = mat.diffuse_color
    shader.inputs["Roughness"].default_value = roughness
    shader.inputs["Metallic"].default_value = metal
    return mat


def skeleton():
    data = bpy.data.armatures.new("PracticeHumanoid")
    rig = bpy.data.objects.new("PlayerRig", data)
    bpy.context.collection.objects.link(rig)
    bpy.context.view_layer.objects.active = rig
    bpy.ops.object.mode_set(mode="EDIT")

    def add(name, head, tail, parent=None):
        bone = data.edit_bones.new(name)
        bone.head, bone.tail = head, tail
        if parent:
            bone.parent = data.edit_bones[parent]
        bone.use_deform = "Socket" not in name

    add("Root", (0, 0, 0), (0, 0, .14))
    add("Pelvis", (0, 0, .985), (0, 0, 1.18), "Root")
    add("Chest", (0, 0, 1.18), (0, 0, 1.58), "Pelvis")
    add("Head", (0, 0, 1.57), (0, 0, 1.88), "Chest")
    add("HelmetSocket", (0, 0, 1.88), (0, 0, 1.94), "Head")
    for side, s in SIDES:
        def limb(name, head, tail, parent):
            add(f"{name}.{side}", (s * head[0], *head[1:]), (s * tail[0], *tail[1:]), parent)

        limb("UpperArm", (.251, 0, 1.485), (.378, -.008, 1.22), "Chest")
        limb("Forearm", (.378, -.008, 1.22), (.460, -.068, .988), f"UpperArm.{side}")
        limb("Thigh", (.123, .004, .985), (.139, -.032, .555), "Pelvis")
        limb("Shin", (.139, -.032, .555), (.149, .009, .110), f"Thigh.{side}")
        limb("Foot", (.149, .009, .110), (.149, -.17, .045), f"Shin.{side}")
        limb("ShoulderSocket", (.252, 0, 1.55), (.252, 0, 1.62), f"UpperArm.{side}")
        limb("HandSocket", (.460, -.068, .988), (.480, -.082, .928), f"Forearm.{side}")
    bpy.ops.object.mode_set(mode="OBJECT")
    return rig


def mesh(rig, name, verts, faces, mat, weights, smooth=True):
    data = bpy.data.meshes.new(name)
    data.from_pydata(verts, [], faces)
    data.update()
    obj = bpy.data.objects.new(name, data)
    bpy.context.collection.objects.link(obj)
    obj.parent = rig
    data.materials.append(mat)
    for poly in data.polygons:
        poly.use_smooth = smooth
    groups = {}
    for index, vertex_weights in enumerate(weights):
        for bone, weight in vertex_weights.items():
            if weight > 0:
                if bone not in groups:
                    groups[bone] = obj.vertex_groups.new(name=bone)
                groups[bone].add([index], weight, "REPLACE")
    modifier = obj.modifiers.new("Skin", "ARMATURE")
    modifier.object = rig
    return obj


def loft(rig, name, rings, mat, count=28):
    # Rings ascend in Z and give the X half-width and asymmetric front/back Y.
    verts, faces, weights = [], [], []
    for x, z, width, front, back, binding in rings:
        middle = (front + back) / 2
        depth = (back - front) / 2
        for index in range(count):
            angle = 2 * pi * index / count
            verts.append((x + width * cos(angle), middle + depth * sin(angle), z))
            weights.append(binding)
    for ring in range(len(rings) - 1):
        for index in range(count):
            a = ring * count + index
            b = ring * count + (index + 1) % count
            faces.append((a, b, b + count, a + count))
    faces.extend((tuple(reversed(range(count))), tuple(range(len(verts) - count, len(verts)))))
    return mesh(rig, name, verts, faces, mat, weights)


def oval(rig, name, center, radii, mat, bone, tilt=0):
    bpy.ops.mesh.primitive_uv_sphere_add(segments=24, ring_count=14)
    primitive = bpy.context.object
    rotation = Quaternion((0, 1, 0), tilt)
    verts = [Vector(center) + rotation @ Vector(tuple(a * b for a, b in zip(v.co, radii)))
             for v in primitive.data.vertices]
    faces = [tuple(poly.vertices) for poly in primitive.data.polygons]
    bpy.data.objects.remove(primitive, do_unlink=True)
    return mesh(rig, name, verts, faces, mat, [{bone: 1}] * len(verts))


def tube(rig, name, path, radius, mat, bone):
    curve = bpy.data.curves.new(name, "CURVE")
    curve.dimensions = "3D"
    curve.resolution_u = 8
    curve.bevel_depth = radius
    curve.bevel_resolution = 2
    curve.use_fill_caps = True
    spline = curve.splines.new("BEZIER")
    spline.bezier_points.add(len(path) - 1)
    for point, coords in zip(spline.bezier_points, path):
        point.co = coords
        point.handle_left_type = point.handle_right_type = "AUTO"
    temp = bpy.data.objects.new(name, curve)
    bpy.context.collection.objects.link(temp)
    evaluated = temp.evaluated_get(bpy.context.evaluated_depsgraph_get())
    data = evaluated.to_mesh()
    verts = [v.co.copy() for v in data.vertices]
    faces = [tuple(p.vertices) for p in data.polygons]
    evaluated.to_mesh_clear()
    bpy.data.objects.remove(temp, do_unlink=True)
    return mesh(rig, name, verts, faces, mat, [{bone: 1}] * len(verts))


def uniform_number(rig, front, mat):
    # Original block numerals, projected onto the jersey rather than using a font.
    seven = [(0, 1), (1, 1), (1, .80), (.49, 0), (.19, 0), (.69, .77), (0, .77)]
    two = [(.12, 1), (.86, 1), (1, .86), (1, .57), (.81, .44), (.26, .28),
           (.26, .22), (1, .22), (1, 0), (0, 0), (0, .38), (.14, .50),
           (.74, .68), (.74, .78), (.24, .78), (.24, .68), (0, .68), (0, .87)]
    for index, digit in enumerate((two, seven)):
        verts = []
        for u, v in digit:
            x = (u * .081 + index * .105 - .0935) * (1 if front else -1)
            z = 1.27 + v * .157
            depth = (.147 + (z - 1.27) * .14) if front else (.125 + (z - 1.27) * .08)
            y = depth * (1 - (x / .243) ** 2) ** .5
            verts.append((x, -y - .004 if front else y + .004, z))
        mesh(rig, "Chest numeral" if front else "Back numeral", verts,
             [tuple(reversed(range(len(verts))))], mat, [{"Chest": 1}] * len(verts), False)


def body(rig):
    jersey = material("Jersey", (.018, .204, .247), .78)
    helmet = material("Helmet", (.91, .36, .048), .27, .10)
    ink = material("Graphite", (.016, .023, .033), .58)
    pants = material("Pants", (.59, .64, .62), .81)
    cream = material("Markings", (.88, .86, .72), .68)
    skin = material("Skin", (.32, .137, .078), .68)
    metal = material("Facemask", (.155, .207, .238), .31, .57)
    trim = material("JerseyTrim", (.028, .092, .115), .83)
    pelvis, chest, head = {"Pelvis": 1}, {"Chest": 1}, {"Head": 1}
    loft(rig, "Compression shell and hip pads", [
        (0, .904, .150, -.071, .091, pelvis), (0, .949, .215, -.114, .117, pelvis),
        (0, 1.000, .219, -.127, .124, pelvis), (0, 1.097, .186, -.109, .107, pelvis),
        (0, 1.110, .180, -.106, .105, pelvis)], pants)
    loft(rig, "Tailored practice jersey", [
        (0, 1.039, .193, -.117, .110, pelvis), (0, 1.082, .187, -.117, .111, pelvis),
        (0, 1.153, .186, -.121, .115, {"Pelvis": .6, "Chest": .4}),
        (0, 1.228, .206, -.138, .124, {"Pelvis": .18, "Chest": .82}),
        (0, 1.270, .231, -.147, .125, chest), (0, 1.330, .247, -.156, .130, chest),
        (0, 1.410, .255, -.167, .136, chest), (0, 1.480, .258, -.158, .132, chest),
        (0, 1.529, .225, -.124, .118, chest), (0, 1.570, .087, -.079, .082, chest)], jersey, 40)
    oval(rig, "Collar binding", (0, 0, 1.554), (.111, .097, .035), trim, "Chest")
    loft(rig, "Waist binding", [(0, 1.031, .204, -.122, .119, pelvis),
                                (0, 1.057, .200, -.122, .119, pelvis)], trim, 40)
    oval(rig, "Neck", (0, 0, 1.582), (.071, .067, .082), skin, "Head")
    uniform_number(rig, True, cream)
    uniform_number(rig, False, cream)

    # The lowered nape and raised brow leave a real face opening in the shell.
    shell_verts, shell_faces = [], []
    columns, rows = 48, 18
    for row in range(rows + 1):
        for index in range(columns):
            azimuth = 2 * pi * index / columns
            front = max(0, -sin(azimuth))
            lip = 2.22 - .99 * front ** .85
            elevation = .004 + (lip - .004) * row / rows
            shell_verts.append((.131 * sin(elevation) * cos(azimuth),
                                .009 + .145 * sin(elevation) * sin(azimuth),
                                1.748 + .158 * cos(elevation)))
    for row in range(rows):
        for index in range(columns):
            a = row * columns + index
            b = row * columns + (index + 1) % columns
            shell_faces.append((a, a + columns, b + columns, b))
    shell_faces.append(tuple(range(columns)))
    shell = mesh(rig, "Removable helmet shell", shell_verts, shell_faces, helmet,
                 [head] * len(shell_verts))
    solid = shell.modifiers.new("Shell thickness", "SOLIDIFY")
    solid.thickness = .006
    shell.modifiers.move(1, 0)
    tube(rig, "Helmet aperture gasket", shell_verts[-columns:] + [shell_verts[-columns]],
         .005, ink, "Head")
    stripe = [(0, .009 + .146 * sin(a), 1.748 + .159 * cos(a))
              for a in [-1.22, -.9, -.6, -.3, 0, .3, .6, .9, 1.2, 1.52, 1.84, 2.18]]
    for x in (-.014, 0, .014):
        tube(rig, "Crown stripe", [(x, y, z) for _, y, z in stripe], .0085, cream, "Head")
    oval(rig, "Athlete head", (0, -.005, 1.711), (.098, .110, .127), skin, "Head")
    oval(rig, "Jaw", (0, -.043, 1.642), (.066, .069, .058), skin, "Head")
    oval(rig, "Nose", (0, -.113, 1.711), (.023, .029, .034), skin, "Head")
    for _, s in SIDES:
        oval(rig, "Eye", (s * .040, -.107, 1.734), (.017, .008, .008), cream, "Head")
        oval(rig, "Pupil", (s * .039, -.114, 1.734), (.006, .003, .006), ink, "Head")
        oval(rig, "Earhole surround", (s * .121, -.002, 1.701), (.017, .033, .033), ink, "Head")
        oval(rig, "Mounting stud", (s * .131, -.049, 1.694), (.009, .012, .012), metal, "Head")
        tube(rig, "Facemask upright", [(s * .130, -.050, 1.695), (s * .120, -.134, 1.664),
              (s * .084, -.192, 1.625), (s * .068, -.176, 1.598)], .0065, metal, "Head")
        tube(rig, "Chinstrap", [(s * .112, -.015, 1.679), (s * .086, -.054, 1.624),
              (s * .052, -.102, 1.605)], .007, cream, "Head")
    for z, depth in ((1.679, -.208), (1.636, -.209), (1.603, -.181)):
        tube(rig, "Facemask rail", [(-.130, -.055, z + .015), (-.121, depth + .044, z),
              (-.070, depth + .008, z), (0, depth, z), (.070, depth + .008, z),
              (.121, depth + .044, z), (.130, -.055, z + .015)], .006, metal, "Head")

    for side, s in SIDES:
        upper, fore, thigh, shin, foot = [f"{bone}.{side}" for bone in
                                         ("UpperArm", "Forearm", "Thigh", "Shin", "Foot")]
        ub, fb, tb, sb = ({joint: 1} for joint in (upper, fore, thigh, shin))
        oval(rig, "Shoulder pad", (s * .262, -.006, 1.511), (.134, .151, .103), jersey, upper, s * -.28)
        oval(rig, "Pad undershell", (s * .296, -.001, 1.473), (.104, .123, .082), trim, upper, s * -.35)
        tube(rig, "Shoulder seam", [(s * .337, -.117, 1.533), (s * .353, -.070, 1.568),
              (s * .356, 0, 1.584), (s * .353, .066, 1.573), (s * .337, .105, 1.542)],
             .005, cream, upper)
        loft(rig, "Compression sleeve", [
            (s * .337, 1.309, .071, -.077, .071, ub), (s * .317, 1.388, .095, -.102, .102, ub),
            (s * .291, 1.483, .103, -.129, .128, ub), (s * .270, 1.552, .081, -.074, .075, ub)], jersey)
        loft(rig, "Continuous arm", [
            (s * .460, .982, .040, -.105, -.021, fb),
            (s * .432, 1.064, .047, -.094, .012, fb),
            (s * .403, 1.156, .061, -.075, .056, fb),
            (s * .380, 1.214, .059, -.069, .054, {upper: .43, fore: .57}),
            (s * .360, 1.260, .063, -.072, .064, {upper: .84, fore: .16}),
            (s * .334, 1.334, .077, -.086, .073, ub),
            (s * .288, 1.430, .076, -.088, .073, ub)], skin)
        oval(rig, "Padded receiver glove", (s * .471, -.084, .953), (.047, .059, .071), ink, fore, s * -.30)
        oval(rig, "Glove thumb", (s * .443, -.125, .970), (.025, .028, .044), ink, fore, s * -.20)
        oval(rig, "Glove dorsal panel", (s * .499, -.091, .954), (.020, .035, .043), cream, fore)
        loft(rig, "Continuous padded pants leg", [
            (s * .143, .475, .070, -.083, .058, sb),
            (s * .141, .512, .079, -.100, .061, {thigh: .15, shin: .85}),
            (s * .139, .555, .082, -.123, .062, {thigh: .52, shin: .48}),
            (s * .137, .602, .087, -.117, .070, {thigh: .87, shin: .13}),
            (s * .134, .693, .096, -.127, .092, tb), (s * .123, .792, .112, -.132, .115, tb),
            (s * .115, .897, .116, -.127, .119, {thigh: .81, "Pelvis": .19}),
            (s * .111, .970, .108, -.119, .117, {thigh: .5, "Pelvis": .5})], pants)
        tube(rig, "Outer thigh piping", [(s * .224, .004, .895), (s * .235, .001, .798),
              (s * .227, -.003, .715), (s * .223, -.010, .646)], .006, trim, thigh)
        loft(rig, "High compression sock", [
            (s * .148, .092, .047, -.047, .064, sb),
            (s * .147, .161, .045, -.040, .067, sb), (s * .145, .251, .050, -.045, .076, sb),
            (s * .144, .350, .066, -.065, .087, sb), (s * .143, .433, .067, -.082, .072, sb),
            (s * .142, .490, .066, -.084, .054, sb)], ink)
        for z in (.415, .437):
            loft(rig, "Sock band", [(s * .143, z, .068, -.084, .083, sb),
                                  (s * .143, z + .011, .069, -.086, .082, sb)], cream)
        shoe = {foot: 1}
        loft(rig, "Molded cleat upper", [
            (s * .149, .015, .063, -.213, .071, shoe), (s * .149, .031, .067, -.215, .072, shoe),
            (s * .149, .059, .064, -.208, .068, shoe), (s * .149, .085, .053, -.170, .066, shoe),
            (s * .149, .111, .047, -.082, .058, shoe), (s * .149, .133, .044, -.049, .052, shoe)], ink)
        loft(rig, "Cleat soleplate", [(s * .149, .011, .061, -.210, .067, shoe),
                                    (s * .149, .028, .067, -.216, .073, shoe)], cream)
        for y in (-.171, -.117, .021):
            for x in (-.031, .031):
                oval(rig, "Traction stud", (s * .149 + x, y, .009), (.012, .013, .009), ink, foot)
        for y, z in ((-.095, .109), (-.117, .105), (-.140, .099)):
            tube(rig, "Cleat lacing", [(s * .149 - .029, y, z - .006),
                  (s * .149, y - .005, z), (s * .149 + .029, y, z - .006)], .0028, cream, foot)


def main():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.unit_settings.system = "METRIC"
    scene.render.fps = 30
    scene.frame_start, scene.frame_end = 1, 61
    rig = skeleton()
    body(rig)
    if "--model-only" not in sys.argv:
        sys.path.insert(0, str(SOURCE))
        from locomotion import animate
        animate(rig)
    bpy.ops.object.select_all(action="DESELECT")
    rig.select_set(True)
    bpy.context.view_layer.objects.active = rig
    for screen in bpy.data.screens:
        for area in screen.areas:
            if area.type == "VIEW_3D":
                space = area.spaces.active
                space.shading.color_type = "MATERIAL"
                space.region_3d.view_location = (0, 0, .96)
                space.region_3d.view_rotation = Vector((-.52, 1, -.18)).to_track_quat("-Z", "Y")
                space.region_3d.view_distance = 3.0
    bpy.context.preferences.filepaths.save_version = 0
    bpy.ops.wm.save_as_mainfile(filepath=str(SOURCE / "player.blend"), compress=True)

    # Preserve editable parts in the source and export one skinned mesh with material primitives.
    bpy.ops.object.select_all(action="DESELECT")
    parts = list(rig.children)
    for obj in parts:
        obj.select_set(True)
        bpy.context.view_layer.objects.active = obj
        for modifier in list(obj.modifiers):
            if modifier.type != "ARMATURE":
                bpy.ops.object.modifier_apply(modifier=modifier.name)
    bpy.context.view_layer.objects.active = parts[0]
    bpy.ops.object.join()
    bpy.context.object.name = "PlayerMesh"
    rig.select_set(True)
    bpy.context.view_layer.objects.active = rig
    EXPORT.mkdir(parents=True, exist_ok=True)
    bpy.ops.export_scene.gltf(
        filepath=str(EXPORT / "player.glb"), export_format="GLB", use_selection=True,
        export_yup=True, export_animations=bool(rig.animation_data), export_animation_mode="ACTIONS",
        export_frame_range=False, export_force_sampling=True, export_anim_slide_to_zero=True,
        export_def_bones=False,
    )


if __name__ == "__main__":
    main()
