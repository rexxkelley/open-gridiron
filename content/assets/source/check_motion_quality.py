"""Sample all actions in the open Blender source at a common 60 Hz."""

import argparse
import json
import sys
from math import degrees, sqrt

import bpy


def audit(max_elbow_step):
    rig = bpy.data.objects["PlayerRig"]
    scene = bpy.context.scene
    sample_rate = 60
    frame_stride = scene.render.fps / sample_rate
    pairs = [(rig.pose.bones[f"UpperArm.{side}"], rig.pose.bones[f"Forearm.{side}"])
             for side in ("L", "R")]

    failures = []
    for action in sorted(bpy.data.actions, key=lambda item: item.name):
        rig.animation_data.action = action
        start, stop = action.frame_range
        samples = round((stop - start) / frame_stride)
        arm_directions = []
        wrists = []
        for sample in range(samples + 1):
            frame = start + sample * frame_stride
            scene.frame_set(int(frame), subframe=frame % 1)
            arm_directions.append([(fore.head - upper.head).normalized() for upper, fore in pairs])
            wrists.append([fore.tail.copy() for _, fore in pairs])

        max_elbow_step_for_clip, max_sample, side = max(
            (degrees(a.angle(b)), sample, side)
            for sample, (previous, current) in enumerate(zip(arm_directions, arm_directions[1:]), 1)
            for side, (a, b) in zip(("L", "R"), zip(previous, current)))
        if max_elbow_step is not None and max_elbow_step < max_elbow_step_for_clip:
            failures.append(action.name)
        wrist_accelerations = []
        for index in range(1, len(wrists) - 1):
            for prior, current, following in zip(wrists[index - 1], wrists[index], wrists[index + 1]):
                wrist_accelerations.append((following - 2 * current + prior).length * sample_rate ** 2)
        print("MOTION_AUDIT " + json.dumps({
            "clip": action.name,
            "peak_elbow_deg_per_sample": round(max_elbow_step_for_clip, 3),
            "peak_seconds": round(max_sample / sample_rate, 3),
            "peak_side": side,
            "rms_wrist_acceleration": round(sqrt(sum(x * x for x in wrist_accelerations) /
                                                len(wrist_accelerations)), 3),
        }), flush=True)

    if failures:
        raise ValueError(f"Elbow rotation exceeded {max_elbow_step} degrees per sample: {', '.join(failures)}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--max-elbow-step", type=float)
    args = parser.parse_args(sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else [])
    audit(args.max_elbow_step)
