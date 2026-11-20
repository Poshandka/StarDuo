#pragma once
#include <CoreGraphics/CoreGraphics.h>
#include <math.h>
#include <stdbool.h>

typedef struct { CGPoint point; double time; } SDTouchSample;
typedef struct { SDTouchSample samples[32]; unsigned next, count; } SDDragHistory;

static inline void sd_drag_sample(SDDragHistory *history, CGPoint point, double time) {
    unsigned capacity = sizeof(history->samples) / sizeof(history->samples[0]);
    unsigned last = (history->next + capacity - 1) % capacity;
    if (history->count && time <= history->samples[last].time) return;
    history->samples[history->next] = (SDTouchSample){point, time};
    history->next = (history->next + 1) % capacity;
    if (history->count < capacity) history->count++;
}

static inline bool sd_drag_quick_release(const SDDragHistory *history, CGPoint end, double time) {
    // UIKit points and elapsed time keep this independent of display scale and refresh rate.
    const double window = .10;
    double cutoff = time - window;
    SDTouchSample start = {end, time};
    unsigned capacity = sizeof(history->samples) / sizeof(history->samples[0]);
    for (unsigned n = 0; n < history->count; n++) {
        SDTouchSample previous = history->samples[(history->next + capacity - 1 - n) % capacity];
        if (previous.time >= time) continue;
        if (previous.time <= cutoff) {
            double fraction = (cutoff - previous.time) / (start.time - previous.time);
            start.point.x = previous.point.x + (start.point.x - previous.point.x) * fraction;
            start.point.y = previous.point.y + (start.point.y - previous.point.y) * fraction;
            start.time = cutoff;
            break;
        }
        start = previous;
    }
    double elapsed = time - start.time;
    double distance = hypot(end.x - start.point.x, end.y - start.point.y);
    return elapsed >= .012 && distance >= 12 && distance >= 440 * elapsed;
}
