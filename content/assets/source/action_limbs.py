"""Orient bent limbs using the mesh's rest hinge planes.

Elbows and knees are hinges.  Both limb bones are always turned so the rest
hinge axis lands on the solved bend plane: the forearm flexes in front of the
upper arm and the shin behind the thigh, whichever way the elbow or knee points.
Turning each bone by its own shortest arc instead lets the two hinges disagree,
which reads as a joint bent backward or sideways.
"""

from math import atan2, radians

from mathutils import Matrix, Quaternion, Vector

# Shoulder and hip rotation (about the limb's own root-to-end axis) away from the
# zero-roll swing out of the rest pose.  The shoulder rolls through roughly a
# half turn between full internal and full external rotation; the hip far less.
SHOULDER_ROLL_LIMIT = radians(115)
HIP_ROLL_LIMIT = radians(45)
# Forearm pronation or supination away from the hinge-aligned palm.  A single
# forearm bone twists the elbow skin too, so keep it inside the anatomical range.
FOREARM_TWIST_LIMIT = radians(85)
# Knee joint height that keeps the knee pad on top of the turf, and how far
# above it a descending knee starts rolling aside, so the eased roll arrives
# before the clearance has to step in.
KNEE_CLEARANCE = .075
KNEE_LOOKAHEAD = .12


def track_direction(vector, previous, maximum_step):
    direction = vector.normalized()
    if previous is None:
        return direction
    angle = previous.angle(direction)
    if angle <= maximum_step:
        return direction
    turn = previous.rotation_difference(direction)
    return Quaternion().slerp(turn, maximum_step / angle) @ previous


def basis(axis, normal):
    axis = axis.normalized()
    normal = (normal - axis * normal.dot(axis)).normalized()
    return Matrix((axis, normal, axis.cross(normal))).transposed()


def align(rest_axis, rest_reference, axis, reference):
    return (basis(axis, reference) @ basis(rest_axis, rest_reference).transposed()).to_quaternion()


def signed_angle(a, b, axis):
    return atan2(axis.dot(a.cross(b)), a.dot(b))


def roll_reference(upper_name):
    """The chest- or pelvis-frame limb axis that zero roll is swung from.

    The arm swings from the scapular plane, out to the side and a little forward,
    because the rest A-pose axis is nearly opposite an arm raised overhead and its
    shortest swing is undefined there.  The leg swings from its rest axis.
    """
    if upper_name.startswith("UpperArm"):
        side = 1 if upper_name.endswith(".L") else -1
        return Vector((side * .92, -.39, 0)).normalized()
    return None


def neutral_bend(rig, upper_name, lower_name, frame_name, direction):
    """The bend direction with zero shoulder or hip roll for this limb axis.

    It is the rest pose's elbow or knee direction carried, in the chest or
    pelvis frame, by the shortest swing to the roll reference and from there by
    the shortest swing to `direction`.
    """
    upper = rig.pose.bones[upper_name].bone
    lower = rig.pose.bones[lower_name].bone
    frame = rig.pose.bones[frame_name]
    axis = (lower.tail_local - upper.head_local).normalized()
    bend = lower.head_local - upper.head_local
    bend = (bend - axis * bend.dot(axis)).normalized()
    reference = roll_reference(upper_name)
    if reference is not None:
        bend = axis.rotation_difference(reference) @ bend
        axis = reference
    turn = frame.matrix.to_quaternion() @ frame.bone.matrix_local.to_quaternion().inverted()
    swing = axis.rotation_difference(turn.inverted() @ direction)
    bend = turn @ (swing @ bend)
    return (bend - direction * bend.dot(direction)).normalized()


def steady_pole(direction, pole, neutral, bias=.3):
    """Fade a heuristic pole to the zero-roll bend where it lines up with the limb axis.

    A world-space pole's projection flips side as the limb sweeps past it, which
    asks the elbow for a half-turn in a frame.  Adding a little of the neutral bend
    makes the target pass through zero roll instead.
    """
    return pole - direction * pole.dot(direction) + neutral * bias


def roll_plane(direction, preferred, neutral, previous, maximum_step, limit):
    """Point the elbow, knee or palm toward `preferred` within `limit` radians of `neutral`.

    The bend is carried from the previous frame and turns at most `maximum_step`
    radians a frame.  It moves in roll angle about the limb axis, so it never
    takes the short way round through the back of the joint's range.
    """
    preferred = preferred - direction * preferred.dot(direction)
    target = None
    if preferred.length_squared > 1e-8:
        target = max(-limit, min(limit, signed_angle(neutral, preferred.normalized(), direction)))
    if previous is None:
        roll = target or 0.0
    else:
        previous_axis, previous_bend = previous
        carried = previous_axis.rotation_difference(direction) @ previous_bend
        roll = max(-limit, min(limit, signed_angle(neutral, carried, direction)))
        if target is not None:
            roll += max(-maximum_step, min(maximum_step, target - roll))
    return (Quaternion(direction, roll) @ neutral).normalized()


def clear_turf(root, direction, along, height, bend, neutral, limit, clearance):
    """Roll a knee that would sink below `clearance` until it clears the turf.

    The roll walks from the requested bend toward the highest knee within `limit`
    radians of `neutral` and stops at the first one that clears, so the chosen
    side does not flip as the knee nears the ground.  If none clears, the highest
    is used.
    """
    def knee_height(roll):
        return (root + direction * along + (Quaternion(direction, roll) @ neutral) * height).z

    if (root + direction * along + bend * height).z >= clearance:
        return bend
    steps = 90
    rolls = [-limit + 2 * limit * index / steps for index in range(steps + 1)]
    highest = max(rolls, key=knee_height)
    current = max(-limit, min(limit, signed_angle(neutral, bend, direction)))
    count = max(1, int(abs(highest - current) / (2 * limit / steps)))
    roll = highest
    for index in range(1, count + 1):
        candidate = current + (highest - current) * index / count
        if knee_height(candidate) >= clearance:
            roll = candidate
            break
    return (Quaternion(direction, roll) @ neutral).normalized()


def hinge_rotations(rest_upper, rest_lower, upper, lower, bend, direction):
    rest_hinge = rest_upper.cross(rest_lower).normalized()
    hinge = bend.cross(direction).normalized()
    return (align(rest_upper, rest_hinge, upper, hinge),
            align(rest_lower, rest_hinge, lower, hinge))


def arm_rotations(rest_upper, rest_lower, upper, lower, bend, direction,
                  palm, side, history, fps):
    upper_rotation, forearm_rotation = hinge_rotations(rest_upper, rest_lower, upper, lower, bend, direction)
    # Measured from the index and pinky knuckles on the shared athlete in its rest pose.
    rest_palm = Vector((-side, 0, -.24))
    axis = lower.normalized()
    neutral = forearm_rotation @ rest_palm
    neutral = (neutral - axis * neutral.dot(axis)).normalized()
    desired = Vector(palm)
    # Near a head-on reach, use the hinge's orientation until the palm target has a usable projection.
    if desired.cross(axis).length_squared < .04:
        desired = neutral
    palm_normal = roll_plane(axis, desired, neutral, history.get("palm"), radians(1050 / fps), FOREARM_TWIST_LIMIT)
    history["palm"] = (axis, palm_normal)
    return upper_rotation, align(rest_lower, rest_palm, lower, palm_normal)
