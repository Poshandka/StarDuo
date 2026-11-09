#pragma once
#include <math.h>

typedef struct {
    double runMagnitude;
    double axisDeadZone;
    double gain;
} dm_walk_calibration;

// The game uses the length of the vector after independent axis dead zones.
// Invert that length along the current direction. At the crossing neither
// component can have saturated, because the run magnitude is below one.
static inline double dm_touch_run_threshold(dm_walk_calibration c, double x, double y) {
    if (!(c.runMagnitude > 0 && c.runMagnitude < 1 && c.axisDeadZone >= 0 && c.axisDeadZone < 1 && isfinite(c.gain) && c.gain >= 1)) return 0;
    double major = fmax(fabs(x), fabs(y));
    if (!(major > 0)) return 0;
    double minor = fmin(fabs(x), fabs(y));
    double target = c.runMagnitude * (1 - c.axisDeadZone);
    double axial = (target + c.axisDeadZone) / major;
    if (axial * minor <= c.axisDeadZone) return axial / c.gain;
    double sum = c.axisDeadZone * (major + minor);
    return (sum + sqrt(sum * sum - 2 * c.axisDeadZone * c.axisDeadZone + target * target)) / c.gain;
}

// All distances are fractions of the virtual stick's radius. Preserve the
// legacy response for layouts without a custom boundary.
static inline double dm_touch_stick_magnitude(double distance, double dead, double full,
                                              double walkRadius, double runThreshold) {
    if (distance <= dead) return 0;
    if (walkRadius <= dead || !(runThreshold > 0 && runThreshold < 1))
        return fmin(1, (distance - dead) / (full - dead));
    if (distance <= walkRadius)
        return runThreshold * (distance - dead) / (walkRadius - dead);
    double runEnd = fmax(full, walkRadius + 0.05);
    return fmin(1, runThreshold + (1 - runThreshold) * (distance - walkRadius) / (runEnd - walkRadius));
}
