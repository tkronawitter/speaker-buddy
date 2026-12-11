/*
 * Screensaver view (#62): the logo drifting on black over everything else. When to show it and
 * where the logo is comes from timer_core/idle.h. Call everything with the LVGL lock held.
 */
#pragma once

#include <stdbool.h>
#include <stdint.h>

/* Called in the LVGL task when a touch lands on the screensaver */
typedef void (*saver_wake_cb_t)(void);

void saver_create(saver_wake_cb_t on_wake);

/*
 * Shows or ends the screensaver. A touch that ended it is swallowed until the finger lifts: the
 * screensaver stays as an invisible, touch-catching layer until then, so neither the tap nor a
 * long press reaches the clock.
 */
void saver_show(bool on);

/* Puts the logo where tc_drift_pos has it, active_for_ms after the screensaver came on */
void saver_move(uint32_t active_for_ms);
