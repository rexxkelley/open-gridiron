"""Shape-preserving curves for in-place football action targets."""

from bisect import bisect_right


def smooth_band(value, low, high):
    weight = max(0.0, min(1.0, (value - low) / (high - low)))
    return weight * weight * (3.0 - 2.0 * weight)


def _tangent(before, after, left, right):
    if before * after <= 0.0:
        return 0.0
    a = 2.0 * right + left
    b = right + 2.0 * left
    return (a + b) / (a / before + b / after)


def _value(p0, p1, p2, p3, left, span, right, u):
    if isinstance(p1, tuple):
        return tuple(_value(a, b, c, d, left, span, right, u)
                     for a, b, c, d in zip(p0, p1, p2, p3))

    slope = (p2 - p1) / span
    m1 = _tangent((p1 - p0) / left, slope, left, span)
    m2 = _tangent(slope, (p3 - p2) / right, span, right)
    w = u * u * (3.0 - 2.0 * u)
    return p1 * (1.0 - w) + p2 * w + span * u * (1.0 - u) * ((1.0 - u) * m1 - u * m2)


def sample(keys, t, cyclic):
    """Use the real key spacing. Constant stance targets stay constant between keys."""
    times = [time for time, _ in keys]
    if t <= times[0]:
        return keys[0][1]
    if t >= times[-1]:
        return keys[-1][1]

    index = bisect_right(times, t) - 1
    start, p1 = keys[index]
    stop, p2 = keys[index + 1]
    span = stop - start
    if index > 0:
        left_time, p0 = keys[index - 1]
    elif cyclic:
        left_time, p0 = keys[-2]
        left_time -= times[-1] - times[0]
    else:
        left_time, p0 = start - span, p1

    if index + 2 < len(keys):
        right_time, p3 = keys[index + 2]
    elif cyclic:
        right_time, p3 = keys[1]
        right_time += times[-1] - times[0]
    else:
        right_time, p3 = stop + span, p2

    u = (t - start) / span
    return {channel: _value(p0[channel], p1[channel], p2[channel], p3[channel],
                            start - left_time, span, right_time - stop, u)
            for channel in p1}
