"""Build the shared football player and export its editable source and GLB."""

from array import array
from math import acos, atan2, cos, exp, pi, sin, sqrt
from pathlib import Path
import sys

import bpy
from mathutils import Quaternion, Vector
from mathutils.geometry import tessellate_polygon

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


def textile_normal():
    """Generate a seamless micro-normal tile for the woven uniform fabrics."""
    size = 128
    pixels = array("f")
    for y in range(size):
        v = 2 * pi * y / size
        for x in range(size):
            u = 2 * pi * x / size
            warp = u * 12 + .28 * sin(v * 6)
            weft = v * 12 + .28 * sin(u * 6)
            nx = .24 * sin(warp) * (.72 + .28 * cos(v * 6)) + .04 * sin(u * 3 + v * 3)
            ny = .20 * sin(weft) * (.74 - .26 * cos(u * 6)) + .04 * sin(u * 3 + v * 3)
            nz = sqrt(1 - nx * nx - ny * ny)
            pixels.extend((nx * .5 + .5, ny * .5 + .5, nz * .5 + .5, 1))
    image = bpy.data.images.new("OpenGridiron textile normal", width=size, height=size, alpha=False)
    image.colorspace_settings.name = "Non-Color"
    image.pixels.foreach_set(pixels)
    image.pack()
    return image


def woven(mat, image, strength):
    nodes = mat.node_tree.nodes
    links = mat.node_tree.links
    shader = next(node for node in nodes if node.type == "BSDF_PRINCIPLED")
    uv = nodes.new("ShaderNodeUVMap")
    uv.uv_map = "Textile UV"
    tile = nodes.new("ShaderNodeTexImage")
    tile.image = image
    normal = nodes.new("ShaderNodeNormalMap")
    normal.uv_map = "Textile UV"
    links.new(uv.outputs["UV"], tile.inputs["Vector"])
    normal.inputs["Strength"].default_value = strength
    links.new(tile.outputs["Color"], normal.inputs["Color"])
    links.new(normal.outputs["Normal"], shader.inputs["Normal"])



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


def mesh(rig, name, verts, faces, mat, weights, smooth=True, ring_size=0):
    data = bpy.data.meshes.new(name)
    data.from_pydata(verts, [], faces)
    data.update()
    obj = bpy.data.objects.new(name, data)
    bpy.context.collection.objects.link(obj)
    obj.parent = rig
    data.materials.append(mat)
    for poly in data.polygons:
        poly.use_smooth = smooth
    if mat.name in {"Jersey", "JerseyTrim", "Pants"}:
        uv = data.uv_layers.new(name="Textile UV")
        if ring_size:
            width = max(v[0] for v in verts) - min(v[0] for v in verts)
            repeats = max(4, round(pi * width / .058))
        for poly in data.polygons:
            indices = [data.loops[k].vertex_index for k in poly.loop_indices]
            columns = {index % ring_size for index in indices} if ring_size else set()
            wraps = ring_size and {0, ring_size - 1} <= columns
            for loop, vertex in zip(poly.loop_indices, indices):
                x, y, z = verts[vertex]
                if ring_size and len(indices) == 4:
                    column = vertex % ring_size
                    if wraps and not column:
                        column = ring_size
                    uv.data[loop].uv = (column * repeats / ring_size, z / .058)
                elif abs(poly.normal.z) > .7:
                    uv.data[loop].uv = (x / .058, y / .058)
                else:
                    uv.data[loop].uv = ((x if abs(poly.normal.y) > abs(poly.normal.x) else y) / .058, z / .058)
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
    return mesh(rig, name, verts, faces, mat, weights, ring_size=count)


def oval(rig, name, center, radii, mat, bone, tilt=0):
    detail = max(radii) >= .035
    bpy.ops.mesh.primitive_uv_sphere_add(segments=20 if detail else 12, ring_count=12 if detail else 8)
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
    curve.resolution_u = 6
    curve.bevel_depth = radius
    curve.bevel_resolution = 1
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


def front_depth(profile, x, z, front):
    for a, b in zip(profile, profile[1:]):
        if a[1] <= z <= b[1]:
            break
    u = min(1, max(0, (z - a[1]) / (b[1] - a[1])))
    center, _, width, near, far = (lo + (hi - lo) * u for lo, hi in zip(a[:5], b[:5]))
    side = (near - far) / 2 if front else (far - near) / 2
    return (near + far) / 2 + side * sqrt(max(0, 1 - ((x - center) / width) ** 2))


def cloth_patch(rig, name, outline, profile, mat, weights, front=True, offset=.002, cuts=2):
    """Project a tessellated panel onto its parent garment and reuse its skin weights."""
    verts, faces = [], []

    def add_triangle(a, b, c, depth):
        if depth:
            ab, bc, ca = a.lerp(b, .5), b.lerp(c, .5), c.lerp(a, .5)
            for corners in ((a, ab, ca), (ab, b, bc), (ca, bc, c), (ab, bc, ca)):
                add_triangle(*corners, depth - 1)
            return
        face = []
        for x, z, _ in (a, b, c):
            y = front_depth(profile, x, z, front) + (-offset if front else offset)
            face.append(len(verts))
            verts.append((x, y, z))
        if (b - a).cross(c - a).z * (1 if front else -1) < 0:
            face.reverse()
        faces.append(tuple(face))

    flat = [Vector((x, z, 0)) for x, z in outline]
    for triangle in tessellate_polygon([flat]):
        add_triangle(*(flat[index] for index in triangle), cuts)
    return mesh(rig, name, verts, faces, mat, [weights] * len(verts), False)


def helmet_point(polar, azimuth, clearance=0):
    across = sin(polar) * cos(azimuth)
    fore = sin(polar) * sin(azimuth)
    crown = cos(polar)
    return ((.130 + clearance) * across * (1 + .028 * fore),
            .010 + (.147 + clearance) * fore,
            1.751 + (.161 + clearance) * crown - .006 * across ** 2)


def helmet_shell(rig, shell_mat, ink, mark, metal, trim):
    binding = {"Head": 1}
    columns, rows = 64, 24
    verts, faces = [], []
    for row in range(rows + 1):
        for index in range(columns):
            azimuth = 2 * pi * index / columns
            front = max(0, -sin(azimuth))
            lip = 2.20 - .98 * front ** .74
            elevation = .006 + (lip - .006) * row / rows
            verts.append(helmet_point(elevation, azimuth))
    vents = {3, 4, 27, 28, 35, 36, 59, 60}
    for row in range(rows):
        for index in range(columns):
            if row in (10, 11) and index in vents:
                continue
            a = row * columns + index
            b = row * columns + (index + 1) % columns
            faces.append((a, a + columns, b + columns, b))
    faces.append(tuple(range(columns)))
    shell = mesh(rig, "Removable helmet shell", verts, faces, shell_mat, [binding] * len(verts))
    solid = shell.modifiers.new("Shell thickness", "SOLIDIFY")
    solid.thickness = .004
    shell.modifiers.move(1, 0)
    tube(rig, "Helmet aperture gasket", verts[-columns:] + [verts[-columns]], .0036, ink, "Head")

    for low, high, mat in ((-.018, .018, mark), (-.025, -.022, ink), (.022, .025, ink)):
        stripe = []
        width_samples = 9 if high - low > .01 else 3
        for step in range(43):
            angle = -1.14 + step * (3.24 / 42)
            for i in range(width_samples):
                across = (low + (high - low) * i / (width_samples - 1)) / .130
                remainder = sqrt(1 - across * across)
                stripe.append(helmet_point(acos(remainder * cos(angle)),
                    atan2(remainder * sin(angle), across), .0022))
        faces = []
        for i in range(42):
            for j in range(width_samples - 1):
                a = i * width_samples + j
                faces.append((a, a + width_samples, a + width_samples + 1, a + 1))
        mesh(rig, "Inlaid crown stripe", stripe, faces, mat, [binding] * len(stripe))

    for side, sign in SIDES:
        oval(rig, "Ear port liner", (sign * .120, .003, 1.705), (.012, .031, .029), ink, "Head")
        oval(rig, "Ear port seat", (sign * .129, .004, 1.704), (.006, .019, .018), trim, "Head")
        oval(rig, "Facemask attachment boss", (sign * .123, -.064, 1.693), (.016, .024, .019),
             ink, "Head")
        oval(rig, "Facemask fastener", (sign * .137, -.066, 1.694), (.0045, .007, .007), metal, "Head")
        tube(rig, "Facemask lower stay", [(sign * .128, -.062, 1.692), (sign * .114, -.142, 1.658),
              (sign * .086, -.188, 1.626), (sign * .060, -.166, 1.607)], .0056, metal, "Head")
        tube(rig, "Chinstrap webbing", [(sign * .113, -.021, 1.678), (sign * .076, -.063, 1.631),
              (sign * .049, -.106, 1.608)], .0049, mark, "Head")
        oval(rig, "Chinstrap buckle", (sign * .109, -.027, 1.675), (.008, .012, .010), ink, "Head")
    oval(rig, "Molded chin cup", (0, -.104, 1.607), (.053, .019, .015), mark, "Head")
    for z, depth, width in ((1.681, -.205, .128), (1.642, -.206, .126), (1.606, -.174, .112)):
        tube(rig, "Bent facemask rail", [(-width, -.060, z + .013), (-.113, depth + .049, z + .004),
              (-.068, depth + .012, z), (0, depth, z), (.068, depth + .012, z),
              (.113, depth + .049, z + .004), (width, -.060, z + .013)], .0055, metal, "Head")
    tube(rig, "Lower crown bumper", [(-.033, .119, 1.672), (0, .126, 1.665), (.033, .119, 1.672)],
         .005, ink, "Head")


def face(rig, skin, white, shadow):
    # A continuous head surface with the nose, cheekbones, orbital recess, and jaw sculpted into it.
    profile = [
        (1.599, .035, -.061, .017), (1.608, .048, -.082, .028),
        (1.623, .063, -.098, .041), (1.643, .071, -.107, .057),
        (1.663, .076, -.107, .070), (1.686, .084, -.109, .082),
        (1.705, .090, -.109, .093), (1.724, .093, -.105, .099),
        (1.743, .092, -.104, .103), (1.762, .091, -.107, .104),
        (1.784, .087, -.100, .101), (1.809, .071, -.082, .084),
        (1.830, .048, -.054, .056), (1.842, .019, -.024, .028)]
    vertices, faces = [], []
    count = 64
    for z, width, front, rear in profile:
        middle = (front + rear) / 2
        depth = (rear - front) / 2
        for i in range(count):
            azimuth = 2 * pi * i / count
            x = cos(azimuth) * width
            y = middle + depth * sin(azimuth)
            forward = max(0, -sin(azimuth))
            nose = .032 * exp(-((x / .019) ** 2 + ((z - 1.700) / .024) ** 2))
            bridge = .012 * exp(-((x / .015) ** 2 + ((z - 1.723) / .035) ** 2))
            orbital = .007 * exp(-(((abs(x) - .041) / .021) ** 2 + ((z - 1.730) / .013) ** 2))
            cheek = .008 * exp(-(((abs(x) - .054) / .027) ** 2 + ((z - 1.701) / .021) ** 2))
            vertices.append((x, y + forward * (orbital - nose - bridge - cheek), z))
    for ring in range(len(profile) - 1):
        for i in range(count):
            a = ring * count + i
            b = ring * count + (i + 1) % count
            faces.append((a, b, b + count, a + count))
    faces.extend((tuple(reversed(range(count))), tuple(range(len(vertices) - count, len(vertices)))))
    mesh(rig, "Anatomical athlete head", vertices, faces, skin, [{"Head": 1}] * len(vertices))
    for _, sign in SIDES:
        oval(rig, "Recessed eye", (sign * .039, -.092, 1.729), (.016, .009, .005), white, "Head")
        oval(rig, "Iris", (sign * .038, -.100, 1.729), (.0052, .0028, .0047), shadow, "Head")
        tube(rig, "Upper eyelid", [(sign * .023, -.100, 1.728), (sign * .040, -.101, 1.735),
              (sign * .054, -.092, 1.729)], .0027, skin, "Head")
        tube(rig, "Brow", [(sign * .023, -.102, 1.742), (sign * .041, -.100, 1.746),
              (sign * .056, -.089, 1.742)], .0016, shadow, "Head")
    tube(rig, "Mouth crease", [(-.023, -.102, 1.651), (0, -.110, 1.648), (.023, -.102, 1.651)],
         .0012, shadow, "Head")


def receiver_glove(rig, sign, fore, ink, trim, mark):
    # Athlete-sized hand: the glove is authored around the wrist and scaled up from it.
    wrist = Vector((sign * .459, -.074, .991))
    k = 1.16

    def h(p):
        return tuple(wrist + (Vector(p) - wrist) * k)

    def r(radii):
        return tuple(v * k for v in radii)

    oval(rig, "Glove palm", h((sign * .468, -.080, .964)), r((.041, .039, .055)), ink, fore, sign * -.28)
    oval(rig, "Glove wrist tab", (sign * .459, -.074, .991), (.044, .039, .020), trim, fore, sign * -.28)
    for i, length in enumerate((.047, .055, .052, .042)):
        x = sign * (.445 + .016 * i)
        z = .944 - .004 * i
        tube(rig, "Pre-curved glove finger", [h((x, -.082, z)), h((x + sign * .010, -.096, z - length * .55)),
             h((x + sign * .006, -.111, z - length))], .0103 * k, ink, fore)
        oval(rig, "Low profile knuckle rib", h((x, -.079, z - .004)), r((.006, .007, .011)), trim, fore)
    tube(rig, "Stitched glove thumb", [h((sign * .449, -.112, .978)), h((sign * .431, -.129, .956)),
         h((sign * .439, -.133, .938))], .0125 * k, trim, fore)
    tube(rig, "Glove dorsal seam", [h((sign * .473, -.059, .984)), h((sign * .482, -.053, .967)),
         h((sign * .485, -.055, .951))], .0029, mark, fore)


def padded_pants(rig, pants):
    """Build a continuous split garment with a shared crotch seam and blended hip weights."""
    count = 40
    verts, weights, faces = [], [], []
    merged = {}
    leg_profiles = {}

    def point(x, y, z, weight):
        index = len(verts)
        verts.append((x, y, z))
        weights.append(weight)
        return index

    def stitch(lower, upper, reverse=False):
        for i in range(count):
            j = (i + 1) % count
            face = (lower[i], lower[j], upper[j], upper[i])
            faces.append(tuple(reversed(face)) if reverse else face)

    for side, sign in SIDES:
        thigh, shin = f"Thigh.{side}", f"Shin.{side}"
        leg_profiles[side] = [
            (sign * .144, .474, .067, -.082, .057, {shin: 1}),
            (sign * .142, .512, .077, -.103, .062, {thigh: .15, shin: .85}),
            (sign * .139, .549, .081, -.124, .062, {thigh: .45, shin: .55}),
            (sign * .138, .575, .083, -.124, .067, {thigh: .65, shin: .35}),
            (sign * .136, .611, .087, -.117, .074, {thigh: .90, shin: .10}),
            (sign * .133, .668, .092, -.124, .089, {thigh: 1}),
            (sign * .128, .741, .102, -.138, .103, {thigh: 1}),
            (sign * .123, .805, .108, -.142, .113, {thigh: 1}),
            (sign * .117, .876, .108, -.134, .115, {thigh: .9, "Pelvis": .1})]
        previous = None
        for x, z, width, front, back, binding in leg_profiles[side]:
            middle, depth = (front + back) / 2, (back - front) / 2
            ring = []
            for index in range(count):
                angle = 2 * pi * index / count
                ring.append(point(x + sign * width * cos(angle), middle + depth * sin(angle), z, binding))
            if previous is None:
                faces.append(tuple(ring if sign < 0 else reversed(ring)))
            else:
                stitch(previous, ring, sign < 0)
            previous = ring

        split = []
        for index in range(count):
            angle = 2 * pi * index / count
            if count // 4 <= index <= 3 * count // 4:
                if index not in merged:
                    merged[index] = point(0, .004 + .122 * sin(angle), 1.006 + .081 * cos(angle),
                                          {"Pelvis": .76, "Thigh.L": .12, "Thigh.R": .12})
                split.append(merged[index])
            else:
                split.append(point(sign * .222 * cos(angle), .004 + .122 * sin(angle), 1.006,
                                   {"Pelvis": .80, thigh: .20}))
        stitch(previous, split, sign < 0)
        outer = split[3 * count // 4:] + split[:count // 4 + 1]
        if sign > 0:
            waist = outer
        else:
            waist += list(reversed(outer[1:-1]))

    previous = waist
    for z, width, depth in ((1.033, .194, .116), (1.056, .187, .109)):
        ring = []
        for index in range(count):
            angle = -pi / 2 + 2 * pi * index / count
            ring.append(point(width * cos(angle), depth * sin(angle), z, {"Pelvis": 1}))
        stitch(previous, ring)
        previous = ring
    faces.append(tuple(previous))
    mesh(rig, "Continuous padded pants leg", verts, faces, pants, weights)
    return leg_profiles


def body(rig):
    jersey = material("Jersey", (.022, .194, .218), .68)
    helmet = material("Helmet", (.73, .237, .042), .29, .16)
    ink = material("Graphite", (.019, .026, .033), .57)
    pants = material("Pants", (.48, .54, .57), .74)
    mark = material("Markings", (.86, .88, .82), .58)
    skin = material("Skin", (.32, .140, .093), .67)
    metal = material("Facemask", (.115, .143, .165), .32, .50)
    trim = material("JerseyTrim", (.041, .054, .064), .74)
    normal = textile_normal()
    for mat, strength in ((jersey, .36), (pants, .28), (trim, .32)):
        woven(mat, normal, strength)

    pelvis, chest = {"Pelvis": 1}, {"Chest": 1}
    pants_legs = padded_pants(rig, pants)
    jersey_profile = [
        (0, 1.037, .184, -.123, .116, pelvis), (0, 1.070, .184, -.124, .112, pelvis),
        (0, 1.115, .179, -.112, .113, {"Pelvis": .86, "Chest": .14}),
        (0, 1.159, .184, -.121, .114, {"Pelvis": .6, "Chest": .4}),
        (0, 1.208, .195, -.132, .119, {"Pelvis": .27, "Chest": .73}),
        (0, 1.254, .220, -.147, .127, chest), (0, 1.306, .237, -.158, .136, chest),
        (0, 1.375, .249, -.165, .142, chest), (0, 1.436, .254, -.165, .137, chest),
        (0, 1.488, .251, -.151, .129, chest), (0, 1.529, .228, -.132, .120, chest),
        (0, 1.551, .164, -.105, .103, chest), (0, 1.569, .084, -.074, .078, chest)]
    loft(rig, "Tailored practice jersey", jersey_profile, jersey, 52)
    oval(rig, "Ribbed collar base", (0, 0, 1.556), (.102, .086, .025), trim, "Chest")
    collar = [(-.092, 1.551), (-.061, 1.535), (0, 1.509), (.061, 1.535), (.092, 1.551),
              (.081, 1.559), (0, 1.524), (-.081, 1.559)]
    cloth_patch(rig, "Reinforced V-neck", collar, jersey_profile, trim, chest)
    neckline = [(-.085, 1.554), (-.058, 1.540), (0, 1.518), (.058, 1.540), (.085, 1.554)]
    tube(rig, "V-neck collar piping",
         [(x, front_depth(jersey_profile, x, z, True) - .003, z) for x, z in neckline],
         .0021, mark, "Chest")
    loft(rig, "Waist binding", [(0, 1.035, .193, -.129, .124, pelvis),
                                (0, 1.052, .192, -.128, .123, pelvis)], trim, 40)
    oval(rig, "Neck", (0, .004, 1.579), (.075, .070, .078), skin, "Head")
    # Numerals are applied per player at runtime; the shared mesh carries a blank jersey.
    for _, sign in SIDES:
        piping = [(sign * x, z) for x, z in (
            (.213, 1.301), (.221, 1.318), (.237, 1.406), (.233, 1.466),
            (.224, 1.465), (.229, 1.415), (.212, 1.318))]
        for front in (True, False):
            cloth_patch(rig, "Sewn jersey side seam", piping, jersey_profile, trim, chest, front)
    helmet_shell(rig, helmet, ink, mark, metal, trim)
    face(rig, skin, mark, ink)

    for side, s in SIDES:
        upper, fore, thigh, shin, foot = [f"{bone}.{side}" for bone in
                                         ("UpperArm", "Forearm", "Thigh", "Shin", "Foot")]
        ub, fb, tb, sb = ({joint: 1} for joint in (upper, fore, thigh, shin))
        sleeve = [
            (s * .347, 1.305, .079, -.092, .073, ub),
            (s * .337, 1.326, .084, -.092, .081, ub),
            (s * .323, 1.377, .092, -.103, .100, ub),
            (s * .310, 1.427, .112, -.126, .112, ub),
            (s * .286, 1.477, .122, -.147, .137, ub),
            (s * .278, 1.524, .115, -.147, .132, {upper: .88, "Chest": .12}),
            (s * .269, 1.559, .092, -.118, .112, {upper: .74, "Chest": .26}),
            (s * .259, 1.586, .064, -.074, .077, {upper: .68, "Chest": .32}),
            (s * .254, 1.595, .032, -.045, .050, {upper: .64, "Chest": .36})]
        loft(rig, "Single-piece padded jersey sleeve", sleeve, jersey, 40)
        loft(rig, "Compression sleeve cuff", [
            (s * .347, 1.304, .081, -.093, .075, ub), (s * .342, 1.316, .084, -.095, .080, ub),
            (s * .340, 1.321, .085, -.095, .082, ub)], trim, 36)
        for front in (True, False):
            for z, rise, size, mat in ((1.370, .032, .026, trim), (1.405, .030, .010, mark)):
                points = [(s * x, zz) for x, zz in (
                    (.288, z + .010), (.374, z + rise), (.381, z + rise + size), (.286, z + size + .010))]
                cloth_patch(rig, "Swept sleeve stripe", points, sleeve, mat, ub, front)
        # Anatomical arm: tapered wrist, brachioradialis belly, elbow, biceps peak and deltoid.
        def arm_x(z):
            path = ((.982, .460), (1.048, .438), (1.098, .425), (1.156, .403), (1.214, .380),
                    (1.260, .360), (1.334, .334), (1.366, .315), (1.430, .288))
            for (z0, x0), (z1, x1) in zip(path, path[1:]):
                if z <= z1:
                    return x0 + (x1 - x0) * (z - z0) / (z1 - z0)
            return path[-1][1]

        loft(rig, "Continuous arm", [
            (s * arm_x(z), z, width, front, back, binding) for z, width, front, back, binding in (
                (.982, .036, -.105, -.026, fb),
                (1.020, .040, -.104, -.012, fb),
                (1.062, .049, -.101, .014, fb),
                (1.118, .060, -.093, .040, fb),
                (1.170, .061, -.080, .057, fb),
                (1.214, .058, -.070, .055, {upper: .43, fore: .57}),
                (1.250, .066, -.081, .067, {upper: .84, fore: .16}),
                (1.282, .072, -.089, .071, ub),
                (1.305, .072, -.087, .070, ub),
                (1.345, .072, -.085, .071, ub),
                (1.385, .073, -.087, .073, ub),
                (1.430, .072, -.085, .070, ub))], skin)
        receiver_glove(rig, s, fore, ink, trim, mark)
        leg = pants_legs[side]
        thigh_panel = [(s * x, z) for x, z in ((.186, .661), (.211, .679), (.216, .78),
                                                  (.199, .838), (.184, .820), (.190, .761))]
        cloth_patch(rig, "Fitted thigh inset", thigh_panel, leg, trim, tb, cuts=2)
        seam = [(s * x, z) for x, z in ((.176, .670), (.182, .661), (.187, .769),
                                           (.184, .817), (.177, .823), (.180, .766))]
        cloth_patch(rig, "Thigh inset seam", seam, leg, mark, tb)
        loft(rig, "High compression sock", [
            (s * .148, .092, .047, -.047, .064, sb),
            (s * .147, .161, .045, -.040, .067, sb), (s * .145, .251, .050, -.045, .076, sb),
            (s * .144, .350, .066, -.065, .087, sb), (s * .143, .433, .067, -.082, .072, sb),
            (s * .142, .490, .066, -.084, .054, sb)], trim)
        for z in (.415, .437):
            loft(rig, "Sock band", [(s * .143, z, .068, -.084, .083, sb),
                                  (s * .143, z + .011, .069, -.086, .082, sb)], mark)
        shoe = {foot: 1}
        loft(rig, "Molded cleat upper", [
            (s * .149, .017, .061, -.213, .070, shoe), (s * .149, .037, .064, -.213, .071, shoe),
            (s * .149, .056, .059, -.197, .070, shoe), (s * .149, .074, .054, -.151, .067, shoe),
            (s * .149, .098, .050, -.098, .059, shoe), (s * .149, .121, .043, -.065, .052, shoe),
            (s * .149, .137, .041, -.049, .048, shoe)], ink, 36)
        loft(rig, "Cleat soleplate", [(s * .149, .011, .056, -.211, .067, shoe),
                                    (s * .149, .018, .062, -.215, .073, shoe),
                                    (s * .149, .026, .064, -.214, .073, shoe)], mark, 36)
        tube(rig, "Heel counter piping", [(s * .191, .022, .075), (s * .186, .054, .093),
             (s * .155, .061, .089), (s * .116, .045, .072)], .0034, trim, foot)
        for y in (-.171, -.117, .021):
            for x in (-.031, .031):
                oval(rig, "Traction stud", (s * .149 + x, y, .009), (.012, .013, .009), ink, foot)
        for y, z in ((-.058, .129), (-.077, .112), (-.095, .101), (-.113, .092)):
            tube(rig, "Cleat lacing", [(s * .149 - .022, y + .005, z - .012),
                 (s * .149, y, z), (s * .149 + .022, y - .005, z - .012)], .0022, mark, foot)


def main():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.unit_settings.system = "METRIC"
    scene.render.fps = 60
    scene.frame_start, scene.frame_end = 1, 121
    rig = skeleton()
    body(rig)
    if "--model-only" not in sys.argv:
        sys.dont_write_bytecode = True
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
    baked = bpy.context.object
    baked.name = "PlayerMesh"
    triangles = baked.modifiers.new("Export triangles", "TRIANGULATE")
    baked.modifiers.move(len(baked.modifiers) - 1, 0)
    bpy.ops.object.modifier_apply(modifier=triangles.name)
    rig.select_set(True)
    bpy.context.view_layer.objects.active = rig
    EXPORT.mkdir(parents=True, exist_ok=True)
    bpy.ops.export_scene.gltf(
        filepath=str(EXPORT / "player.glb"), export_format="GLB", use_selection=True,
        export_yup=True, export_animations=bool(rig.animation_data), export_animation_mode="ACTIONS",
        export_frame_range=False, export_force_sampling=True, export_anim_slide_to_zero=True,
        export_def_bones=False, export_tangents=True,
    )


if __name__ == "__main__":
    main()
