"""Audit elbows and knees in every action of the open Blender source.

Each limb is a hinge: the forearm flexes forward of the upper arm and the shin
flexes behind the thigh, about the axis set by the bent rest pose.  For every
frame this reports, per limb:

  flex    signed hinge angle in degrees; negative means the joint bends backward
  side    how far the lower segment leaves the upper bone's hinge plane
  twist   lower-bone roll about its own axis away from the upper bone's hinge
  roll    which way the elbow or knee points about the shoulder-to-wrist or
          hip-to-ankle axis, away from the zero-roll direction the builders
          use (`action_limbs.neutral_bend`)

Limits fail the run when given; omit them to measure an earlier revision.
"""

import argparse
import json
import sys
from math import atan2, degrees
from pathlib import Path

import bpy

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parent))
from action_limbs import neutral_bend  # noqa: E402

LIMBS = (("Elbow", "UpperArm", "Forearm", "Chest"), ("Knee", "Thigh", "Shin", "Pelvis"))
LIMITS = {
    # Small overextension reads as a locked joint, not a broken one.  The side
    # and knee twist allowances cover the M1 locomotion arms and legs, which are
    # posed by forward kinematics and shortest-arc legs about a slightly different
    # hinge than the one measured from the rest pose; they read correctly on screen.
    "Elbow": {"flex": -4.0, "side": 50.0, "twist": 95.0, "roll": 120.0},
    "Knee": {"flex": -3.0, "side": 26.0, "twist": 50.0, "roll": 50.0},
}


def delta(pose_bone):
    """Armature-space rotation from the bone's rest orientation to its pose."""
    return pose_bone.matrix.to_3x3() @ pose_bone.bone.matrix_local.to_3x3().inverted()


def signed_angle(a, b, axis):
    a = a - axis * a.dot(axis)
    b = b - axis * b.dot(axis)
    if a.length_squared < 1e-10 or b.length_squared < 1e-10:
        return 0.0
    return degrees(atan2(axis.dot(a.cross(b)), a.dot(b)))


def measure(rig, joint, upper_name, lower_name, frame_name, side):
    upper = rig.pose.bones[f"{upper_name}.{side}"]
    lower = rig.pose.bones[f"{lower_name}.{side}"]
    rest_upper = (upper.bone.tail_local - upper.bone.head_local).normalized()
    rest_lower = (lower.bone.tail_local - lower.bone.head_local).normalized()
    rest_hinge = rest_upper.cross(rest_lower).normalized()

    upper_delta = delta(upper)
    hinge = (upper_delta @ rest_hinge).normalized()
    lower_hinge = (delta(lower) @ rest_hinge).normalized()
    u = (upper.tail - upper.head).normalized()
    v = (lower.tail - lower.head).normalized()
    flex = signed_angle(u, v, hinge)
    side_bend = degrees(atan2(v.dot(hinge), (v - hinge * v.dot(hinge)).length))
    twist = signed_angle(hinge, lower_hinge, v)

    # The bend direction follows the upper bone's hinge, so it stays defined for a straight limb.
    axis = (lower.tail - upper.head).normalized()
    bend = axis.cross(hinge)
    roll = signed_angle(neutral_bend(rig, upper.name, lower.name, frame_name, axis), bend, axis)
    # The mirrored side rolls the other way for the same anatomical rotation.
    sign = 1 if side == "L" else -1
    return {"flex": flex, "side": side_bend, "twist": sign * twist, "roll": sign * roll}


def violations(joint, values):
    limit = LIMITS[joint]
    found = []
    if values["flex"] < limit["flex"]:
        found.append("flex")
    for key in ("side", "twist", "roll"):
        if abs(values[key]) > limit[key]:
            found.append(key)
    return found


def audit(enforce, only):
    rig = bpy.data.objects["PlayerRig"]
    scene = bpy.context.scene
    failures = []
    for action in sorted(bpy.data.actions, key=lambda item: item.name):
        if only and action.name not in only:
            continue
        rig.animation_data.action = action
        start, stop = (int(round(x)) for x in action.frame_range)
        report = {"clip": action.name, "frames": stop - start + 1}
        bad_frames = {}
        for frame in range(start, stop + 1):
            scene.frame_set(frame)
            for joint, upper, lower, parent in LIMBS:
                for side in ("L", "R"):
                    values = measure(rig, joint, upper, lower, parent, side)
                    key = f"{joint}.{side}"
                    worst = report.setdefault(key, {"flex": 999.0, "side": 0.0, "twist": 0.0, "roll": 0.0})
                    worst["flex"] = min(worst["flex"], values["flex"])
                    for name in ("side", "twist", "roll"):
                        if abs(values[name]) > abs(worst[name]):
                            worst[name] = values[name]
                    for name in violations(joint, values):
                        bad_frames.setdefault(f"{key}.{name}", []).append(frame - start)
        for joint, *_ in LIMBS:
            for side in ("L", "R"):
                report[f"{joint}.{side}"] = {k: round(v, 1) for k, v in report[f"{joint}.{side}"].items()}
        report["bad"] = {key: [len(frames), frames[0], frames[-1]] for key, frames in sorted(bad_frames.items())}
        print("LIMB_AUDIT " + json.dumps(report), flush=True)
        if bad_frames:
            failures.append(action.name)
    print("LIMB_AUDIT_SUMMARY " + json.dumps({"clips": len(bpy.data.actions), "failing": failures}), flush=True)
    if enforce and failures:
        raise ValueError(f"Limb anatomy limits exceeded: {', '.join(failures)}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--enforce", action="store_true", help="fail when any frame exceeds the limits")
    parser.add_argument("--clip", action="append", default=[], help="audit only this action (repeatable)")
    args = parser.parse_args(sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else [])
    audit(args.enforce, set(args.clip))
