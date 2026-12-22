#include "timer_core/idle.h"

#include <stddef.h>

void tc_idle_init(tc_idle_t *idle, uint32_t now_ms)
{
    if (idle == NULL) {
        return;
    }
    idle->last_ms = now_ms;
    idle->active = false;
    idle->active_ms = 0;
    idle->seen = false;
    idle->touches = 0;
    idle->length_s = 0;
    idle->starts = 0;
    idle->color = 0;
    idle->has_deviation = false;
    idle->deviation_s = 0;
    idle->brightness = 0;
}

void tc_idle_wake(tc_idle_t *idle, uint32_t now_ms)
{
    if (idle == NULL) {
        return;
    }
    idle->last_ms = now_ms;
    idle->active = false;
}

/*
 * Records what the clock and the laptop look like now; true if that changed since the last call.
 * Colour and deviation count only once the session holds the laptop's state: the neutral reset
 * of a reconnect (before the laptop's state line) is neither compared nor recorded, so a link that
 * comes back with the state it had changes nothing.
 */
static bool changed(tc_idle_t *idle, const tc_clock_t *clock, const tc_session_t *session)
{
    bool change = idle->seen
                  && (clock->touches != idle->touches || clock->length_s != idle->length_s
                      || session->starts != idle->starts || session->brightness != idle->brightness);
    if (session->has_state) {
        change = change
                 || (idle->seen
                     && (session->color != idle->color || session->has_deviation != idle->has_deviation
                         || session->deviation_s != idle->deviation_s));
        idle->color = session->color;
        idle->has_deviation = session->has_deviation;
        idle->deviation_s = session->deviation_s;
    }
    idle->seen = true;
    idle->touches = clock->touches;
    idle->length_s = clock->length_s;
    idle->starts = session->starts;
    idle->brightness = session->brightness;
    return change;
}

bool tc_idle_update(tc_idle_t *idle, uint32_t now_ms, const tc_clock_t *clock, const tc_session_t *session,
                    bool splash_visible)
{
    if (idle == NULL || clock == NULL || session == NULL) {
        return false;
    }
    /* A running clock holds the idle time at zero: it counts from the pause */
    if (changed(idle, clock, session) || tc_clock_running(clock)) {
        idle->last_ms = now_ms;
        idle->active = false;
        return false;
    }
    if (!idle->active && !splash_visible && now_ms - idle->last_ms >= TC_IDLE_MS) {
        idle->active = true;
        idle->active_ms = now_ms;
    }
    return idle->active;
}

/* Position after n steps on a line from 0 to range and back, starting at start */
static int32_t bounce(uint32_t steps, int32_t range, int32_t start)
{
    if (range <= 0) {
        return 0;
    }
    uint32_t period = 2u * (uint32_t)range;
    uint32_t p = ((uint32_t)start + steps % period) % period;
    return p <= (uint32_t)range ? (int32_t)p : (int32_t)(period - p);
}

void tc_drift_pos(uint32_t active_for_ms, int32_t range_x, int32_t range_y, int32_t *x, int32_t *y)
{
    if (x == NULL || y == NULL) {
        return;
    }
    uint32_t steps = active_for_ms / TC_DRIFT_STEP_MS;
    *x = bounce(steps, range_x, range_x / 2);
    *y = bounce(steps, range_y, range_y / 2);
}
