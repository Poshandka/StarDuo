#include "TouchStickResponse.h"
#include <assert.h>

static double game_axis(double raw, dm_walk_calibration c) {
    double converted = fmin(1, fabs(round(raw * 32767) / 32767) * c.gain);
    return fmax(0, (converted - c.axisDeadZone) / (1 - c.axisDeadZone));
}

int main(void) {
    const dm_walk_calibration c = {0.9, 0.24, 1.28};
    assert(dm_touch_stick_magnitude(0.1, 0.1, 0.8, 0.6, 0.72) == 0);
    assert(fabs(dm_touch_stick_magnitude(0.45, 0.1, 0.8, 0, 0) - 0.5) < 1e-8);
    for (int angle = 0; angle <= 90; ++angle) {
        double x = cos(angle * M_PI / 180), y = sin(angle * M_PI / 180);
        double threshold = dm_touch_run_threshold(c, x, y);
        for (int percent = 35; percent <= 90; ++percent) {
            double radius = percent / 100.0;
            for (int sign = -1; sign <= 1; sign += 2) {
                double strength = dm_touch_stick_magnitude(radius + sign * .001, .3, .8, radius, threshold);
                double processed = hypot(game_axis(x * strength, c), game_axis(y * strength, c));
                assert(sign < 0 ? processed < c.runMagnitude : processed > c.runMagnitude);
            }
            assert(dm_touch_stick_magnitude(1, .3, .8, radius, threshold) == 1);
        }
    }
    assert(dm_touch_run_threshold((dm_walk_calibration){0}, 1, 0) == 0);
}
