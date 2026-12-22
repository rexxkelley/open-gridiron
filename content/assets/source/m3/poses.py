"""The pose dictionary the M3 clips are written in, and its left/right mirror."""

DEFAULT_POSE = {
    "pelvis": (0.012, 0.0, -0.107),
    "pelvis_pitch": 0.0,
    "pelvis_bank": 0.0,
    "pelvis_yaw": 0.0,
    "chest_pitch": 12.0,
    "chest_bank": 0.0,
    "chest_yaw": 0.0,
    "head_pitch": 0.0,
    "head_bank": 0.0,
    "head_yaw": 0.0,
    "turn": 0.0,
    "foot_L": (0.195, -0.064, 0.0, 0.0),
    "foot_R": (-0.195, 0.064, 0.0, 0.0),
    "foot_yaw": (0.0, 0.0),
    "hand_L": (0.058, -0.228, 1.232),
    "hand_R": (-0.058, -0.162, 1.242),
    "elbows": ((.38, -.12, -.92), (-.38, -.12, -.92)),
    "palms": ((-.84, -.30, -.45), (.85, -.29, -.43)),
    "right_tuck": 0.0,
    "left_tuck": 0.0,
    # Knees bend toward this armature-space direction, within the hip's
    # rotation range.  Upright poses bend forward; prone poses point the knees
    # at the turf the way the pelvis faces, and supine poses lift them.
    "knee_pole": (0.0, -1.0, 0.0),
}


def pose(**overrides):
    unknown = set(overrides) - set(DEFAULT_POSE)
    assert not unknown, unknown
    values = dict(DEFAULT_POSE)
    values.update(overrides)
    return values


def ground_pose(breath=0.0):
    return pose(pelvis=(.004, -.359, -.846 + .006 * breath),
                pelvis_pitch=78, pelvis_bank=0, pelvis_yaw=2,
                chest_pitch=86 + 1.6 * breath, chest_bank=1.5, chest_yaw=-3,
                head_pitch=69, head_bank=12, head_yaw=38 + 3 * breath,
                foot_L=(.16, .578, .006, 169), foot_R=(-.17, .578, .004, 173),
                hand_L=(.348, -.991, .212 + .008 * breath),
                hand_R=(-.298, -.956, .228 + .008 * breath),
                elbows=((.73, .15, .67), (-.73, .15, .67)),
                palms=((-.18, -.06, -.98), (.18, -.06, -.98)),
                knee_pole=(0, -.21, -.98))


def _flip(vector):
    return (-vector[0], *vector[1:])


def mirror(values):
    """The same pose performed by the other side of the body."""
    out = dict(values)
    for body in ("pelvis", "chest", "head"):
        for angle in ("bank", "yaw"):
            out[f"{body}_{angle}"] = -values[f"{body}_{angle}"]
    out["turn"] = -values["turn"]
    out["pelvis"] = _flip(values["pelvis"])
    for limb in ("foot", "hand"):
        out[f"{limb}_L"], out[f"{limb}_R"] = _flip(values[f"{limb}_R"]), _flip(values[f"{limb}_L"])
    out["foot_yaw"] = (-values["foot_yaw"][1], -values["foot_yaw"][0])
    for pair in ("elbows", "palms"):
        out[pair] = (_flip(values[pair][1]), _flip(values[pair][0]))
    out["left_tuck"], out["right_tuck"] = values["right_tuck"], values["left_tuck"]
    pole = values["knee_pole"]
    out["knee_pole"] = (_flip(pole[1]), _flip(pole[0])) if isinstance(pole[0], tuple) else _flip(pole)
    return out


def mirrored(keys):
    return [(time, mirror(values)) for time, values in keys]
