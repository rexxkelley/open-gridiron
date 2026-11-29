"""Generate the OpenGridiron athlete body with MPFB (MakeHuman for Blender).

Run once with the MPFB 2.0.18 extension installed (GPL-3.0 tool; its bundled assets and its output are CC0 1.0):

    blender -b --python-exit-code 1 --python content/assets/source/m1/build_human.py

The script builds a muscular adult athlete, poses the arms to the PracticeHumanoid rest directions, bakes that
pose into the mesh, scales it to the roster reference height, and maps MakeHuman's game-engine skin weights onto
the 19 PracticeHumanoid joint names. It saves `human.blend` next to this file: one mesh, `AthleteBody`, with the
mapped vertex groups, an `og_region` face-corner-free point attribute (see REGIONS), and the measured joint
positions in the object's `og_joints` custom property. `build.py` dresses and rigs that body without needing MPFB.
"""

import json
from pathlib import Path

import bpy
from math import exp

from mathutils import Matrix, Vector

from bl_ext.user_default.mpfb.services.humanservice import HumanService
from bl_ext.user_default.mpfb.services.targetservice import TargetService

SOURCE = Path(__file__).resolve().parent
TARGET_HEAD_TOP = 1.872
# Rest directions of the PracticeHumanoid arms (unchanged so authored arm rotations keep their meaning).
UPPER_ARM_DIR = Vector((.127, -.008, -.265))
FOREARM_DIR = Vector((.082, -.060, -.232))
REGIONS = {"skin": 0, "torso": 1, "hips": 2, "calf": 3, "foot": 4, "hand": 5, "upperarm": 6, "forearm": 7,
           "eye": 8}


def bone_target(name):
    """Map a MakeHuman game-engine deform group to PracticeHumanoid weights and a coarse body region."""
    n = name.lower()
    side = "L" if n.endswith("_l") else "R" if n.endswith("_r") else None
    if n.startswith(("thumb", "index", "middle", "ring", "pinky", "hand")):
        return {f"Forearm.{side}": 1}, "hand"
    if n.startswith("lowerarm"):
        return {f"Forearm.{side}": 1}, "forearm"
    if n.startswith("upperarm"):
        return {f"UpperArm.{side}": 1}, "upperarm"
    if n.startswith(("foot", "ball", "toe")):
        return {f"Foot.{side}": 1}, "foot"
    if n.startswith("calf"):
        return {f"Shin.{side}": 1}, "calf"
    if n.startswith("thigh"):
        return {f"Thigh.{side}": 1}, "hips"
    if n == "pelvis":
        return {"Pelvis": 1}, "hips"
    if n == "spine_01":
        return {"Pelvis": .55, "Chest": .45}, "torso"
    if n.startswith(("spine", "clavicle", "breast")):
        return {"Chest": 1}, "torso"
    if n.startswith(("neck", "head", "jaw", "eye", "tongue", "lip", "cheek", "brow", "nose", "ear", "lid",
                     "levator", "oris", "chin", "teeth")):
        return {"Head": 1}, "skin"
    return None, None


def aim(rig, bone_name, direction):
    pose = rig.pose.bones[bone_name]
    current = (pose.tail - pose.head).normalized()
    turn = current.rotation_difference(direction.normalized()).to_matrix().to_4x4()
    head = Matrix.Translation(pose.head)
    pose.matrix = head @ turn @ head.inverted() @ pose.matrix
    bpy.context.view_layer.update()


VARIANTS = {
    # Basis: a muscular skill-position athlete. Heavy: a lineman build. Lean: a slighter receiver or back.
    "Basis": dict(gender=1.0, age=0.5, muscle=0.82, weight=0.56, height=0.62, proportions=1.0),
    "Heavy": dict(gender=1.0, age=0.56, muscle=0.62, weight=1.0, height=0.62, proportions=0.75),
    "Lean": dict(gender=1.0, age=0.46, muscle=0.86, weight=0.32, height=0.62, proportions=1.0),
}


def make_body(settings):
    for obj in list(bpy.data.objects):
        bpy.data.objects.remove(obj, do_unlink=True)
    macros = TargetService.get_default_macro_info_dict()
    macros.update(settings)
    body = HumanService.create_human(macro_detail_dict=macros)
    rig = HumanService.add_builtin_rig(body, "game_engine")
    keep = body.vertex_groups.new(name="og_keep")
    for group in ("body", "helper-l-eye", "helper-r-eye"):
        index = body.vertex_groups[group].index
        members = [v.index for v in body.data.vertices if any(g.group == index and g.weight > .5 for g in v.groups)]
        keep.add(members, 1, "REPLACE")
    eye_groups = {body.vertex_groups[g].index for g in ("helper-l-eye", "helper-r-eye")}
    eyes = body.vertex_groups.new(name="og_eye")
    eyes.add([v.index for v in body.data.vertices if any(g.group in eye_groups and g.weight > .5 for g in v.groups)],
             1, "REPLACE")
    bpy.context.view_layer.objects.active = rig
    bpy.ops.object.mode_set(mode="POSE")
    for side, sign in (("l", 1), ("r", -1)):
        flip = Vector((sign, 1, 1))
        aim(rig, f"upperarm_{side}", UPPER_ARM_DIR * flip)
        aim(rig, f"lowerarm_{side}", FOREARM_DIR * flip)
    joints_raw = {pose.name: (rig.matrix_world @ pose.head, rig.matrix_world @ pose.tail) for pose in rig.pose.bones}
    bpy.ops.object.mode_set(mode="OBJECT")
    bpy.context.view_layer.objects.active = body
    if body.data.shape_keys:
        bpy.ops.object.shape_key_remove(all=True, apply_mix=True)
    for modifier in list(body.modifiers):
        if modifier.type == "ARMATURE":
            bpy.ops.object.modifier_apply(modifier=modifier.name)
        else:
            body.modifiers.remove(modifier)
    mask = body.modifiers.new("Keep", "MASK")
    mask.vertex_group = "og_keep"
    bpy.ops.object.modifier_apply(modifier=mask.name)
    bpy.data.objects.remove(rig, do_unlink=True)
    top = max(v.co.z for v in body.data.vertices)
    scale = TARGET_HEAD_TOP / top
    body.data.transform(Matrix.Scale(scale, 4))
    joints = {name: [list(head * scale), list(tail * scale)] for name, (head, tail) in joints_raw.items()}
    return body, joints, macros


def main():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    shapes = {}
    for name in ("Heavy", "Lean"):
        variant, _, _ = make_body(VARIANTS[name])
        shapes[name] = [v.co.copy() for v in variant.data.vertices]
    body, joints, macros = make_body(VARIANTS["Basis"])
    assert all(len(points) == len(body.data.vertices) for points in shapes.values()), "Variant topology differs"

    names = {group.index: group.name for group in body.vertex_groups}
    mapped = {}
    regions = []
    eye_index = body.vertex_groups["og_eye"].index
    for v in body.data.vertices:
        total = {}
        best, best_weight = "skin", 0
        for g in v.groups:
            if g.group == eye_index and g.weight > .5:
                best, best_weight = "eye", 2
            target, region = bone_target(names[g.group])
            if not target or g.weight <= 0:
                continue
            for bone, share in target.items():
                total[bone] = total.get(bone, 0) + g.weight * share
            if g.weight > best_weight and best != "eye":
                best, best_weight = region, g.weight
        total = {bone: weight for bone, weight in total.items() if weight > .001}
        norm = sum(total.values()) or 1
        mapped[v.index] = {bone: weight / norm for bone, weight in total.items()} or {"Head": 1}
        regions.append(REGIONS[best])
    for group in list(body.vertex_groups):
        body.vertex_groups.remove(group)
    groups = {}
    for index, weights in mapped.items():
        for bone, weight in weights.items():
            groups.setdefault(bone, body.vertex_groups.new(name=bone)).add([index], weight, "REPLACE")
    attribute = body.data.attributes.new("og_region", "INT", "POINT")
    attribute.data.foreach_set("value", regions)

    # Build variants become shape keys on the shared topology. MakeHuman's weight range stops short of a
    # lineman, so the Heavy key adds sculpted mass (belly, torso girth, limbs, neck); Lean trims the same areas.
    hip = (joints["thigh_l"][0][2] + joints["thigh_r"][0][2]) / 2
    belly = Vector((0, -.11, hip + .17))
    extra = {"Heavy": 1.0, "Lean": -.35}
    body.data.update()
    normals = [v.normal.copy() for v in body.data.vertices]
    body.shape_key_add(name="Basis", from_mix=False)
    for name, points in shapes.items():
        key = body.shape_key_add(name=name, from_mix=False)
        key.value = 0
        amount = extra[name]
        for i, (point, co) in enumerate(zip(key.data, points)):
            base = body.data.vertices[i].co
            region = regions[i]
            n = normals[i]
            gain = 0.0
            if region in (1, 2):
                gain = .022 + .075 * max(0, -n.y) ** 1.5 * exp(-((base - belly).length / .16) ** 2)
                gain += .02 * exp(-(((base.z - (hip + .12)) / .14) ** 2))  # love handles and lower back
            elif region in (6, 7):
                gain = .014 if region == 6 else .008
            elif region == 3:
                gain = .010
            elif region == 0 and base.z < joints["head"][0][2] and base.z > joints["neck_01"][0][2] - .05:
                gain = .016  # neck
            if region == 2 and base.z < hip - .05:
                gain = .018  # thighs
            delta = (co - base) * (1.4 if amount > 0 else 1.0)
            point.co = base + delta + n * gain * amount

    body.name = body.data.name = "AthleteBody"
    body["og_joints"] = json.dumps(joints)
    body["og_source"] = "MPFB 2.0.18 MakeHuman base mesh and game_engine weights (CC0 1.0)"
    body["og_variants"] = json.dumps(VARIANTS)
    for obj in list(bpy.data.objects):
        if obj is not body:
            bpy.data.objects.remove(obj, do_unlink=True)
    bpy.ops.outliner.orphans_purge(do_recursive=True)
    bpy.context.preferences.filepaths.save_version = 0
    bpy.ops.wm.save_as_mainfile(filepath=str(SOURCE / "human.blend"), compress=True)
    print("OG_HUMAN", len(body.data.vertices), "verts", len(body.data.polygons), "faces",
          "regions", {k: regions.count(v) for k, v in REGIONS.items()})


if __name__ == "__main__":
    main()
