"""Build the shared football player and export its editable source and GLB."""

from array import array
from math import acos, atan2, cos, exp, pi, sin, sqrt
import json
from pathlib import Path
import sys

import bmesh
import bpy
from mathutils import Quaternion, Vector
from mathutils.geometry import tessellate_polygon

SOURCE = Path(__file__).resolve().parent
EXPORT = SOURCE.parents[1] / "export" / "m1"
SIDES = (("L", 1), ("R", -1))
# Modern short, tight sleeve: fraction of the shoulder-to-wrist line the jersey covers.
SLEEVE_END = .215
# Relaxation passes along garment edge loops (hems, cuffs, collar).
EDGE_SMOOTHING = 12
# Collar band width from the neck opening, in meters.
COLLAR_WIDTH = .028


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



def load_human():
    """Append the generated athlete (see build_human.py) and return it with its measured joints."""
    with bpy.data.libraries.load(str(SOURCE / "human.blend"), link=False) as (source, target):
        target.objects = ["AthleteBody"]
    body = target.objects[0]
    bpy.context.collection.objects.link(body)
    return body, {name: (Vector(head), Vector(tail)) for name, (head, tail) in json.loads(body["og_joints"]).items()}


def skeleton(joints):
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

    def h(name):
        return joints[name][0]

    hip = (h("thigh_l").z + h("thigh_r").z) / 2
    waist, neck, crown = h("spine_02").z, h("neck_01").z, joints["head"][1].z
    add("Root", (0, 0, 0), (0, 0, .14))
    add("Pelvis", (0, 0, hip), (0, 0, waist), "Root")
    add("Chest", (0, 0, waist), (0, 0, neck), "Pelvis")
    add("Head", (0, 0, neck), (0, 0, crown), "Chest")
    add("HelmetSocket", (0, 0, crown), (0, 0, crown + .06), "Head")
    for side, s in SIDES:
        m = side.lower()
        shoulder, elbow, wrist = h(f"upperarm_{m}"), h(f"lowerarm_{m}"), h(f"hand_{m}")
        hip_joint, knee, ankle = h(f"thigh_{m}"), h(f"calf_{m}"), h(f"foot_{m}")
        ball = h(f"ball_{m}").copy()
        ball.z = max(ball.z, .045)
        hand = (wrist - elbow).normalized()
        add(f"UpperArm.{side}", shoulder, elbow, "Chest")
        add(f"Forearm.{side}", elbow, wrist, f"UpperArm.{side}")
        add(f"Thigh.{side}", hip_joint, knee, "Pelvis")
        add(f"Shin.{side}", knee, ankle, f"Thigh.{side}")
        add(f"Foot.{side}", ankle, ball, f"Shin.{side}")
        add(f"ShoulderSocket.{side}", shoulder + Vector((0, 0, .065)), shoulder + Vector((0, 0, .135)),
            f"UpperArm.{side}")
        add(f"HandSocket.{side}", wrist, wrist + hand * .064, f"Forearm.{side}")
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


def cleat(rig, side, s, ink, trim, mark):
    """Molded cleat authored around a reference foot; `refit` moves it onto the athlete's foot."""
    foot = f"Foot.{side}"
    shoe = {foot: 1}
    parts = [
        loft(rig, "Molded cleat upper", [
            (s * .149, .017, .061, -.213, .070, shoe), (s * .149, .037, .064, -.213, .071, shoe),
            (s * .149, .056, .059, -.197, .070, shoe), (s * .149, .074, .054, -.151, .067, shoe),
            (s * .149, .098, .050, -.098, .059, shoe), (s * .149, .121, .046, -.065, .054, shoe),
            (s * .149, .146, .047, -.052, .052, shoe), (s * .149, .168, .049, -.050, .052, shoe)], ink, 36),
        loft(rig, "Cleat soleplate", [(s * .149, .011, .056, -.211, .067, shoe),
                                    (s * .149, .018, .062, -.215, .073, shoe),
                                    (s * .149, .026, .064, -.214, .073, shoe)], mark, 36),
        loft(rig, "Ankle tape collar", [(s * .149, .150, .052, -.054, .055, shoe),
                                      (s * .149, .172, .051, -.052, .054, shoe)], mark, 36),
        tube(rig, "Heel counter piping", [(s * .191, .022, .075), (s * .186, .054, .093),
             (s * .155, .061, .089), (s * .116, .045, .072)], .0034, trim, foot)]
    for y in (-.171, -.117, .021):
        for x in (-.031, .031):
            parts.append(oval(rig, "Traction stud", (s * .149 + x, y, .009), (.012, .013, .009), ink, foot))
    for y, z in ((-.058, .129), (-.077, .112), (-.095, .101), (-.113, .092)):
        parts.append(tube(rig, "Cleat lacing", [(s * .149 - .022, y + .005, z - .012),
                     (s * .149, y, z), (s * .149 + .022, y - .005, z - .012)], .0022, mark, foot))
    return parts


def refit(objects, source_min, source_max, target_min, target_max, uniform_axis=None):
    """Map objects from a reference box onto a target box (optionally with one uniform scale)."""
    size = [max(1e-6, b - a) for a, b in zip(source_min, source_max)]
    scale = [(d - c) / sz for c, d, sz in zip(target_min, target_max, size)]
    if uniform_axis is not None:
        scale = [scale[uniform_axis]] * 3
    for obj in objects:
        for v in obj.data.vertices:
            v.co = Vector(tuple(tmin + (c - smin) * k for c, smin, tmin, k in
                                zip(v.co, source_min, target_min, scale)))


def print_uv(obj):
    """Jersey print coordinates (TEXCOORD_1): rest-pose model X and Z in meters, with back panels offset by
    +10 in U. The client's jersey shader draws each player's numerals in this space, so the print is part of
    the fabric: it skins, folds and shades with the jersey and follows the build shape keys."""
    data = obj.data
    layer = data.uv_layers.new(name="Print UV")
    for poly in data.polygons:
        back = poly.normal.y > 0
        for loop in poly.loop_indices:
            x, _, z = data.vertices[data.loops[loop].vertex_index].co
            layer.data[loop].uv = (x + (10 if back else 0), z)


def textile_uv(obj, chart_of, tile=.058):
    """Weave coordinates (TEXCOORD_0) as cylindrical charts around the torso and limb axes. Each chart wraps a
    whole number of seamless tiles, so the weave and its tangents are continuous all the way around: a box
    projection would leave a UV seam wherever a face's dominant axis changes, and the normal map catches light
    along those seams as thin bright lines."""
    data = obj.data
    uv = data.uv_layers.get("Textile UV") or data.uv_layers.new(name="Textile UV")
    for poly in data.polygons:
        origin, axis, reference, repeats = chart_of(poly.center)
        side = axis.cross(reference)
        first = None
        for loop in poly.loop_indices:
            r = data.vertices[data.loops[loop].vertex_index].co - origin
            angle = atan2(r.dot(side), r.dot(reference))
            if first is None:
                first = angle
            angle += 2 * pi * round((first - angle) / (2 * pi))  # unwrap within the face
            uv.data[loop].uv = (angle / (2 * pi) * repeats, r.dot(axis) / tile)


def cut(obj, plane_co, plane_no, keep=lambda face, fabric: True):
    """Split faces along a plane so a trim band ends on a clean line instead of stepping across triangles.
    Shape keys, weights and face attributes are interpolated onto the new vertices and faces."""
    fabric = bmesh.new()
    fabric.from_mesh(obj.data)
    faces = [f for f in fabric.faces if keep(f, fabric)]
    verts = list({v for f in faces for v in f.verts})
    edges = list({e for f in faces for e in f.edges})
    bmesh.ops.bisect_plane(fabric, geom=verts + edges + faces, dist=1e-6, plane_co=plane_co, plane_no=plane_no)
    fabric.to_mesh(obj.data)
    fabric.free()
    obj.data.update()


def cut_level(obj, value, level, keep=lambda face, fabric: True):
    """Split faces along the curve where value(rest position) == level, for band edges that are not straight.
    Shape keys, weights and UVs are interpolated onto the new vertices; split faces keep their attributes."""
    fabric = bmesh.new()
    fabric.from_mesh(obj.data)
    faces = [f for f in fabric.faces if keep(f, fabric)]
    offset = {v: value(v.co) - level for f in faces for v in f.verts}
    crossings = set()
    for edge in sorted({e for f in faces for e in f.edges}, key=lambda e: e.index):
        a, b = edge.verts
        if offset[a] * offset[b] < 0 and min(abs(offset[a]), abs(offset[b])) > 1e-6:
            crossings.add(bmesh.utils.edge_split(edge, a, offset[a] / (offset[a] - offset[b]))[1])
    assert all(abs(value(v.co) - level) < .003 for v in crossings), "level cut landed off its curve"
    for face in faces:
        ends = [v for v in face.verts if v in crossings]
        if len(ends) == 2:
            bmesh.ops.connect_verts(fabric, verts=ends)
    fabric.to_mesh(obj.data)
    fabric.free()
    obj.data.update()


def normalize_weights(obj):
    for vertex in obj.data.vertices:
        total = sum(g.weight for g in vertex.groups)
        if total <= 0:
            continue
        for g in vertex.groups:
            g.weight /= total


def body(rig, athlete):
    jersey = material("Jersey", (.022, .194, .218), .7)
    helmet = material("Helmet", (.73, .237, .042), .29, .16)
    ink = material("Graphite", (.019, .026, .033), .57)
    pants = material("Pants", (.48, .54, .57), .62)
    mark = material("Markings", (.86, .88, .82), .58)
    skin = material("Skin", (.30, .155, .105), .55)
    metal = material("Facemask", (.115, .143, .165), .32, .50)
    trim = material("JerseyTrim", (.041, .054, .064), .74)
    normal = textile_normal()
    for mat, strength in ((jersey, .36), (pants, .28), (trim, .32)):
        woven(mat, normal, strength)
    for mat in (jersey, pants, trim):
        mat.use_backface_culling = False
    bones = rig.data.bones

    def head_of(name):
        return bones[name].head_local

    regions = [d.value for d in athlete.data.attributes["og_region"].data]
    co = [v.co.copy() for v in athlete.data.vertices]
    hip = head_of("Pelvis").z
    neck = head_of("Head").z

    def arm_axis(side):
        a = head_of(f"UpperArm.{side}")
        return a, bones[f"Forearm.{side}"].tail_local - a

    def leg_axis(side):
        a = head_of(f"Thigh.{side}")
        return a, head_of(f"Shin.{side}") - a  # 0 at hip, 1 at knee

    def along(p, axis):
        a, d = axis
        return (p - a).dot(d) / d.length_squared

    def arm_t(i):
        return along(co[i], arm_axis("L" if co[i].x > 0 else "R"))

    def leg_t(i):
        return along(co[i], leg_axis("L" if co[i].x > 0 else "R"))

    def chart(p):
        """Textile chart for a point: an arm or leg cylinder beyond the shoulder and crotch, else the torso."""
        side = "L" if p.x > 0 else "R"
        arm = arm_axis(side)
        if along(p, arm) > .04 and abs(p.x) > abs(arm[0].x) - .02:
            a, d = arm
            radius = .052
        elif p.z < hip - .085:
            a = head_of(f"Thigh.{side}")
            d = bones[f"Shin.{side}"].tail_local - a
            radius = .075
        else:
            a, d, radius = Vector((0, 0, hip)), Vector((0, 0, 1)), .165
        d = d.normalized()
        reference = (d.cross(Vector((1, 0, 0))) if abs(d.x) < .7 else d.cross(Vector((0, 0, 1)))).normalized()
        return a, d, reference, max(4, round(2 * pi * radius / .058))

    # Classify each vertex: what covers it and which surface it shows. The jersey tucks into the pants.
    jersey_v, pants_v, foot_v = set(), set(), set()
    for i, region in enumerate(regions):
        z = co[i].z
        if region == 4:
            foot_v.add(i)
        elif region == 1 or (region == 2 and z > hip + .02):
            if z > hip + .065:
                jersey_v.add(i)
            if z < hip + .118:
                pants_v.add(i)
        elif region == 6 and arm_t(i) < SLEEVE_END:
            jersey_v.add(i)
        elif region in (2, 3) and leg_t(i) < 1.12:
            pants_v.add(i)

    # Build variants of the body surface (shape keys) drive matching garment shapes.
    key_blocks = athlete.data.shape_keys.key_blocks
    probe = athlete.data.copy()
    variants = {}
    for key in ("Basis", "Heavy", "Lean"):
        points = [p.co.copy() for p in key_blocks[key].data]
        for vertex, point in zip(probe.vertices, points):
            vertex.co = point
        probe.update()
        variants[key] = (points, [v.normal.copy() for v in probe.vertices])
    bpy.data.meshes.remove(probe)

    # Garments are offset shells of the body: a fitted jersey over low-profile pads, and padded pants.
    left_pad = head_of("UpperArm.L") + Vector((-.045, 0, .05))
    right_pad = head_of("UpperArm.R") + Vector((.045, 0, .05))

    def jersey_offset(p, n, pads):
        pad = max(exp(-((p - left_pad).length / .11) ** 2), exp(-((p - right_pad).length / .11) ** 2))
        chest = (.008 + .012 * pads) * min(1, max(0, (p.z - (hip + .30)) / .14))
        return .010 + (.032 + .05 * pads) * pad + chest

    def pants_offset(p, n, pads):
        side = "L" if p.x > 0 else "R"
        thigh = head_of(f"Thigh.{side}").lerp(head_of(f"Shin.{side}"), .55)
        knee = head_of(f"Shin.{side}")
        front = max(0, -n.y) ** .7
        belt = .02 * min(1, max(0, (p.z - hip) / .05))  # the tucked jersey stays inside the waistband
        return .007 + belt + front * (.026 * exp(-((p - thigh).length / .09) ** 4) +
                                      .022 * exp(-((p - knee).length / .06) ** 4))

    def relax(obj, points, smooth):
        fabric = bmesh.new()
        fabric.from_mesh(obj.data)
        fabric.verts.ensure_lookup_table()
        for vertex, point in zip(fabric.verts, points):
            vertex.co = point
        interior = [v for v in fabric.verts if not v.is_boundary]
        for _ in range(smooth):
            bmesh.ops.smooth_vert(fabric, verts=interior, factor=.5, use_axis_x=True, use_axis_y=True,
                                  use_axis_z=True)
        # Hems, cuffs and the collar follow the body's face boundaries; relax each edge loop into a clean line.
        rim = [v for v in fabric.verts if v.is_boundary]
        neighbours = {v: [e.other_vert(v) for e in v.link_edges if e.is_boundary] for v in rim}
        for _ in range(EDGE_SMOOTHING):
            moved = {v: v.co * .5 + sum((n.co for n in near), Vector()) * (.5 / len(near))
                     for v, near in neighbours.items() if len(near) == 2}
            for v, co in moved.items():
                v.co = co
        # Carry the edge relaxation one ring inward so the hem does not pinch.
        inner_ring = list({e.other_vert(v) for v in rim for e in v.link_edges if not e.other_vert(v).is_boundary})
        for _ in range(2):
            bmesh.ops.smooth_vert(fabric, verts=inner_ring, factor=.5, use_axis_x=True, use_axis_y=True,
                                  use_axis_z=True)
        result = [v.co.copy() for v in fabric.verts]
        fabric.free()
        return result

    def shell(name, members, offset, mat, smooth):
        data = athlete.data
        keep_faces = [p for p in data.polygons if all(v in members for v in p.vertices)]
        index = {}
        faces = []
        for poly in keep_faces:
            for v in poly.vertices:
                index.setdefault(v, len(index))
            faces.append(tuple(index[v] for v in poly.vertices))
        order = sorted(index, key=index.get)

        def placed(key, pads=0.0):
            points, normals = variants[key]
            return [points[v] + normals[v] * offset(points[v], normals[v], pads) for v in order]

        names = {g.index: g.name for g in athlete.vertex_groups}
        weights = [{names[g.group]: g.weight for g in data.vertices[v].groups if g.weight > 0} for v in order]
        obj = mesh(rig, name, placed("Basis"), faces, mat, weights)
        # Fabric over pads drapes: relax the anatomy out of the shell while keeping its edges in place.
        basis = relax(obj, placed("Basis"), smooth)
        for vertex, point in zip(obj.data.vertices, basis):
            vertex.co = point
        obj.shape_key_add(name="Basis", from_mix=False)
        for key, points in (("Heavy", placed("Heavy")), ("Lean", placed("Lean")), ("Pads", placed("Basis", 1.0))):
            block = obj.shape_key_add(name=key, from_mix=False)
            block.value = 0
            for point, co in zip(block.data, relax(obj, points, smooth)):
                point.co = co
        return obj, {j: v for v, j in index.items()}

    jersey_obj, jersey_src = shell("Fitted jersey over shoulder pads", jersey_v, jersey_offset, jersey, 12)
    pants_obj, pants_src = shell("Padded game pants", pants_v, pants_offset, pants, 4)
    for mat in (trim, mark):
        jersey_obj.data.materials.append(mat)
        pants_obj.data.materials.append(mat)

    # Trim bands: sleeve cuffs, a sleeve stripe, the collar, the waistband and knee hems. Each band is cut along
    # its own plane first, so its edges are straight lines on the fabric rather than steps across triangles.
    sleeve = jersey_obj.data.attributes.new("og_sleeve", "INT", "FACE")
    sleeve.data.foreach_set("value", [(1 if co[jersey_src[poly.vertices[0]]].x > 0 else 2)
                                      if all(regions[jersey_src[v]] == 6 for v in poly.vertices) else 0
                                      for poly in jersey_obj.data.polygons])
    sleeve_bands = (SLEEVE_END - .028, SLEEVE_END - .075, SLEEVE_END - .058)
    for side, code in (("L", 1), ("R", 2)):
        a, d = arm_axis(side)
        for t in sleeve_bands:
            cut(jersey_obj, a + d * t, d.normalized(),
                lambda f, b, code=code: f[b.faces.layers.int["og_sleeve"]] == code)
    # Collar: a band of even width around the jersey's neck opening, cut along a smooth line. (A plane under the
    # neckline also caught the shoulder tops, whose stepped arm-region border then showed as a ragged yoke.)
    fabric = bmesh.new()
    fabric.from_mesh(jersey_obj.data)
    neckline = []
    for edge in fabric.edges:
        a, b = (v.co for v in edge.verts)
        if edge.is_boundary and min(a.z, b.z) > neck - .16 and max(abs(a.x), abs(b.x)) < .14:
            neckline += [a.lerp(b, i / 4) for i in range(4)]
    fabric.free()

    def from_neckline(p):
        return min((p - q).length for q in neckline)

    near_neck = lambda f, b: f[b.faces.layers.int["og_sleeve"]] == 0 and f.calc_center_median().z > neck - .3
    cut_level(jersey_obj, from_neckline, COLLAR_WIDTH, near_neck)
    jersey_parts = [d.value for d in jersey_obj.data.attributes["og_sleeve"].data]
    for poly, part in zip(jersey_obj.data.polygons, jersey_parts):
        p = poly.center
        if part:
            t = along(p, arm_axis("L" if part == 1 else "R"))
            poly.material_index = 1 if t > sleeve_bands[0] else 2 if sleeve_bands[1] < t < sleeve_bands[2] else 0
        elif p.z > neck - .3 and from_neckline(p) < COLLAR_WIDTH:
            poly.material_index = 1
    jersey_obj.data.attributes.remove(jersey_obj.data.attributes["og_sleeve"])

    belt_z = hip + .088
    cut(pants_obj, Vector((0, 0, belt_z)), Vector((0, 0, 1)), lambda f, b: f.calc_center_median().z > hip - .05)
    for side, sign in SIDES:
        a, d = leg_axis(side)
        cut(pants_obj, a + d * 1.04, d.normalized(),
            lambda f, b, sign=sign: f.calc_center_median().x * sign > 0 and f.calc_center_median().z < hip - .2)
    for poly in pants_obj.data.polygons:
        p = poly.center
        if p.z > belt_z:
            poly.material_index = 1
        elif p.z < hip - .2 and along(p, leg_axis("L" if p.x > 0 else "R")) > 1.04:
            poly.material_index = 1
    for obj in (jersey_obj, pants_obj):
        textile_uv(obj, chart)
        for poly in obj.data.polygons:
            poly.use_smooth = True
    print_uv(jersey_obj)

    # The visible body: skin, gloved hands, socks and eyes. Covered and shod faces are removed.
    athlete.parent = rig
    athlete.modifiers.new("Skin", "ARMATURE").object = rig
    data = athlete.data
    for mat in (skin, ink, trim):
        data.materials.append(mat)
    hidden = set()
    for poly in data.polygons:
        verts = poly.vertices
        if any(v in foot_v for v in verts) and all(v in foot_v or regions[v] == 3 for v in verts) and \
                sum(v in foot_v for v in verts) >= 2:
            hidden.add(poly.index)
        elif all(v in jersey_v or v in pants_v for v in verts) and not all(regions[v] == 6 for v in verts):
            hidden.add(poly.index)
        elif all(v in jersey_v for v in verts) and all(arm_t(v) < SLEEVE_END - .05 for v in verts):
            hidden.add(poly.index)
        elif all(v in pants_v for v in verts):
            hidden.add(poly.index)
        r = [regions[v] for v in verts]
        poly.material_index = 1 if (r.count(5) * 2 > len(r) or r.count(8) * 2 > len(r)) else \
            2 if r.count(3) * 2 > len(r) else 0
        poly.use_smooth = True
    mesh_data = bmesh.new()
    mesh_data.from_mesh(data)
    mesh_data.faces.ensure_lookup_table()
    bmesh.ops.delete(mesh_data, geom=[mesh_data.faces[i] for i in hidden], context="FACES_ONLY")
    loose = [v for v in mesh_data.verts if not v.link_faces]
    bmesh.ops.delete(mesh_data, geom=loose, context="VERTS")
    mesh_data.to_mesh(data)
    mesh_data.free()
    for layer in list(data.uv_layers):
        data.uv_layers.remove(layer)
    textile_uv(athlete, chart)
    # Feet belong to the cleats alone: fold remaining foot weights into the shins.
    for side, _ in SIDES:
        foot_group = athlete.vertex_groups.get(f"Foot.{side}")
        if foot_group is None:
            continue
        shin = athlete.vertex_groups.get(f"Shin.{side}") or athlete.vertex_groups.new(name=f"Shin.{side}")
        for v in data.vertices:
            for g in v.groups:
                if g.group == foot_group.index and g.weight > 0:
                    shin.add([v.index], g.weight, "ADD")
        athlete.vertex_groups.remove(foot_group)
    athlete.name = "Athlete skin, gloves and socks"
    for obj in (athlete, jersey_obj, pants_obj):
        normalize_weights(obj)
    athlete.shape_key_add(name="Pads", from_mix=False).value = 0
    for block in athlete.data.shape_keys.key_blocks:
        block.value = 0

    # Helmet: authored around a reference head, moved onto the athlete's cranium.
    head_points = [co[i] for i, r in enumerate(regions) if r in (0, 8) and co[i].z > neck + .06]
    crown = max(p.z for p in head_points)
    center_y = (min(p.y for p in head_points) + max(p.y for p in head_points)) / 2
    before = set(rig.children)
    helmet_shell(rig, helmet, ink, mark, metal, trim)
    gear = [obj for obj in rig.children if obj not in before]
    # Fit the shell snugly: scale about its crown, then seat the crown 3 cm above the athlete's.
    fit = .9
    pivot = Vector((0, .010, 1.912))
    target = Vector((0, center_y - .004, crown + .030))
    for obj in gear:
        for v in obj.data.vertices:
            v.co = target + (v.co - pivot) * fit
    lift = target.z - pivot.z

    # Cleats on each foot, fitted to the athlete's foot length and placement.
    for side, s in SIDES:
        feet = [co[i] for i in foot_v if (co[i].x > 0) == (s > 0)]
        lo = Vector((min(p.x for p in feet), min(p.y for p in feet), 0))
        hi = Vector((max(p.x for p in feet), max(p.y for p in feet), max(p.z for p in feet)))
        parts = cleat(rig, side, s, ink, trim, mark)
        margin = .012
        refit(parts, (s * .149 - .064, -.215, 0), (s * .149 + .064, .075, .10),
              (lo.x - margin * .5, lo.y - margin, 0), (hi.x + margin * .5, hi.y + margin * .6, 0), uniform_axis=1)
        dx = ((lo.x + hi.x) / 2) - (sum(v.co.x for o in parts for v in o.data.vertices) /
                                     sum(len(o.data.vertices) for o in parts))
        for obj in parts:
            for v in obj.data.vertices:
                v.co.x += dx
    print("OG_FIT crown", round(crown, 3), "hip", round(hip, 3), "neck", round(neck, 3),
          "helmet_top", round(1.912 + lift, 3))


def main():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.unit_settings.system = "METRIC"
    scene.render.fps = 60
    scene.frame_start, scene.frame_end = 1, 121
    athlete, joints = load_human()
    rig = skeleton(joints)
    body(rig, athlete)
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
    # Join onto a part that carries every build shape key so the keys survive on the combined mesh.
    bpy.context.view_layer.objects.active = next(obj for obj in parts if obj.data.shape_keys and
                                                 "Pads" in obj.data.shape_keys.key_blocks and
                                                 "Heavy" in obj.data.shape_keys.key_blocks)
    bpy.ops.object.join()
    baked = bpy.context.object
    baked.name = "PlayerMesh"
    # Triangulate in BMesh, which keeps the shape key layers (a modifier cannot be applied with shape keys).
    combined = bmesh.new()
    combined.from_mesh(baked.data)
    bmesh.ops.triangulate(combined, faces=combined.faces[:])
    combined.to_mesh(baked.data)
    combined.free()
    rig.select_set(True)
    bpy.context.view_layer.objects.active = rig
    EXPORT.mkdir(parents=True, exist_ok=True)
    bpy.ops.export_scene.gltf(
        filepath=str(EXPORT / "player.glb"), export_format="GLB", use_selection=True,
        export_yup=True, export_animations=bool(rig.animation_data), export_animation_mode="ACTIONS",
        export_frame_range=False, export_force_sampling=True, export_anim_slide_to_zero=True,
        export_def_bones=False, export_tangents=True, export_morph=True, export_morph_normal=True,
    )


if __name__ == "__main__":
    main()
