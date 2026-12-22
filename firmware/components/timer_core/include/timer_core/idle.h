/*
 * Screensaver for the idle display (#62, owner decisions 2026-12-11): when it shows, and where the
 * logo drifts. Plain C, no ESP-IDF or LVGL headers; main/saver.c draws it.
 */
#pragma once

#include <stdbool.h>
#include <stdint.h>

#include "timer_core/clock.h"
#include "timer_core/session.h"

#ifdef __cplusplus
extern "C" {
#endif

/* Without a touch or a laptop change for this long, a clock that does not run gets the screensaver */
#define TC_IDLE_MS (5u * 60u * 1000u)

/* The logo moves 1 px on each axis this often: about 2 px per second, bouncing off the edges */
#define TC_DRIFT_STEP_MS 500u

typedef struct {
    uint32_t last_ms; /* last touch or laptop change, or the boot */
    bool active;
    uint32_t active_ms; /* when the screensaver came on, for the drift */

    /* What the laptop and the touches last looked like, to see a change */
    bool seen;
    uint32_t touches;
    uint32_t length_s;
    uint32_t starts;
    uint32_t color;
    bool has_deviation;
    int32_t deviation_s;
    uint8_t brightness;
} tc_idle_t;

/* The idle time counts from now_ms (the boot) */
void tc_idle_init(tc_idle_t *idle, uint32_t now_ms);

/*
 * A touch on the screensaver: ends it and starts the idle time over. The touch itself goes no
 * further (main/saver.c swallows it until release), so it neither starts nor resets the clock.
 */
void tc_idle_wake(tc_idle_t *idle, uint32_t now_ms);

/*
 * Whether the screensaver shows now; call it on every UI tick. Activity that ends it and starts
 * the idle time over: a tap or long press (clock->touches), a new L, a laptop start line (even
 * an ignored one), a new display brightness (#9, so its effect shows), and a change of the laptop's
 * colour or deviation (an end line included). Not
 * activity: the laptop repeating an unchanged state, or the link going away or coming back with
 * nothing else changed. It never shows while the clock runs or the startup screen shows.
 */
bool tc_idle_update(tc_idle_t *idle, uint32_t now_ms, const tc_clock_t *clock, const tc_session_t *session,
                    bool splash_visible);

/*
 * Left and top of the logo, active_for_ms after the screensaver came on: it starts in the middle
 * of the room it has (range_x by range_y: screen minus logo) and moves diagonally, 1 px per axis
 * every TC_DRIFT_STEP_MS, bouncing off the edges.
 */
void tc_drift_pos(uint32_t active_for_ms, int32_t range_x, int32_t range_y, int32_t *x, int32_t *y);

#ifdef __cplusplus
}
#endif
