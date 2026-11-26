"""Build the original M2 football source and canonical runtime GLB.

The Blender source keeps the leather body, seams, stripes, lace bed and laces as
separate editable objects. Blender's -Y forward becomes GLB +Z, so the ball is
authored with its long axis along Blender Y and exports with the contract's GLB
long axis on +Z. The origin is the geometric centre.
"""

from math import acos, cos, pi, radians, sin, sqrt
from pathlib import Path

import bpy
from mathutils import Vector

SOURCE = Path(__file__).resolve().parent
EXPORT = SOURCE.parents[1] / "export" / "m2"
LENGTH = 0.280
RADIUS = 0.0845
HALF = LENGTH / 2
PROFILE_POWER = 0.60
SEGMENTS = 56
RINGS = 48
SEAM_ANGLES = (0, pi / 2, pi, 3 * pi / 2)


def material(name, rgb, roughness):
    mat = bpy.data.materials.new(name)
    mat.diffuse_color = (*rgb, 1)
    shader = next(node for node in mat.node_tree.nodes if node.type == "BSDF_PRINCIPLED")
    shader.inputs["Base Color"].default_value = mat.diffuse_color
    shader.inputs["Roughness"].default_value = roughness
    return mat


def radius_at(v):
    return RADIUS * max(0.0, 1 - v * v) ** PROFILE_POWER


def point(v, angle, offset=0):
    radius = radius_at(v) + offset
    return (radius * cos(angle), HALF * v, radius * sin(angle))


def new_mesh(name, verts, faces, mat, smooth=True):
    data = bpy.data.meshes.new(name)
    data.from_pydata(verts, [], faces)
    data.update()
    obj = bpy.data.objects.new(name, data)
    bpy.context.collection.objects.link(obj)
    data.materials.append(mat)
    for poly in data.polygons:
        poly.use_smooth = smooth
    return obj


def tube(name, path, radius, mat, resolution=2):
    curve = bpy.data.curves.new(name, "CURVE")
    curve.dimensions = "3D"
    curve.resolution_u = 4
    curve.bevel_depth = radius
    curve.bevel_resolution = resolution
    curve.use_fill_caps = True
    spline = curve.splines.new("BEZIER")
    spline.bezier_points.add(len(path) - 1)
    for bezier, coords in zip(spline.bezier_points, path):
        bezier.co = coords
        bezier.handle_left_type = bezier.handle_right_type = "AUTO"
    temporary = bpy.data.objects.new(name, curve)
    bpy.context.collection.objects.link(temporary)
    evaluated = temporary.evaluated_get(bpy.context.evaluated_depsgraph_get())
    data = bpy.data.meshes.new_from_object(evaluated)
    obj = bpy.data.objects.new(name, data)
    bpy.context.collection.objects.link(obj)
    data.materials.append(mat)
    for poly in data.polygons:
        poly.use_smooth = True
    bpy.data.objects.remove(temporary, do_unlink=True)
    return obj


def leather_body(mat):
    verts, faces = [], []
    ring_indices = []
    for ring in range(1, RINGS):
        v = -1 + 2 * ring / RINGS
        start = len(verts)
        ring_indices.append(start)
        for segment in range(SEGMENTS):
            verts.append(point(v, 2 * pi * segment / SEGMENTS))
    south = len(verts)
    verts.append((0, -HALF, 0))
    north = len(verts)
    verts.append((0, HALF, 0))
    for segment in range(SEGMENTS):
        nxt = (segment + 1) % SEGMENTS
        faces.append((south, ring_indices[0] + nxt, ring_indices[0] + segment))
        faces.append((north, ring_indices[-1] + segment, ring_indices[-1] + nxt))
    for ring in range(len(ring_indices) - 1):
        lower, upper = ring_indices[ring], ring_indices[ring + 1]
        for segment in range(SEGMENTS):
            nxt = (segment + 1) % SEGMENTS
            faces.append((lower + segment, lower + nxt, upper + nxt, upper + segment))
    return new_mesh("Football leather", verts, faces, mat)


def seam(mat):
    for index, angle in enumerate(SEAM_ANGLES):
        path = [point(-0.955 + 1.91 * step / 48, angle, 0.0012) for step in range(49)]
        tube(f"Football panel seam {index + 1}", path, 0.0017, mat)


def stripe(name, v_center, half_width, mat):
    v0, v1 = v_center - half_width / HALF, v_center + half_width / HALF
    verts = []
    for v in (v0, v1):
        for segment in range(SEGMENTS):
            verts.append(point(v, 2 * pi * segment / SEGMENTS, 0.0006))
    faces = []
    for segment in range(SEGMENTS):
        nxt = (segment + 1) % SEGMENTS
        faces.append((segment, nxt, SEGMENTS + nxt, SEGMENTS + segment))
    new_mesh(name, verts, faces, mat)


def lace_bed(mat):
    half_angle = radians(18)
    y_range = 0.034
    columns, rows = 5, 13
    verts = []
    for row in range(rows):
        v = (2 * row / (rows - 1) - 1) * (y_range / HALF)
        for column in range(columns):
            angle = pi / 2 + (2 * column / (columns - 1) - 1) * half_angle
            verts.append(point(v, angle, 0.0016))
    faces = []
    for row in range(rows - 1):
        for column in range(columns - 1):
            a = row * columns + column
            faces.append((a, a + 1, a + columns + 1, a + columns))
    return new_mesh("Football lace bed", verts, faces, mat, smooth=False)


def laces(mat, seam_mat):
    for index in range(9):
        y = -0.030 + index * 0.0075
        v = y / HALF
        radius = radius_at(v)
        path = []
        for x in (-0.021, -0.0105, 0, 0.0105, 0.021):
            path.append((x, y, sqrt(max(0, radius * radius - x * x)) + 0.0028))
        tube(f"Football lace {index + 1}", path, 0.00145, mat, 1)
    for side, x in (("left", -0.0225), ("right", 0.0225)):
        path = []
        for step in range(15):
            y = -0.034 + 0.068 * step / 14
            radius = radius_at(y / HALF)
            path.append((x, y, sqrt(max(0, radius * radius - x * x)) + 0.0018))
        tube(f"Football lace rail {side}", path, 0.00115, seam_mat, 1)


def main():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.unit_settings.system = "METRIC"
    scene.unit_settings.scale_length = 1
    scene.render.fps = 30
    scene["m2_asset_id"] = "m2.football"
    scene["m2_forward"] = "Blender -Y; GLB +Z long axis"
    collection = bpy.data.collections.new("Football")
    scene.collection.children.link(collection)
    bpy.context.view_layer.active_layer_collection = bpy.context.view_layer.layer_collection.children["Football"]

    leather = material("FootballLeather", (0.225, 0.078, 0.030), 0.58)
    seam_mat = material("FootballPanelSeam", (0.042, 0.016, 0.007), 0.82)
    stripe_mat = material("FootballStripe", (0.88, 0.86, 0.76), 0.68)
    lace_mat = material("FootballLace", (0.91, 0.89, 0.80), 0.72)
    bed_mat = material("FootballLaceBed", (0.150, 0.050, 0.019), 0.78)

    body = leather_body(leather)
    seam(seam_mat)
    for name, center in (("Football stripe 1", -0.092), ("Football stripe 2", -0.079),
                         ("Football stripe 3", 0.079), ("Football stripe 4", 0.092)):
        stripe(name, center, 0.008, stripe_mat)
    lace_bed(bed_mat)
    laces(lace_mat, seam_mat)

    for screen in bpy.data.screens:
        for area in screen.areas:
            if area.type == "VIEW_3D":
                space = area.spaces.active
                space.shading.color_type = "MATERIAL"
                space.region_3d.view_location = (0, 0, 0)
                space.region_3d.view_rotation = Vector((0.5, -0.65, 0.45)).to_track_quat("-Z", "Y")
                space.region_3d.view_distance = 0.6

    bpy.context.preferences.filepaths.save_version = 0
    bpy.ops.wm.save_as_mainfile(filepath=str(SOURCE / "football.blend"), compress=True)

    bpy.ops.object.select_all(action="DESELECT")
    parts = [obj for obj in bpy.context.scene.objects if obj.type == "MESH"]
    for obj in parts:
        obj.select_set(True)
    bpy.context.view_layer.objects.active = body
    bpy.ops.object.join()
    ball = bpy.context.object
    ball.name = "Football"
    ball.data.name = "Football"
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    EXPORT.mkdir(parents=True, exist_ok=True)
    bpy.ops.export_scene.gltf(
        filepath=str(EXPORT / "football.glb"), export_format="GLB", use_selection=True,
        export_yup=True, export_animations=False, export_cameras=False, export_lights=False,
        export_extras=True,
    )
    print(f"M2_FOOTBALL_BUILT: {len(ball.data.polygons)} faces, {len(ball.data.vertices)} vertices")


if __name__ == "__main__":
    main()
