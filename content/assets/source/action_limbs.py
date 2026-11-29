"""Orient bent limbs using the mesh's rest hinge planes."""

from math import radians

from mathutils import Matrix, Quaternion, Vector

from action_curves import elbow_plane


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
    desired = Vector(palm)
    # Near a head-on reach, use the hinge's orientation until the palm target has a usable projection.
    if desired.cross(axis).length_squared < .04:
        desired = neutral
    palm_normal = elbow_plane(axis, desired, history.get("palm"), radians(1050 / fps))
    history["palm"] = (axis, palm_normal)
    return upper_rotation, align(rest_lower, rest_palm, lower, palm_normal)
